import test from 'node:test';
import assert from 'node:assert/strict';
import { ago, makeRouter, longPress, keyboardBox, flipRatio, isPortrait, aspectOptions, todoRows , tookText, deleteText, deleteChatText } from '../js/util.js';

test('keyboardBox: the visual viewport while the keyboard is up, null while it is down or missing', () => {
  assert.deepEqual(keyboardBox({ height: 420, offsetTop: 250 }, 844), { height: 420, top: 250 });
  // iOS scrolled the page itself (scrollY 300) as well: the shell moves by the visual viewport's page offset
  assert.deepEqual(keyboardBox({ height: 420, offsetTop: 0, pageTop: 300 }, 844), { height: 420, top: 300 });
  assert.equal(keyboardBox({ height: 800, offsetTop: 0 }, 844), null, 'within 80 px: the keyboard is down');
  assert.equal(keyboardBox(undefined, 844), null);
});

test('longPress: a 500 ms hold fires once and swallows its click; moving, lifting early or another button does not', t => {
  t.mock.timers.enable({ apis: ['setTimeout'] });
  const el = new EventTarget();
  let n = 0;
  longPress(el, () => n++);
  const send = (type, props = {}) => {
    const e = Object.assign(new Event(type, { cancelable: true }), { button: 0, clientX: 0, clientY: 0, ...props });
    el.dispatchEvent(e);
    return e;
  };
  send('pointerdown'); t.mock.timers.tick(499); assert.equal(n, 0);
  t.mock.timers.tick(1); assert.equal(n, 1);
  send('contextmenu'); assert.equal(n, 1, 'the context menu after a long press is not a second one');
  assert.equal(send('click').defaultPrevented, true, 'the click ending a long press is swallowed');
  assert.equal(send('click').defaultPrevented, false, 'the next click is not');
  send('pointerdown'); send('pointermove', { clientX: 8, clientY: 7 }); t.mock.timers.tick(600); assert.equal(n, 1, 'moved over 10 px');
  send('pointerdown'); send('pointermove', { clientX: 6, clientY: 6 }); t.mock.timers.tick(600); assert.equal(n, 2, 'a small wobble still counts');
  send('pointerdown'); t.mock.timers.tick(300); send('pointerup'); t.mock.timers.tick(600); assert.equal(n, 2, 'lifted early');
  send('pointerdown', { button: 2 }); t.mock.timers.tick(600); assert.equal(n, 2, 'not the primary button');
  assert.equal(send('contextmenu').defaultPrevented, true); assert.equal(n, 3, 'a right-click');
});

// A tab's history as the browser keeps it (states cloned); back() from its first entry leaves the app.
function tab() {
  const entries = [{ state: null }];
  let i = 0;
  const h = {
    left: false, onpop: null,
    get state() { return entries[i].state; },
    pushState(s) { entries.splice(i + 1, Infinity, { state: structuredClone(s) }); i++; },
    replaceState(s) { entries[i] = { state: structuredClone(s) }; },
    back() { if (i === 0) h.left = true; else { i--; h.onpop(entries[i].state); } },
  };
  return h;
}
const scr = (name, params = {}) => ({ name, params });
const names = r => r.stack.map(s => s.name).join('>');
function app(history = tab()) {
  const r = makeRouter(history);
  history.onpop = s => r.pop(s);
  r.start();
  return [r, history];
}

test('fresh load: back at the new chat stays in the app, twice', () => {
  const [r, h] = app();
  assert.equal(names(r), 'chat');
  h.back();
  assert.equal(names(r), 'chat');
  h.back();
  assert.equal(names(r), 'chat');
  assert.equal(h.left, false);
});

test('a go chain goes back one screen per back, then stays at the new chat', () => {
  const [r, h] = app();
  r.go(scr('chat', { id: 'a' }));
  r.go(scr('settings'));
  h.back();
  assert.equal(names(r), 'chat>chat');
  assert.deepEqual(r.stack[1].params, { id: 'a' });
  h.back();
  assert.equal(names(r), 'chat');
  h.back();
  assert.equal([names(r), h.left].join(), 'chat,false');
});

test('a tab switch, then back: the new chat (no dead press), and back again stays', () => {
  const [r, h] = app();
  r.go(scr('chat', { id: 'a' }));
  r.reset([scr('skills')]);
  assert.equal(names(r), 'skills');
  h.back();
  assert.equal(names(r), 'chat');
  h.back();
  assert.equal([names(r), h.left].join(), 'chat,false');
});

test('a new chat, then back: still in the app', () => {
  const [r, h] = app();
  r.reset([scr('chat', { id: null })]);
  h.back();
  assert.equal(names(r), 'chat');
  h.back();
  assert.equal([names(r), h.left].join(), 'chat,false');
});

test('a reload starts clean at the new chat, and back stays there', () => {
  const [r, h] = app();
  r.go(scr('chat', { id: 'a' }));
  r.go(scr('settings'));
  const [r2] = app(h); // the reloaded page, same tab history
  assert.equal(names(r2), 'chat');
  h.back();
  assert.equal([names(r2), h.left].join(), 'chat,false');
});

test('times read like the concept: min ago, yesterday, days ago, last week', () => {
  const now = new Date(2026, 10, 25, 12, 0);
  assert.equal(ago(new Date(2026, 10, 25, 11, 59, 40), now), 'just now');
  assert.equal(ago(new Date(2026, 10, 25, 11, 57), now), '3 min ago');
  assert.equal(ago(new Date(2026, 10, 25, 9, 0), now), '3 h ago');
  assert.equal(ago(new Date(2026, 10, 24, 23, 0), now), 'yesterday');
  assert.equal(ago(new Date(2026, 10, 23, 8, 0), now), '2 days ago');
  assert.equal(ago(new Date(2026, 10, 16, 8, 0), now), 'last week');
  assert.equal(ago('2026-10-01T08:00:00', now), 'Oct 1');
});

test('aspect ratios: flip, portrait, and the presets shown in the current orientation', () => {
  assert.equal(flipRatio('3:2'), '2:3'); assert.equal(flipRatio('Custom'), 'Custom'); assert.equal(flipRatio(''), '');
  assert.equal(isPortrait('2:3'), true); assert.equal(isPortrait('3:2'), false); assert.equal(isPortrait('1:1'), false); assert.equal(isPortrait('Custom'), false);
  const presets = [{ name: 'Custom', ratio: 'Custom' }, { name: 'Square', ratio: '1:1' }, { name: '', ratio: '5:4' }, { name: 'Photo', ratio: '3:2' }];
  assert.deepEqual(aspectOptions(presets, '3:2'), [['Custom', 'Custom'], ['1:1', '1:1 Square'], ['5:4', '5:4'], ['3:2', '3:2 Photo']]);
  assert.deepEqual(aspectOptions(presets, '2:3'), [['Custom', 'Custom'], ['1:1', '1:1 Square'], ['4:5', '4:5'], ['2:3', '2:3 Photo']]);
});

test('swipeIntent: a quick flat swipe right, a pull down from the top; diagonals, short, slow and blocked ones are nothing', async () => {
  const { swipeIntent } = await import('../js/util.js');
  const g = o => swipeIntent({ dx: 0, dy: 0, ms: 200, startedAtTop: false, blocked: false, ...o });
  assert.equal(g({ dx: 90, dy: 10 }), 'right');
  assert.equal(g({ dx: 90, dy: 60 }), null);
  assert.equal(g({ dx: 40 }), null);
  assert.equal(g({ dx: 90, ms: 900 }), null);
  assert.equal(g({ dx: 90, blocked: true }), null);
  assert.equal(g({ dx: 5, dy: 100, ms: 300, startedAtTop: true }), 'pull');
  assert.equal(g({ dx: 5, dy: 100, ms: 300 }), null);
  assert.equal(g({ dx: -90, dy: 0 }), null);
});

test('the swipe and the pull work on an iPad too: a pinned drawer does not block them; the resize grip does', async () => {
  const src = (await import('node:fs')).readFileSync(new URL('../js/main.js', import.meta.url), 'utf8');
  const blocked = src.slice(src.indexOf('blocked: '), src.indexOf('}, { passive: true });', src.indexOf('blocked: ')));
  assert.doesNotMatch(blocked, /pinned/);
  assert.match(blocked, /\.wsgrip/);
});

test("strata/basalt sheets: the preset name offered, the KV kept, the RAM guard's cap, as the PC's popovers", async () => {
  const { presetName, kvPick, guardCap } = await import('../js/util.js');
  assert.equal(presetName('Flash Next | 128K', 'x', 65536), 'Flash Next | 64K');
  assert.equal(presetName('', 'Flash Next', 262144), 'Flash Next | 256K');
  assert.equal(kvPick(['fp16', 'int8', 'q4_0'], 'q4_0'), 'q4_0');
  assert.equal(kvPick(['fp16', 'int8'], 'fp8'), 'int8'); // qwen4exp takes no fp8
  assert.equal(kvPick(['fp16', 'fp8'], 'int8'), 'fp16');
  assert.equal(guardCap(0, 0, 35), 35);
  assert.equal(guardCap(0, 24, 35), 24);
  assert.equal(guardCap(4096, 0, 35), 0);
});

test('todoRows: the current item (doing, else the first open; all done: the last) carries its place, shown only folded', () => {
  const rows = todoRows([{ text: 'a', state: 'done' }, { text: 'b', state: '' }, { text: 'c', state: 'doing' }, { text: 'd', state: '' }]);
  assert.deepEqual(rows.map(r => [r.cur, r.cnt]), [[false, ''], [false, ''], [true, '3 of 4'], [false, '']]);
  assert.deepEqual(todoRows([{ text: 'a', state: 'done' }, { text: 'b', state: '' }]).map(r => r.cnt), ['', '2 of 2']);
  assert.deepEqual(todoRows([{ text: 'a', state: 'done' }, { text: 'b', state: 'done' }]).map(r => [r.cur, r.cnt]), [[false, ''], [true, 'All done']]);
  assert.deepEqual(todoRows(null), []);
});

test('a chat opened from the panel, then the system back: that chat stays (main.js opens the panel), and again', () => {
  const [r, h] = app();
  r.reset([scr('chat', { id: 'x' })]);
  h.back();
  assert.deepEqual(r.stack, [scr('chat', { id: 'x' })]);
  h.back();
  assert.deepEqual([r.stack[0].params.id, h.left], ['x', false]);
  assert.equal(r.pop(null), true); // the anchor: main.js opens the panel instead of drawing
  assert.equal(r.pop({ stack: [scr('chat', { id: null })] }), false);
});

test('tookText: a thumbnail\'s time to make, as the PC writes it', () => {
  assert.equal(tookText(42.4), '42s');
  assert.equal(tookText(185), '3m 05s');
  assert.equal(tookText(3720), '1h 02m');
  assert.equal(tookText(undefined), '');
  assert.equal(tookText(null), '');
});

test('deleteText, deleteChatText: the confirm follows Deleted files go to', () => {
  assert.equal(deleteText('video', 'PC1', false), 'Delete this video from PC1? It goes to the Recycle Bin on the PC.');
  assert.equal(deleteText('picture', 'PC1', true), "Delete this picture from PC1 for good? It can't be brought back.");
  assert.match(deleteChatText('Notes', false), /^Delete "Notes"\? This can't be undone\. The pictures and videos only it shows go to the Recycle Bin on the PC\.$/);
  assert.match(deleteChatText('Notes', true), /pictures and videos only it shows go too, for good\.$/);
});
