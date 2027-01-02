import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import { ratio, pageOf, stillTimes, cardName, queueLine, buttons, ASPECTS, RESOLUTIONS, LENGTHS } from '../js/storyboard.js';

test('the lists the page starts with, before the PC answers; a shape as a ratio', () => {
  assert.equal(ratio('4:3'), 4 / 3);
  assert.equal(ratio('nope'), 16 / 9);
  assert.deepEqual([ASPECTS, RESOLUTIONS, LENGTHS], [['16:9', '4:3', '3:2', '21:9', '1:1', '3:4', '2:3', '9:16'], ['480p', '720p', '1080p', '1440p', '4K'], [30, 25, 20, 15, 10]]);
});

test('when a still can happen: the start, then half seconds to a second before the end', () => {
  assert.deepEqual(stillTimes(3), [[0, 'Start'], [0.5, '0.5 s'], [1, '1 s'], [1.5, '1.5 s'], [2, '2 s']]);
});

test('four cards a page, arrows only with more than four; a phone shows them all', () => {
  assert.deepEqual(pageOf(4, 0), { at: 0, pages: 1, from: 0, to: 4, label: '' });
  assert.deepEqual(pageOf(6, 1), { at: 1, pages: 2, from: 4, to: 6, label: 'Shots 5-6 of 6' });
  assert.equal(pageOf(6, 9).at, 1); // kept inside the pages
  assert.equal(pageOf(9, -1).label, 'Shots 1-4 of 9');
  assert.deepEqual(pageOf(6, 1, Infinity), { at: 0, pages: 1, from: 0, to: 6, label: '' });
  assert.equal(pageOf(0, 0).pages, 0);
  // the ending is a card, not a shot
  assert.deepEqual([0, 1].map(at => pageOf(5, at, 4, true).label), ['Shots 1-4 of 4', 'Ending']);
  assert.deepEqual([0, 1].map(at => pageOf(7, at, 4, true).label), ['Shots 1-4 of 6', 'Shots 5-6 of 6 and the ending']);
  assert.equal(pageOf(6, 1, 4, true).label, 'Shot 5 of 5 and the ending');
});

test('the status line while the queue runs', () => {
  assert.equal(queueLine({ running: { shot: 1, kind: 'paint' }, waiting: [{}, {}, {}] }), 'Painting shot 2 · 3 waiting');
  assert.equal(queueLine({ running: { shot: 0, kind: 'camera' }, waiting: [] }), 'Rewriting shot 1');
  assert.equal(queueLine({ waiting: [] }), '');
  const board = [{}, {}, { end: true }];
  assert.equal(queueLine({ running: { shot: 2, kind: 'paint' }, waiting: [] }, board), 'Painting the ending');
  assert.equal(queueLine({ running: { shot: 1, kind: 'rewrite' }, waiting: [] }, board), 'Rewriting shot 2');
});

test('the picture the video ends on is a card of its own, after the shots', () => {
  assert.equal(cardName({ index: 1, seconds: 4 }), 'Shot 2 · 4 s');
  assert.equal(cardName({ index: 4, seconds: 0, end: true }), 'Ending');
});

test('the buttons are the PC page\'s; Write also needs an idea typed here', () => {
  const b = { idea: 'a duel', canWrite: true, canPaint: true, canSend: false, cancel: false };
  assert.deepEqual(buttons(b), { write: true, paint: true, send: false, cancel: false });
  assert.equal(buttons({ ...b, idea: '' }).write, false);
  assert.equal(buttons({ ...b, idea: '' }, 'typed, not saved yet').write, true);
  assert.equal(buttons({ ...b, canWrite: false }).write, false); // jobs running
  assert.deepEqual(buttons({ canSend: true, cancel: true }), { write: false, paint: false, send: true, cancel: true });
  assert.deepEqual(buttons(null, 'x'), { write: false, paint: false, send: false, cancel: false });
});

test('the screen is in the page: its section, its drawer row, its script, and the pinned two-column area', () => {
  const read = f => fs.readFileSync(new URL('../' + f, import.meta.url), 'utf8');
  const html = read('index.html'), css = read('styles.css');
  assert.match(html, /<section class="view spage" id="view-storyboard">/);
  assert.match(html, /data-open="view-storyboard"[^>]*>.*Storyboard<\/button>\s*<button class="drawer-item" data-open="view-videos"/);
  assert.match(html, /<script type="module" src="js\/storyboard.js"><\/script>/);
  for (const id of ['sbidea', 'sborig', 'sbwriter', 'sblen', 'sbpicbtn', 'sbpicfile', 'sbaspect', 'sbres', 'sbwrite', 'sbpaint', 'sbcancel', 'sbstatus', 'sblook', 'sbsend', 'sbpager', 'sbshots'])
    assert.match(html, new RegExp(`id="${id}"`), id);
  assert.match(css, /body\.pinned \.sbboard \{[^}]*grid-template-columns: minmax\(0, 1fr\) minmax\(0, 1fr\)[^}]*width: min\(100%, calc\(100cqh \* 16 \/ 9\)\)/);
  assert.match(css, /body\.pinned \.sbshots \{[^}]*repeat\(4,/);
  const js = read('js/storyboard.js');
  assert.match(js, /sendPicture\('still', e\.dataTransfer\.files\[0\], \{ index: c\.index \}\)/); // a drop on a shot's still
  assert.match(js, /'Use my picture'/); // or a pick, on every shot
  // Video Generation: a sent storyboard's stills and Reset, its locked values sent as the PC holds them
  assert.match(read('index.html'), /id="vidboard"[^>]*hidden[\s\S]*id="vidboardreset"/);
  assert.match(read('js/videos.js'), /\{ \.\.\.job0, \.\.\.\(board\?\.locked \|\| \{\}\) \}/);
});
