import {EditorState, Compartment} from '@codemirror/state';
import {EditorView, keymap} from '@codemirror/view';
import {defaultKeymap} from '@codemirror/commands';
import {markdown} from '@codemirror/lang-markdown';
import {syntaxTree} from '@codemirror/language';
import {GFM} from '@lezer/markdown';
import {tableAt, tableEdit} from './table.js';
import {livePreview, highlightSyntax} from './preview.js';

let session = null;
let sequence = 0;
let composing = false;
let pending = false;
let compositionStartText = '';
let frozen = false;
let syncing = false;
let queuedFlush = null;
let generation = 0;
let clipboardSequence = 0;
let pendingClipboard = null;
function clearClipboardRequest() {
  if (pendingClipboard) clearTimeout(pendingClipboard.timer);
  pendingClipboard = null;
}
const editable = new Compartment();
const editing = (enabled) => [EditorView.editable.of(enabled), EditorState.readOnly.of(!enabled)];
const send = message => window.chrome?.webview?.postMessage(message);

function snapshot(type, kind, extra = {}) {
  const selection = view.state.selection.main;
  return {type, session, seq: ++sequence, text: view.state.doc.toString(),
    anchor: selection.anchor, head: selection.head, scroll: view.scrollDOM.scrollTop,
    kind, ...extra};
}
function publish(kind) {
  if (session !== null && !syncing && !composing) send(snapshot('state', kind));
}
function flush(request, kind = 'selection') {
  frozen = true;
  syncing = true;
  view.dispatch({effects: editable.reconfigure(editing(false))});
  syncing = false;
  send(snapshot('flush', kind, {request}));
  pending = false;
}
function replace(from, to, insert, anchor, head = anchor) {
  view.dispatch({changes: {from, to, insert}, selection: {anchor, head},
    scrollIntoView: true, userEvent: 'input.action'});
}
function toggle(marker) {
  if (composing || frozen) return false;
  const selection = view.state.selection.main;
  const {from, to} = selection;
  const doc = view.state.doc;
  const size = marker.length;
  const selected = doc.sliceString(from, to);
  let start, end, insert;
  if (selected.length >= size * 2 && selected.startsWith(marker) && selected.endsWith(marker)) {
    start = from; end = to; insert = selected.slice(size, -size);
  } else if (from >= size && doc.sliceString(from - size, from) === marker &&
             doc.sliceString(to, Math.min(doc.length, to + size)) === marker) {
    start = from - size; end = to + size; insert = selected;
  } else {
    start = from; end = to; insert = marker + selected + marker;
    const innerFrom = start + size, innerTo = innerFrom + selected.length;
    replace(start, end, insert, selection.anchor <= selection.head ? innerFrom : innerTo,
      selection.anchor <= selection.head ? innerTo : innerFrom);
    return true;
  }
  replace(start, end, insert, selection.anchor <= selection.head ? start : start + insert.length,
    selection.anchor <= selection.head ? start + insert.length : start);
  return true;
}
function insertLink() {
  if (composing || frozen) return false;
  const s = view.state.selection.main, text = view.state.sliceDoc(s.from, s.to);
  const insert = '[' + text + ']()';
  replace(s.from, s.to, insert, s.from + (s.empty ? 1 : insert.length - 1));
  return true;
}

function enclosingSyntax(types, position, state = view.state) {
  for (const side of [1, -1]) {
    let node = syntaxTree(state).resolveInner(position, side);
    while (node) {
      if (types.includes(node.name)) return node;
      node = node.parent;
    }
  }
  return null;
}

const listPattern = /^([ \t]*)(?:([-+*])[ \t]+(\[(?: |x|X)?\][ \t]*)?|(\d+)([.)])[ \t]+|(\[(?: |x|X)?\])[ \t]+)/;
function newline(soft = false) {
  if (composing || frozen) return false;
  const selection = view.state.selection.main;
  if (!soft && selection.empty && currentTable(selection.head)) return tableTab(false);
  const line = view.state.doc.lineAt(selection.head);
  const match = listPattern.exec(line.text);
  if (!match || !selection.empty || enclosingSyntax(['CodeBlock', 'FencedCode'], selection.head)) return false;
  if (soft) {
    const prefix = ' '.repeat(match[0].length);
    replace(selection.from, selection.to, '\n' + prefix, selection.from + 1 + prefix.length);
    return true;
  }
  if (!line.text.slice(match[0].length).trim()) {
    replace(line.from, line.from + match[0].length, '', line.from);
    return true;
  }
  const marker = match[6] ? '[ ] ' : match[2] ? match[2] + ' ' + (match[3] ? '[ ] ' : '') :
    (Number(match[4]) + 1) + match[5] + ' ';
  const prefix = match[1] + marker;
  replace(selection.from, selection.to, '\n' + prefix, selection.from + 1 + prefix.length);
  return true;
}

function currentTable(position) {
  const node = enclosingSyntax(['Table'], position);
  if (!node) return null;
  const from = view.state.doc.lineAt(node.from).from;
  const text = view.state.sliceDoc(from, node.to);
  const table = tableAt(text, position - from);
  if (!table) return null;
  table.from += from;
  table.to += from;
  for (const row of table.cellRanges)
    for (const cell of row) {
      cell.from += from; cell.to += from;
      cell.start += from; cell.end += from;
    }
  return table;
}

function tableCommand(command) {
  if (command === 'table-insert') {
    const s = view.state.selection.main;
    const table = '|  |  |\n| --- | --- |\n|  |  |';
    const left = view.state.sliceDoc(Math.max(0, s.from - 2), s.from);
    const right = view.state.sliceDoc(s.to, s.to + 2);
    const before = !s.from || left.endsWith('\n\n') ? '' : left.endsWith('\n') ? '\n' : '\n\n';
    const after = s.to === view.state.doc.length || right.startsWith('\n\n') ? '' : right.startsWith('\n') ? '\n' : '\n\n';
    replace(s.from, s.to, before + table + after, s.from + before.length + 2);
    return true;
  }
  const table = currentTable(view.state.selection.main.head);
  if (!table) return false;
  const text = tableEdit(table, command);
  if (text === null) return false;
  const updated = tableAt(text, 0);
  const range = updated?.cellRanges[Math.min(table.row, updated.rows.length - 1)]?.[
    Math.min(table.column, updated.rows[0].length - 1)];
  const anchor = table.from + (range?.from ?? 0);
  replace(table.from, table.to, text, anchor);
  return true;
}
function tableTab(back) {
  const table = currentTable(view.state.selection.main.head);
  if (!table) return false;
  let row = table.row, column = table.column + (back ? -1 : 1);
  if (column < 0) { row--; column = table.rows[0].length - 1; }
  if (column >= table.rows[0].length) { row++; column = 0; }
  if (row === 1) row += back ? -1 : 1;
  if (row < 0) return true;
  if (row >= table.rows.length) {
    const added = '\n' + table.indent + '| ' + Array(table.rows[0].length).fill('').join(' | ') + ' |';
    replace(table.to, table.to, added, table.to + table.indent.length + 3);
    return true;
  }
  const range = table.cellRanges[row][column];
  if (range) view.dispatch({selection: {anchor: range.from, head: range.to}, scrollIntoView: true});
  return true;
}
function indent(outdent) {
  if (composing || frozen) return false;
  const selection = view.state.selection.main, doc = view.state.doc;
  const first = doc.lineAt(selection.from);
  let end = doc.lineAt(selection.to > selection.from ? selection.to - 1 : selection.to).number;
  if (!listPattern.test(first.text) || enclosingSyntax(['CodeBlock', 'FencedCode'], first.from)) return false;
  const changes = [];
  for (let number = first.number; number <= end; number++) {
    const line = doc.line(number);
    if (!line.text.trim()) continue;
    const marker = /^[ \t]*/.exec(line.text)[0];
    const item = enclosingSyntax(['ListItem'], line.from + marker.length);
    if (!item && !listPattern.test(line.text)) return false;
    if (item) end = Math.max(end, doc.lineAt(item.to).number);
    if (outdent) {
      const match = /^(?: {1,4}|\t)/.exec(line.text);
      if (match) changes.push({from: line.from, to: line.from + match[0].length});
    } else changes.push({from: line.from, insert: '    '});
  }
  if (changes.length) view.dispatch({changes, userEvent: 'input.action'});
  return true;
}
function clipboardTarget() {
  const selection = view.state.selection.main;
  if (!selection.empty) return {from: selection.from, to: selection.to};
  const line = view.state.doc.lineAt(selection.head);
  const table = currentTable(selection.head);
  if (table && table.row !== 1) return table.cellRanges[table.row][table.column];
  if (!line.text.trim()) return {from: line.from, to: line.to};
  let first = line.number, last = line.number;
  while (first > 1 && view.state.doc.line(first - 1).text.trim()) first--;
  while (last < view.state.doc.lines && view.state.doc.line(last + 1).text.trim()) last++;
  return {from: view.state.doc.line(first).from, to: view.state.doc.line(last).to};
}
function requestClipboard(cut) {
  if (session === null || composing || frozen) return;
  const target = clipboardTarget();
  if (!target || target.from === target.to) return;
  clearClipboardRequest();
  const request = `clipboard-${++clipboardSequence}`;
  const text = view.state.sliceDoc(target.from, target.to);
  const document = view.state.doc.toString();
  const requestSession = session;
  const timer = setTimeout(() => {
    if (pendingClipboard?.request === request) pendingClipboard = null;
  }, 10000);
  pendingClipboard = {request, session: requestSession, target, text, document, cut, timer};
  send({type: 'clipboard', session, request, text});
}
function finishClipboard(message) {
  const request = pendingClipboard;
  if (!request || message.request !== request.request || message.session !== request.session) return;
  clearClipboardRequest();
  if (message.ok !== true || !request.cut || composing || frozen || session !== request.session ||
      view.state.doc.toString() !== request.document ||
      view.state.sliceDoc(request.target.from, request.target.to) !== request.text) return;
  replace(request.target.from, request.target.to, '', request.target.from);
}
function copyOrCut(event, cut) {
  if (composing || (cut && frozen)) return false;
  const target = clipboardTarget();
  if (!target || !event.clipboardData) return false;
  event.clipboardData.setData('text/plain', view.state.sliceDoc(target.from, target.to));
  event.preventDefault();
  if (cut && target.from !== target.to) replace(target.from, target.to, '', target.from);
  return true;
}
function openLink(event, editor) {
  if (!event.ctrlKey || event.button !== 0 || composing) return false;
  const pos = editor.posAtCoords({x: event.clientX, y: event.clientY});
  if (pos === null) return false;
  const node = enclosingSyntax(['Link', 'Autolink', 'URL'], pos, editor.state);
  if (!node) return false;
  const text = editor.state.sliceDoc(node.from, node.to);
  const childUrl = node.getChild('URL');
  const url = node.name === 'URL' ? text : childUrl && editor.state.sliceDoc(childUrl.from, childUrl.to);
  if (!url || !/^https?:\/\//i.test(url)) return false;
  send({type: 'link', session, url});
  event.preventDefault();
  return true;
}
const keys = keymap.of([
  {key: 'Mod-b', run: () => toggle('**')}, {key: 'Mod-i', run: () => toggle('*')},
  {key: 'Mod-k', run: insertLink}, {key: 'Enter', run: () => newline()},
  {key: 'Shift-Enter', run: () => newline(true)},
  {key: 'Tab', run: () => !composing && !frozen && (tableTab(false) || indent(false))},
  {key: 'Shift-Tab', run: () => !composing && !frozen && (tableTab(true) || indent(true))},
  ...[['Mod-z', 'undo'], ['Mod-y', 'redo'], ['Mod-Shift-z', 'redo'], ['Escape', 'hide'],
    ['Mod-Shift-t', 'restore-tab'], ['F2', 'rename-tab']]
    .map(([key, command]) => ({key, run: () => {
      if (composing || frozen) return false;
      publish('selection'); send({type: 'command', session, command}); return true;
    }}))
]);
const safeDefaults = keymap.of(defaultKeymap.map(binding => ({...binding, preventDefault: false,
  run: binding.run && (editor => !composing && !frozen && binding.run(editor)),
  shift: binding.shift && (editor => !composing && !frozen && binding.shift(editor))
})));
const view = new EditorView({parent: document.getElementById('editor'), state: EditorState.create({extensions: [
  markdown({extensions: [GFM, highlightSyntax], addKeymap: false}), livePreview, keys, safeDefaults,
  editable.of(editing(true)), EditorView.lineWrapping,
  EditorView.updateListener.of(update => {
    if (syncing) return;
    if (update.docChanged) {
      clearClipboardRequest();
      if (composing) { pending = true; return; }
      const typing = update.transactions.every(t => !t.docChanged || t.isUserEvent('input.type'));
      publish(typing ? 'typing' : 'action');
    } else if (update.selectionSet) publish('selection');
  }),
  EditorView.domEventHandlers({
    compositionstart() { clearClipboardRequest(); composing = true; pending = false; compositionStartText = view.state.doc.toString(); },
    compositionend() {
      const current = generation;
      setTimeout(() => {
        if (current !== generation) return;
        composing = false;
        const changed = pending && view.state.doc.toString() !== compositionStartText;
        pending = false;
        if (queuedFlush !== null) {
          const request = queuedFlush; queuedFlush = null;
          flush(request, changed ? 'action' : 'selection');
        } else if (changed) publish('action');
        syncing = true;
        view.dispatch({selection: view.state.selection});
        syncing = false;
      }, 0);
    },
    scroll() { publish('selection'); },
    mousedown(event, editor) {
      if (event.button === 2 && !composing) {
        const pos = editor.posAtCoords({x: event.clientX, y: event.clientY});
        const selection = editor.state.selection.main;
        if (pos !== null && (selection.empty || pos < selection.from || pos > selection.to))
          editor.dispatch({selection: {anchor: pos}});
      }
      return openLink(event, editor);
    },
    copy(event) { return copyOrCut(event, false); },
    cut(event) { return copyOrCut(event, true); }
  })
]})});
function load(message) {
  clearClipboardRequest();
  generation++;
  if (session !== message.session) sequence = 0;
  session = message.session;
  composing = false; pending = false; queuedFlush = null; frozen = false; syncing = true;
  const text = typeof message.text === 'string' ? message.text : '';
  const clamp = n => Math.max(0, Math.min(text.length, Number.isFinite(n) ? n : 0));
  view.dispatch({changes: {from: 0, to: view.state.doc.length, insert: text},
    selection: {anchor: clamp(message.anchor), head: clamp(message.head)},
    effects: editable.reconfigure(editing(true))});
  view.scrollDOM.scrollTop = Math.max(0, Number(message.scroll) || 0);
  syncing = false;
  publish('sync');
}
window.chrome?.webview?.addEventListener('message', event => {
  const message = event.data;
  if (!message || typeof message !== 'object') return;
  if (message.type === 'theme') {
    for (const [key, value] of Object.entries({foreground: message.foreground, background: message.background, accent: message.accent}))
      if (typeof value === 'string' && CSS.supports('color', value)) document.documentElement.style.setProperty('--' + key, value);
    if (Number.isFinite(message.fontSize)) document.documentElement.style.setProperty('--font-size', Math.max(8, Math.min(72, message.fontSize)) + 'px');
    return;
  }
  if (message.type === 'load' || message.type === 'restore') { load(message); return; }
  if (message.session !== session) return;
  if (message.type === 'clipboard') { finishClipboard(message); }
  else if (message.type === 'flush') {
    if (composing) { queuedFlush = message.request; view.contentDOM.blur(); }
    else flush(message.request);
  } else if (message.type === 'resume') {
    frozen = false; view.dispatch({effects: editable.reconfigure(editing(true))});
  } else if (message.type === 'focus') view.focus();
  else if (message.type === 'edit' && !composing && !frozen) {
    if (message.command === 'copy' || message.command === 'cut') requestClipboard(message.command === 'cut');
    else if (message.command === 'bold') toggle('**');
    else if (message.command === 'italic') toggle('*');
    else if (message.command === 'link') insertLink();
    else if (typeof message.command === 'string' && message.command.startsWith('table-')) tableCommand(message.command);
  }
});
send({type: 'ready'});
