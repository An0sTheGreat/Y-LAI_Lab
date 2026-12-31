import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import { nearestAspect, pictureNote, ratio, pageOf, shotStates, queueLine, buttons, ASPECTS, RESOLUTIONS, LENGTHS } from '../js/storyboard.js';

test('every Aspect works; a picture picks its nearest, and another Aspect gets a note', () => {
  assert.equal(nearestAspect(1920, 1080), '16:9');
  assert.equal(nearestAspect(1080, 1920), '9:16');
  assert.equal(nearestAspect(1024, 1024), '1:1');
  assert.equal(nearestAspect(1600, 1200), '4:3');
  assert.equal(nearestAspect(2560, 1080), '21:9');
  assert.equal(nearestAspect(832, 1216), '2:3');
  assert.equal(nearestAspect(0, 0), '16:9');
  assert.equal(pictureNote('16:9', ''), '');
  assert.equal(pictureNote('16:9', '16:9'), '');
  assert.match(pictureNote('21:9', '16:9'), /takes your picture's shape/);
  assert.equal(ratio('4:3'), 4 / 3);
  assert.equal(ratio('nope'), 16 / 9);
  assert.deepEqual([ASPECTS, RESOLUTIONS, LENGTHS], [['16:9', '4:3', '3:2', '21:9', '1:1', '3:4', '2:3', '9:16'], ['480p', '720p', '1080p', '1440p', '4K'], [30, 25, 20, 15, 10]]);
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
  assert.deepEqual(shotStates(queue, 4), ['', 'Painting… · Queued: rewrite #2', 'Queued: rewrite #1, paint #3', '']);
  assert.deepEqual(shotStates({ running: { shot: 0, kind: 'camera' }, waiting: [] }, 1), ['Rewriting…']);
  assert.deepEqual(shotStates(null, 2), ['', '']);
  assert.equal(queueLine(queue), 'Painting shot 2 · 3 waiting');
  assert.equal(queueLine({ running: { shot: 0, kind: 'rewrite' }, waiting: [] }), 'Rewriting shot 1');
  assert.equal(queueLine({ waiting: [] }), '');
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
});
