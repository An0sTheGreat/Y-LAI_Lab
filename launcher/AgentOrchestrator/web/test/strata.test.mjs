import test from 'node:test';
import assert from 'node:assert/strict';
import { label, pollEvery, contextText, startingText, justLoaded, boxLine, modelChoices } from '../js/strata.js';

test("strata: the button's words follow the PC's sidebar button", () => {
  assert.equal(label('off'), 'Start Strata');
  assert.equal(label('starting', 0), 'Starting Strata… 0:00');
  assert.equal(label('starting', 75), 'Starting Strata… 1:15');
  assert.equal(label('running'), 'Stop Strata');
  assert.equal(label(undefined), 'Start Strata');
});

test('strata: the PC is asked every 2 s while starting, else every 10 s', () => {
  assert.equal(pollEvery('starting'), 2);
  assert.equal(pollEvery('running'), 10);
  assert.equal(pollEvery('off'), 10);
});

test("strata: the Context sizes read as the PC's window shows them", () => {
  assert.deepEqual([131072, 163840, 196608, 262144].map(contextText), ['128k', '160k', '192k', '256k']);
});

test("strata: the message box's line while starting, as the PC's", () => {
  assert.equal(startingText(0), 'Strata is starting… 0:00');
  assert.equal(startingText(125), 'Strata is starting… 2:05');
});

test('strata: "Strata loaded" shows only when starting turns to running', () => {
  assert.equal(justLoaded('starting', 'running'), true);
  assert.equal(justLoaded('off', 'running'), false);
  assert.equal(justLoaded('running', 'running'), false);
  assert.equal(justLoaded('starting', 'off'), false);
});

test("strata: the message box spins for Strata starting first, else a model loading, as the PC's", () => {
  assert.equal(boxLine('starting', 5, 'Loading Qwen…'), 'Strata is starting… 0:05');
  assert.equal(boxLine('running', 0, 'Loading the Lead model…'), 'Loading the Lead model…');
  assert.equal(boxLine('off', 0, ''), '');
});

test('strata: the Model list starts with the preset default and keeps an unknown chosen id', () => {
  assert.deepEqual(modelChoices(), [['', 'Preset default']]);
  const models = [{ id: 'swift/iq3_xxs', name: 'Swift IQ3_XXS' }];
  assert.deepEqual(modelChoices(models, 'swift/iq3_xxs'), [['', 'Preset default'], ['swift/iq3_xxs', 'Swift IQ3_XXS']]);
  assert.deepEqual(modelChoices(models, 'coder/iq3_s'), [['', 'Preset default'], ['swift/iq3_xxs', 'Swift IQ3_XXS'], ['coder/iq3_s', 'coder/iq3_s']]);
});
