import test from 'node:test';
import assert from 'node:assert/strict';
import {tableAt, tableEdit} from './table.js';

test('table operations preserve rectangular cells and header', () => {
  const table = tableAt('| A | B |\n| --- | --- |\n| 2 | x |\n| 1 | y |', 27);
  assert.ok(table);
  assert.equal(tableEdit(table, 'table-sort-asc'), '| A | B |\n| --- | --- |\n| 1 | y |\n| 2 | x |');
  assert.match(tableEdit(table, 'table-add-column'), /^\| A \|  \| B \|/);
});

test('cell ranges handle optional outer pipes and escaped delimiters', () => {
  const source = 'A | B\n-- | --:\nx\\|y | z';
  const table = tableAt(source, source.indexOf('z'));
  assert.ok(table);
  assert.equal(table.column, 1);
  assert.deepEqual(table.rows.at(-1), ['x\\|y', 'z']);
  const cell = table.cellRanges.at(-1)[0];
  assert.equal(source.slice(cell.from, cell.to), 'x\\|y');
});

test('malformed table is never rewritten', () => {
  assert.equal(tableAt('| a | b |\n| --- | --- |\n| missing |', 28), null);
});
