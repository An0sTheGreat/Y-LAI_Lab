import test from 'node:test';
import assert from 'node:assert/strict';
import { memoryHead, memoryCount } from '../js/memory.js';

const noon = d => Date.parse(d + 'T12:00:00') / 1000; // memory.py's times are epoch seconds

test("memory: an item's top line is the PC's: KIND · Added d MMM yyyy, and the edit's date when it changed", () => {
  assert.equal(memoryHead({ kind: 'fact', created: noon('2026-12-03'), updated: noon('2026-12-03') }), 'FACT · Added 3 Dec 2026');
  assert.equal(memoryHead({ kind: 'preference', created: noon('2026-12-03'), updated: noon('2026-12-04') }), 'PREFERENCE · Added 3 Dec 2026 · edited 4 Dec 2026');
  assert.equal(memoryHead({ kind: 'fact', created: noon('2026-12-03'), off: true }), 'FACT · OFF · Added 3 Dec 2026');
});

test('memory: the count line', () => {
  assert.equal(memoryCount(1), '1 ITEM');
  assert.equal(memoryCount(0), '0 ITEMS');
  assert.equal(memoryCount(2), '2 ITEMS');
  assert.equal(memoryCount(3, 0), '3 ITEMS');
  assert.equal(memoryCount(3, 2), '3 ITEMS · 2 OFF');
});
