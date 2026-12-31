import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import { videoShape, shapeNote, ratio, pageOf, shotStates, queueLine, buttons, ASPECTS, RESOLUTIONS, LENGTHS } from '../js/storyboard.js';

test('the video takes the stills\' shape when Video Generation makes it, else the nearest', () => {
  assert.deepEqual(ASPECTS.map(videoShape), ['16:9', '16:9', '16:9', '16:9', '1:1', '9:16', '9:16', '9:16']);
  assert.equal(shapeNote('16:9'), '');
  assert.equal(shapeNote('9:16'), '');
  assert.equal(shapeNote('1:1'), '');
  assert.match(shapeNote('21:9'), /only makes 16:9, 9:16 and 1:1.*16:9/);
  assert.match(shapeNote('3:4'), /9:16/);
  assert.equal(videoShape(''), '16:9');
  assert.equal(ratio('4:3'), 4 / 3);
  assert.equal(ratio('nope'), 16 / 9);
  assert.deepEqual([RESOLUTIONS, LENGTHS], [['480p', '720p', '1080p', '1440p', '4K'], [30, 25, 20, 15, 10]]);
});

test('four cards a page, arrows only with more than four; a phone shows them all', () => {
  assert.deepEqual(pageOf(4, 0), { at: 0, pages: 1, from: 0, to: 4, label: '' });
  assert.deepEqual(pageOf(6, 1), { at: 1, pages: 2, from: 4, to: 6, label: 'Shots 5-6 of 6' });
  assert.equal(pageOf(6, 9).at, 1); // kept inside the pages
  assert.equal(pageOf(9, -1).label, 'Shots 1-4 of 9');
  assert.deepEqual(pageOf(6, 1, Infinity), { at: 0, pages: 1, from: 0, to: 6, label: '' });
  assert.equal(pageOf(0, 0).pages, 0);
});

test('each card says what the queue does to it', () => {
  const queue = { running: { shot: 1, kind: 'paint' }, waiting: [{ shot: 2, kind: 'rewrite' }, { shot: 1, kind: 'camera' }, { shot: 2, kind: 'paint' }] };
  assert.deepEqual(shotStates(queue, 4), ['', 'Painting… · Queued: camera #2', 'Queued: rewrite #1, paint #3', '']);
  assert.deepEqual(shotStates({ running: { shot: 0, kind: 'camera' }, waiting: [] }, 1), ['Rewriting…']);
  assert.deepEqual(shotStates(null, 2), ['', '']);
  assert.equal(queueLine(queue), 'Painting shot 2 · 3 waiting');
  assert.equal(queueLine({ running: { shot: 0, kind: 'rewrite' }, waiting: [] }), 'Rewriting shot 1');
  assert.equal(queueLine({ waiting: [] }), '');
});

test('only Write locks while jobs run; Paint once written; Send once every still is painted', () => {
  const shots = [{ still: '/a' }, { still: '' }];
  assert.deepEqual(buttons({ idea: '', shots: [] }), { write: false, paint: false, send: false, cancel: false });
  assert.deepEqual(buttons({ idea: 'a duel', shots: [] }), { write: true, paint: false, send: false, cancel: false });
  assert.deepEqual(buttons({ idea: 'a duel', busy: true, shots }), { write: false, paint: true, send: false, cancel: true });
  assert.equal(buttons({ idea: 'a duel', shots }).send, false);
  assert.equal(buttons({ idea: 'a duel', shots: [{ still: '/a' }, { still: '/b' }] }).send, true);
  assert.equal(buttons({ idea: '', shots: [] }, 'typed, not saved yet').write, true);
  assert.equal(buttons(null, 'x').write, true);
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
});
