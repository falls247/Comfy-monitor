export function parseTableRow(line, offset = 0) {
  const delimiters = [];
  let escaped = false;
  for (let index = 0; index < line.length; index++) {
    const char = line[index];
    if (char === '|' && !escaped) delimiters.push(index);
    escaped = char === '\\' && !escaped;
  }
  if (!delimiters.length) return null;

  const first = delimiters[0];
  const last = delimiters.at(-1);
  const leftEdge = !line.slice(0, first).trim();
  const rightEdge = !line.slice(last + 1).trim();
  if (first === last && leftEdge && rightEdge) return null;

  const edges = [-1, ...delimiters, line.length];
  const cells = [];
  for (let index = leftEdge ? 1 : 0; index < edges.length - (rightEdge ? 2 : 1); index++) {
    const start = edges[index] + 1;
    const end = edges[index + 1];
    const raw = line.slice(start, end);
    const content = raw.trim();
    const from = offset + start + (content ? raw.length - raw.trimStart().length : 0);
    cells.push({from, to: from + content.length, start: offset + start, end: offset + end, text: content});
  }
  return {cells, delimiters: delimiters.map(index => offset + index)};
}

export function tableAt(text, offset) {
  const lines = text.split('\n');
  const offsets = [0];
  for (const line of lines) offsets.push(offsets.at(-1) + line.length + 1);
  const row = Math.max(0, offsets.findIndex(start => start > offset) - 1);
  const parseRow = index => parseTableRow(lines[index], offsets[index]);
  if (!parseRow(row)) return null;

  let start = row;
  while (start > 0 && parseRow(start - 1)) start--;
  let end = row;
  while (end + 1 < lines.length && parseRow(end + 1)) end++;

  const cellRanges = lines.slice(start, end + 1).map((_, index) => parseRow(start + index).cells);
  if (cellRanges.length < 2 || !cellRanges[1].every(cell => /^:?-{2,}:?$/.test(cell.text))) return null;
  const columns = cellRanges[0].length;
  if (!columns || cellRanges.some(cells => cells.length !== columns)) return null;

  const current = cellRanges[row - start];
  const column = Math.max(0, current.findLastIndex(cell => cell.start <= offset));
  return {
    rows: cellRanges.map(cells => cells.map(cell => cell.text)),
    row: row - start,
    column,
    from: offsets[start],
    to: offsets[end] + lines[end].length,
    indent: /^ */.exec(lines[start])[0],
    cellRanges,
  };
}

export function tableEdit(table, command) {
  const rows = table.rows.map(cells => cells.slice());
  const {row, column} = table;
  const width = rows[0].length;
  switch (command) {
    case 'table-add-row':
      rows.splice(Math.max(2, row + 1), 0, Array(width).fill(''));
      break;
    case 'table-delete-row':
      if (row < 2) return null;
      rows.splice(row, 1);
      break;
    case 'table-move-row-up':
      if (row <= 2) return null;
      [rows[row - 1], rows[row]] = [rows[row], rows[row - 1]];
      break;
    case 'table-move-row-down':
      if (row < 2 || row >= rows.length - 1) return null;
      [rows[row + 1], rows[row]] = [rows[row], rows[row + 1]];
      break;
    case 'table-add-column':
      rows.forEach((cells, index) => cells.splice(column + 1, 0, index === 1 ? '---' : ''));
      break;
    case 'table-delete-column':
      if (width <= 1) return null;
      rows.forEach(cells => cells.splice(column, 1));
      break;
    case 'table-move-column-left':
      if (!column) return null;
      rows.forEach(cells => { [cells[column - 1], cells[column]] = [cells[column], cells[column - 1]]; });
      break;
    case 'table-move-column-right':
      if (column === width - 1) return null;
      rows.forEach(cells => { [cells[column + 1], cells[column]] = [cells[column], cells[column + 1]]; });
      break;
    case 'table-sort-asc':
    case 'table-sort-desc': {
      const sign = command === 'table-sort-asc' ? 1 : -1;
      const sorted = rows.slice(2).sort((a, b) => sign * a[column].localeCompare(b[column], undefined, {numeric: true}));
      return serializeTable([rows[0], rows[1], ...sorted], table.indent);
    }
    case 'table-align-left': rows[1][column] = ':---'; break;
    case 'table-align-center': rows[1][column] = ':---:'; break;
    case 'table-align-right': rows[1][column] = '---:'; break;
    default: return null;
  }
  return serializeTable(rows, table.indent);
}

function serializeTable(rows, indent) {
  return rows.map(cells => indent + '| ' + cells.join(' | ') + ' |').join('\n');
}
