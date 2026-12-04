import { test } from 'node:test';
import assert from 'node:assert/strict';
import { label, pollEvery, contextText } from '../js/basalt.js';

test("basalt: the button's words follow the PC's button", () => {
  assert.equal(label('off'), 'Start Basalt');
  assert.equal(label('starting', 75), 'Starting Basalt… 1:15');
  assert.equal(label('running'), 'Stop Basalt');
});

test('basalt: polling and context text as strata', () => {
  assert.equal(pollEvery('starting'), 2);
  assert.equal(pollEvery('off'), 10);
  assert.equal(contextText(131072), '128k');
});
