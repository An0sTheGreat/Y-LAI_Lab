import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { termEmpty, termFeed, termText, termMerge, TERM_LINES, shotPoint, containRect, barUrl, typedUrl, wsClamp, WS_MIN, folderName, inputQueue, ringWrapped } from '../js/tools.js';

const feed = (...chunks) => termText(chunks.reduce(termFeed, termEmpty()));

test('termFeed: escape codes dropped, the text kept', () => {
  assert.equal(feed('\x1b[?25l\x1b[2J\x1b[m\x1b[HWindows \x1b[32mPowerShell\x1b[0m\r\n\x1b]0;Title\x07PS C:\\>'), 'Windows PowerShell\nPS C:\\>');
  assert.equal(feed('a\x1b]0;t\x1b\\b\x07c\x1b(Bd'), 'abcd');
});

test('termFeed: an escape cut between chunks is finished by the next one', () => {
  assert.equal(feed('red \x1b[3', '1mtext\x1b', '[0m!'), 'red text!');
  assert.equal(feed('x\x1b]0;ti', 'tle\x07y'), 'xy');
});

test('termFeed: \\r overwrites, backspace steps left, CSI K erases, CSI C moves on', () => {
  assert.equal(feed('Progress 10%\rProgress 99%'), 'Progress 99%');
  assert.equal(feed('abc\b\bX'), 'aXc');
  assert.equal(feed('long line\rshort\x1b[K'), 'short');
  assert.equal(feed('a\x1b[3Cb'), 'a   b');
  assert.equal(feed('one\r\ntwo\n'), 'one\ntwo\n');
});

test('termFeed: the last TERM_LINES lines are kept', () => {
  const t = termFeed(termEmpty(), Array.from({ length: TERM_LINES + 50 }, (_, i) => 'line ' + i).join('\n'));
  assert.equal(t.lines.length + 1, TERM_LINES);
  assert.equal(t.lines[0], 'line 50');
  assert.equal(t.line, 'line ' + (TERM_LINES + 49));
});

test('termMerge: appends since the last seq; a seq behind it starts over', () => {
  let { t, since } = termMerge(termEmpty(), 0, { seq: 5, text: 'hello' });
  assert.equal(since, 5);
  ({ t, since } = termMerge(t, since, { seq: 11, text: ' world' }));
  assert.equal(termText(t), 'hello world');
  ({ t, since } = termMerge(t, since, { seq: 11, text: '' }));
  assert.equal(termText(t), 'hello world');
  ({ t, since } = termMerge(t, since, { seq: 3, text: 'new' }));
  assert.deepEqual([termText(t), since], ['new', 3]);
});

test('shotPoint: a tap scaled from the drawn size to the shot\'s pixels, kept inside; off the picture, nothing', () => {
  const rect = { left: 10, top: 100, width: 360, height: 225 };
  assert.deepEqual(shotPoint(190, 212.5, rect, 1280, 800), { x: 640, y: 400 });
  assert.deepEqual(shotPoint(10, 100, rect, 1280, 800), { x: 0, y: 0 });
  assert.deepEqual(shotPoint(370, 325, rect, 1280, 800), { x: 1279, y: 799 });
  assert.equal(shotPoint(500, 400, rect, 1280, 800), null);
});

test('containRect / shotPoint: the shot letterboxed (object-fit: contain) in a box of another shape', () => {
  const tall = { left: 0, top: 0, width: 400, height: 400 }, wide = { left: 20, top: 10, width: 800, height: 200 };
  assert.deepEqual(containRect(tall, 1280, 800), { left: 0, top: 75, width: 400, height: 250 });
  assert.deepEqual(containRect(wide, 1280, 800), { left: 260, top: 10, width: 320, height: 200 });
  assert.deepEqual(shotPoint(200, 200, tall, 1280, 800), { x: 640, y: 400 });
  assert.deepEqual(shotPoint(0, 75, tall, 1280, 800), { x: 0, y: 0 });
  assert.equal(shotPoint(200, 50, tall, 1280, 800), null); // the band above the picture
  assert.equal(shotPoint(100, 100, wide, 1280, 800), null); // the band left of it
  assert.deepEqual(shotPoint(420, 110, wide, 1280, 800), { x: 640, y: 400 });
});

test('barUrl shows the address without https:// or a bare host\'s /; typedUrl sends what was typed', () => {
  assert.equal(barUrl('https://example.com/'), 'example.com');
  assert.equal(barUrl('https://example.com/a/b?q=1'), 'example.com/a/b?q=1');
  assert.equal(barUrl('http://localhost:5173/'), 'http://localhost:5173');
  assert.equal(barUrl(null), '');
  assert.equal(typedUrl('  weather in london '), 'weather in london');
});

test('the workspace column: no narrower than its first size, no wider than 60% of the screen, first size when unread', () => {
  assert.deepEqual(WS_MIN, { phone: 300, ipad: 330 });
  assert.equal(wsClamp(null, 330, 1180), 330);
  assert.equal(wsClamp('abc', 300, 844), 300);
  assert.equal(wsClamp(120, 300, 844), 300);
  assert.equal(wsClamp('450', 330, 1180), 450);
  assert.equal(wsClamp(900, 330, 1180), 708);
  assert.equal(wsClamp(400, 300, 400), 300); // a screen too small for 60%: the first size wins
});

// The DOM part (IntersectionObserver, taps) has no node DOM: these pin the source of three fixes from the branch review.
const src = f => readFileSync(new URL('../js/' + f, import.meta.url), 'utf8');

test('a poller fetches nothing while its element sits in a closed sheet (the observer ignores visibility)', () => {
  const poller = src('tools.js').match(/function poller\([\s\S]*?\r?\n  \}/)[0];
  assert.match(poller, /closest\('\.sheet:not\(\.open\)'\)/);
  assert.match(poller, /if \(live\) fn\(\)/);
});

test('a [data-switch] flips in the capture phase, before its own click handlers read it', () => {
  assert.match(src('main.js'), /document\.addEventListener\('click', e => \{ e\.target\.closest\('\[data-switch\]'\)\?\.classList\.toggle\('on'\); \}, true\);/);
  assert.doesNotMatch(src('main.js'), /if \(sw\) \{ sw\.classList\.toggle\('on'\); return; \}/);
});

test('the workspace leaving an open sheet (a rotation) closes the sheet', () => {
  const place = src('tools.js').match(/const place = \(\) => \{[\s\S]*?\r?\n  \};/)[0];
  assert.match(place, /closeOverlays\(\)/);
});

test('folderName: the last folder of a Windows or posix path, trailing slash ignored', () => {
  assert.equal(folderName('C:\\Users\\x\\proj'), 'proj');
  assert.equal(folderName('C:\\Users\\x\\proj\\'), 'proj');
  assert.equal(folderName('/home/x/proj'), 'proj');
});

test('inputQueue: one post in flight; keys typed meanwhile go together, in order', async () => {
  const posts = [], gates = [];
  const q = inputQueue(d => { posts.push(d); return new Promise(r => gates.push(r)); });
  q.add('a'); q.add('b'); q.add('c');
  assert.deepEqual(posts, ['a']);
  gates.shift()(); await new Promise(r => setImmediate(r));
  assert.deepEqual(posts, ['a', 'bc']);
  q.add('d');
  assert.deepEqual(posts, ['a', 'bc']);
  gates.shift()(); await new Promise(r => setImmediate(r));
  gates.shift()(); await new Promise(r => setImmediate(r));
  assert.deepEqual(posts, ['a', 'bc', 'd']);
});

test('ringWrapped: more bytes passed than came back means the ring wrapped', () => {
  assert.equal(ringWrapped(110, 100, '0123456789'), false);
  assert.equal(ringWrapped(5000, 100, 'x'.repeat(1000)), true);
  assert.equal(ringWrapped(100, 100, ''), false);
});
