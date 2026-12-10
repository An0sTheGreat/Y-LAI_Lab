import test from 'node:test';
import assert from 'node:assert/strict';
import { sortItems, keepBothName, chunks, crumbs } from '../js/files.js';

test('keepBothName: the next free "name (n).ext"', () => {
  assert.equal(keepBothName(['a.txt', 'a (2).txt'], 'a.txt'), 'a (3).txt');
  assert.equal(keepBothName([], 'noext'), 'noext (2)');
});

test('chunks: 8 MB pieces that cover the file; an empty file is one empty chunk', () => {
  const c = chunks(20e6);
  assert.equal(c.length, 3);
  assert.equal(c.reduce((s, x) => s + x.length, 0), 20e6);
  assert.deepEqual(chunks(0), [{ offset: 0, length: 0 }]);
});

test('sortItems: folders first, names in numeric order', () => {
  const items = [{ name: 'file10', dir: false }, { name: 'zdir', dir: true }, { name: 'file2', dir: false }];
  assert.deepEqual(sortItems(items, 'name', 1).map(i => i.name), ['zdir', 'file2', 'file10']);
});

test('crumbs: the drive and the parts', () => {
  assert.deepEqual(crumbs('C:\\Users\\x'), ['C:', 'Users', 'x']);
});
