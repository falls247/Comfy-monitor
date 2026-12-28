import {syntaxTree} from '@codemirror/language';
import {Decoration, EditorView, ViewPlugin, WidgetType} from '@codemirror/view';
import {parseTableRow} from './table.js';

const highlightDelimiter = {resolve: 'MemoHighlight', mark: 'MemoHighlightMark'};
export const highlightSyntax = {
  defineNodes: ['MemoHighlight', 'MemoHighlightMark'],
  parseInline: [{
    name: 'MemoHighlight',
    parse(context, next, pos) {
      if (next !== 61 || context.char(pos + 1) !== 61 || context.char(pos + 2) === 61) return -1;
      const before = context.slice(Math.max(context.offset, pos - 1), pos);
      const after = context.slice(pos + 2, pos + 3);
      return context.addDelimiter(highlightDelimiter, pos, pos + 2, /\S/.test(after), /\S/.test(before));
    },
  }],
};

const inlineStyles = new Map([
  ['StrongEmphasis', ['md-bold', 'EmphasisMark']],
  ['Emphasis', ['md-italic', 'EmphasisMark']],
  ['Strikethrough', ['md-strike', 'StrikethroughMark']],
  ['InlineCode', ['md-code', 'CodeMark']],
  ['MemoHighlight', ['md-highlight', 'MemoHighlightMark']],
]);

class Marker extends WidgetType {
  constructor(kind, value, offset = 0) {
    super();
    this.kind = kind;
    this.value = value;
    this.offset = offset;
  }

  eq(other) {
    return this.kind === other.kind && this.value === other.value && this.offset === other.offset;
  }

  toDOM(view) {
    const dom = view.dom.ownerDocument;
    if (this.kind === 'task') {
      const input = dom.createElement('input');
      input.type = 'checkbox';
      input.className = 'md-task';
      input.checked = this.value;
      input.setAttribute('aria-label', '\u30bf\u30b9\u30af');
      input.addEventListener('mousedown', event => event.preventDefault());
      input.addEventListener('click', () => {
        if (view.state.readOnly || view.compositionStarted ||
            !/^[ xX\]]$/.test(view.state.sliceDoc(this.offset, this.offset + 1))) {
          input.checked = this.value;
          return;
        }
        const missingSpace = view.state.sliceDoc(this.offset, this.offset + 1) === ']';
        view.dispatch({
          changes: {from: this.offset, to: this.offset + (missingSpace ? 0 : 1), insert: this.value ? ' ' : 'x'},
          userEvent: 'input.action',
        });
      });
      return input;
    }

    const span = dom.createElement('span');
    span.className = this.kind === 'rule' ? 'md-rule' : 'md-list-marker';
    span.textContent = this.value;
    span.setAttribute('aria-hidden', 'true');
    return span;
  }
}

const visibleSyntax = (state, from, to) => {
  const {selection} = state;
  return selection.ranges.some(range => range.from <= to && range.to >= from);
};

function decorateTable(view, node, mark, replace, decorateLine) {
  const {state, viewport} = view;
  const {doc} = state;
  const first = doc.lineAt(node.from).number;
  const last = doc.lineAt(node.to).number;
  const divider = doc.line(first + 1);
  const separator = parseTableRow(divider.text, divider.from);
  if (!separator?.cells.length) return;

  decorateLine(divider.from, visibleSyntax(state, divider.from, divider.to) ? 'md-table-source' : 'md-table-divider');
  const columns = separator.cells.map(cell => ({
    align: cell.text.endsWith(':') ? (cell.text.startsWith(':') ? 'center' : 'right') : 'left',
    width: 8,
  }));
  for (let number = first; number <= Math.min(last, first + 32); number++) {
    if (number === first + 1) continue;
    const row = parseTableRow(doc.line(number).text);
    row?.cells.slice(0, columns.length).forEach((cell, index) => {
      let width = 3;
      for (const char of cell.text) {
        width += /[\p{Script=Han}\p{Script=Hiragana}\p{Script=Katakana}\p{Script=Hangul}\u3000-\u303f\uff01-\uff60]/u.test(char) ? 2 : 1;
      }
      columns[index].width = Math.min(35, Math.max(columns[index].width, width));
    });
  }

  for (let number = Math.max(first, doc.lineAt(viewport.from).number);
       number <= Math.min(last, doc.lineAt(viewport.to).number); number++) {
    if (number === first + 1) continue;
    const line = doc.line(number);
    const row = parseTableRow(line.text, line.from);
    if (!row || row.cells.length !== columns.length) continue;
    decorateLine(line.from, line.number === first ? 'md-table-row md-table-header' : 'md-table-row');
    for (const pipe of row.delimiters) replace(pipe, pipe + 1);
    row.cells.forEach((cell, index) => {
      const {align, width} = columns[index];
      const style = `--column-weight:${width};text-align:${align}`;
      if (cell.end > cell.start) {
        mark(cell.start, cell.end, 'md-table-cell', {style});
      }
    });
  }
}

function buildDecorations(view) {
  const {state} = view;
  const decorations = [];
  const replaced = [];
  const mark = (from, to, className, attributes) => {
    if (to > from) decorations.push(Decoration.mark({class: className, attributes}).range(from, to));
  };
  const replace = (from, to, widget) => {
    if (to <= from) return;
    const range = Decoration.replace({widget}).range(from, to);
    decorations.push(range);
    replaced.push(range);
  };
  const decorateLine = (from, className) =>
    decorations.push(Decoration.line({attributes: {class: className}}).range(from));
  const showSyntax = (from, to) => visibleSyntax(state, from, to);
  const text = (from, to) => state.sliceDoc(from, to);
  const decorateTask = (from, end, lineEnd, checked, offset) => {
    if (checked) mark(end, lineEnd, 'md-strike');
    if (!showSyntax(from, end)) replace(from, end, new Marker('task', checked, offset));
  };
  const processedTasks = new Set();
  const processedListMarks = new Set();

  syntaxTree(state).iterate({
    from: view.viewport.from,
    to: view.viewport.to,
    enter(ref) {
      const {name, from, to, node} = ref;
      const styled = inlineStyles.get(name);
      if (styled) {
        const [className, markerName] = styled;
        const markers = node.getChildren(markerName);
        const opening = markers[0];
        const closing = markers.at(-1);
        if (opening && closing && opening !== closing) {
          mark(opening.to, closing.from, className);
          if (!showSyntax(from, to)) {
            replace(opening.from, opening.to);
            replace(closing.from, closing.to);
          }
        }
        return;
      }
      if (name === 'Link' || name === 'Autolink') {
        const marks = node.getChildren('LinkMark');
        if (marks.length < 2) return;
        mark(marks[0].to, marks[1].from, 'md-link');
        if (!showSyntax(from, to)) {
          replace(marks[0].from, marks[0].to);
          replace(marks[1].from, to);
        }
        return;
      }
      if (name === 'URL') {
        if (node.parent?.name !== 'Link' && node.parent?.name !== 'Autolink' && node.parent?.name !== 'Image')
          mark(from, to, 'md-link');
        return;
      }
      if (name.startsWith('ATXHeading') || name.startsWith('SetextHeading')) {
        const line = state.doc.lineAt(from);
        const header = node.getChild('HeaderMark');
        const level = name.at(-1);
        decorateLine(line.from, 'md-heading md-heading-' + level);
        if (header && !showSyntax(line.from, line.to)) {
          const gap = /^[ \t]*/.exec(text(header.to, line.to))[0].length;
          if (header.from < line.to) replace(header.from, header.to + gap);
          const closing = node.getChildren('HeaderMark')[1];
          if (closing) replace(closing.from, closing.to);
        }
        return;
      }
      if (name === 'QuoteMark') {
        const line = state.doc.lineAt(from);
        decorateLine(line.from, 'md-quote');
        if (!showSyntax(line.from, line.to)) replace(from, to + (/^ /.test(text(to, line.to)) ? 1 : 0));
        return;
      }
      if (name === 'HorizontalRule') {
        if (!showSyntax(from, to)) replace(from, to, new Marker('rule', ''));
        return;
      }
      if (name === 'FencedCode' || name === 'CodeBlock') {
        const first = state.doc.lineAt(Math.max(from, view.viewport.from)).number;
        const last = state.doc.lineAt(Math.min(to, view.viewport.to)).number;
        for (let number = first; number <= last; number++) {
          const line = state.doc.line(number);
          if (line.to >= view.viewport.from && line.from <= view.viewport.to) decorateLine(line.from, 'md-code-block');
        }
        if (name === 'FencedCode' && !showSyntax(from, to)) {
          for (const fence of node.getChildren('CodeMark')) {
            const line = state.doc.lineAt(fence.from);
            decorateLine(line.from, 'md-fence');
            replace(fence.from, line.to);
          }
        }
        return false;
      }
      if (name === 'ListItem') {
        const marker = node.getChild('ListMark');
        if (!marker) return;
        if (processedListMarks.has(marker.from)) return;
        processedListMarks.add(marker.from);
        const line = state.doc.lineAt(marker.from);
        const check = /^[ \t]+\[([ xX]?)\](?=\s|$)/.exec(text(marker.to, line.to));
        if (check) {
          const offset = marker.to + check[0].indexOf('[') + 1;
          const end = marker.to + check[0].length;
          processedTasks.add(offset);
          decorateTask(marker.from, end, line.to, /x/i.test(check[1]), offset);
        } else if (!showSyntax(line.from, line.to)) {
          const prefix = text(marker.from, marker.to);
          replace(marker.from, marker.to, new Marker('list', /^\d/.test(prefix) ? prefix : '\u2022'));
        }
        return;
      }
      if (name === 'Paragraph') {
        // Consecutive bare tasks are one Markdown paragraph, but each line has its own marker.
        const first = state.doc.lineAt(Math.max(from, view.viewport.from)).number;
        const last = state.doc.lineAt(Math.min(to, view.viewport.to)).number;
        for (let number = first; number <= last; number++) {
          const line = state.doc.line(number);
          const start = Math.max(from, line.from);
          const check = /^([ \t]*)\[([ xX]?)\](?=\s|$)/.exec(text(start, line.to));
          if (!check) continue;

          const marker = start + check[1].length;
          const end = start + check[0].length;
          if (!processedTasks.has(marker + 1) && node.resolve(marker, 1).name !== 'InlineCode')
            decorateTask(marker, end, line.to, /x/i.test(check[2]), marker + 1);
        }
        return;
      }
      if (name === 'Table') decorateTable(view, node, mark, replace, decorateLine);
    },
  });
  return {decorations: Decoration.set(decorations, true), replaced: Decoration.set(replaced, true)};
}

export const livePreview = ViewPlugin.fromClass(class {
  constructor(view) {
    Object.assign(this, buildDecorations(view));
    this.compositionPending = false;
  }

  update(update) {
    if (update.view.compositionStarted) {
      this.decorations = this.decorations.map(update.changes);
      this.replaced = this.replaced.map(update.changes);
      this.compositionPending = true;
      return;
    }
    if (this.compositionPending || update.docChanged || update.selectionSet || update.viewportChanged ||
        syntaxTree(update.startState) !== syntaxTree(update.state)) {
      Object.assign(this, buildDecorations(update.view));
      this.compositionPending = false;
    }
  }
}, {
  decorations: plugin => plugin.decorations,
  provide: plugin => EditorView.atomicRanges.of(view => view.plugin(plugin)?.replaced ?? Decoration.none),
});
