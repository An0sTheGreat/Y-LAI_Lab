import test from 'node:test';
import assert from 'node:assert/strict';
import { applyEvent, ringColor, emptyLive, cutOf, landSaved, freshLoad, approvalDone, landLoad, deletablePicture, chatMenu, lastReply, workSummary, isWork, suggestionShown, takeSuggestion, keyed, foldThinking, tandemLine, contextCards, splitShots, seenPicture } from '../js/chat.js';

test('deletablePicture: a generated picture in images, not a photo in pasted, a screenshot or another URL', () => {
  const url = p => '/api/file?path=' + encodeURIComponent(p);
  assert.equal(deletablePicture(url('C:\\AO\\images\\fox 1.png')), 'C:\\AO\\images\\fox 1.png');
  assert.equal(deletablePicture(url('C:\\AO\\pasted\\a.png')), null);
  assert.equal(deletablePicture(url('C:\\AO\\screenshots\\a.png')), null);
  assert.equal(deletablePicture('/api/conversation/x/picture?frame=1'), null);
});

const bare = ps => ps.map(({ turn, ...p }) => p);
const run = (...evs) => evs.reduce(applyEvent, emptyLive());

test('text deltas append to the reply in order', () => {
  const s = run({ e: 'delta', kind: 'text', text: 'Hel' }, { e: 'delta', kind: 'text', text: 'lo' });
  assert.deepEqual(bare(s.parts), [{ t: 'text', text: 'Hello' }]);
});

test('thinking deltas go to the thinking section, not the reply', () => {
  const s = run({ e: 'delta', kind: 'thinking', text: 'hm' }, { e: 'delta', kind: 'thinking', text: 'm' }, { e: 'delta', kind: 'text', text: 'A' });
  assert.deepEqual(bare(s.parts), [{ t: 'thinking', text: 'hmm' }, { t: 'text', text: 'A' }]);
});

test('a tool adds a row and the text after it starts a new section', () => {
  const s = run({ e: 'delta', kind: 'text', text: 'before' }, { e: 'tool', name: 'web_search', args: '{"q":1}', result: 'ok' },
    { e: 'delta', kind: 'text', text: 'after' });
  assert.deepEqual(s.parts.map(p => p.t), ['text', 'tool', 'text']);
  assert.equal(s.parts[1].name, 'web_search');
  assert.equal(s.parts[2].text, 'after');
});

test("a generate_image tool's Saved: line shows the picture", () => {
  const s = run({ e: 'tool', name: 'generate_image', args: '{}', result: 'Image generated and shown to the user. Model: m. Size: 1x1. Saved: C:\\d\\images\\a b.png. Prompt: x' });
  assert.deepEqual(bare(s.parts)[1], { t: 'image', src: '/api/file?path=' + encodeURIComponent('C:\\d\\images\\a b.png') });
});

const pic = (state, more) => ({ e: 'picture', state, ...more });
const PATH = 'C:\\d\\images\\p q.png', SRC = '/api/file?path=' + encodeURIComponent(PATH);

test('a picture card follows its steps and becomes the saved picture', () => {
  const s = run({ e: 'delta', kind: 'text', text: 'Sure' }, pic('start', { width: 512, height: 768 }));
  assert.deepEqual(bare(s.parts)[1], { t: 'picture', width: 512, height: 768, text: '', progress: null, frame: 0, open: true });
  const p = [pic('progress', { text: 'Step 5/8', progress: 0.62 }), pic('preview', { frame: 3 })].reduce(applyEvent, s);
  assert.deepEqual(bare(p.parts)[1], { t: 'picture', width: 512, height: 768, text: 'Step 5/8', progress: 0.62, frame: 3, open: true });
  const d = [pic('done', { path: PATH }), pic('end')].reduce(applyEvent, p);
  // the picture keeps the card's shape and last preview frame, which hold its place until it has loaded
  assert.deepEqual(bare(d.parts), [{ t: 'text', text: 'Sure' }, { t: 'image', src: SRC, ar: 768 / 512, frame: 3 }]);
  assert.equal(d.parts[1].turn, s.parts[1].turn); // still its turn's part: a landed `saved` drops it
});

test("a preview event without a frame never takes the card's preview away (the flicker back to the dots)", () => {
  const p = run(pic('start', { width: 1, height: 1 }), pic('preview', { frame: 4 }), pic('preview', {}), pic('progress', { text: 'Done', progress: 1 }));
  assert.equal(p.parts[0].frame, 4);
});

test('a picture that ends without done leaves no card', () => {
  const open = run(pic('start', { width: 1, height: 1 }), pic('progress', { text: 'Loading model', progress: null }));
  assert.deepEqual(open.parts.map(p => p.t), ['picture']);
  assert.deepEqual(applyEvent(open, pic('end')).parts, []);
});

test('hello mid-picture shows the card at once, after the reply so far', () => {
  const s = run({ e: 'hello', busy: true, reply: { text: 'so far' }, picture: { width: 512, height: 512, text: 'Step 2/8', progress: 0.25, frame: 2 } });
  assert.deepEqual(bare(s.parts), [{ t: 'text', text: 'so far' },
    { t: 'picture', width: 512, height: 512, text: 'Step 2/8', progress: 0.25, frame: 2, open: true }]);
  assert.deepEqual(bare(run({ e: 'hello', busy: true, reply: { text: 'x' }, picture: null }).parts), [{ t: 'text', text: 'x' }]);
});

test("the tool result's Saved: line adds no second copy of a picture done already showed", () => {
  const s = run(pic('start', { width: 1, height: 1 }), pic('done', { path: PATH }), pic('end'),
    { e: 'tool', name: 'generate_image', args: '{}', result: `Image generated. Saved: ${PATH}. Prompt: x` });
  assert.deepEqual(bare(s.parts).map(p => p.t), ['image', 'tool']);
});

const MP4 = 'C:\\d\\videos\\a b.mp4', VIDLINE = `Video generated and shown to the user. Size: 0x0. Length: 5 s at 24 fps. Saved: ${MP4}. Prompt: a cat`;

test("a chat video's card: the video's shape, its step and percent, then the player in its place", () => {
  const s = run({ e: 'delta', kind: 'text', text: 'On it' }, pic('start', { width: 1080, height: 1920, video: true }));
  assert.deepEqual(bare(s.parts)[1], { t: 'picture', width: 1080, height: 1920, text: '', progress: null, frame: 0, open: true, video: true });
  const p = applyEvent(s, pic('progress', { text: 'Load Diffusion Model · Step 1/2', progress: 0.5 }));
  assert.deepEqual([p.parts[1].text, p.parts[1].progress], ['Load Diffusion Model · Step 1/2', 0.5]);
  const d = [pic('done', { path: MP4 }), pic('end'), { e: 'tool', name: 'generate_video', args: '{}', result: VIDLINE }].reduce(applyEvent, p);
  assert.deepEqual(bare(d.parts), [{ t: 'text', text: 'On it' }, { t: 'video', path: MP4 },
    { t: 'tool', name: 'generate_video', args: '{}', result: VIDLINE }]); // the result's Saved: line adds no picture and no second player
  assert.equal(d.parts[1].turn, s.parts[1].turn);
});

test('a failed chat video leaves no card; a hello mid-video shows its card; a late tool result alone shows the player', () => {
  assert.deepEqual(run(pic('start', { width: 1920, height: 1080, video: true }), pic('end')).parts, []);
  const late = run({ e: 'hello', busy: true, reply: { text: 'x' }, picture: { width: 1080, height: 1080, text: 'Queued', progress: null, frame: 0, video: true } });
  assert.equal(late.parts[1].video, true);
  assert.deepEqual(bare(run({ e: 'tool', name: 'generate_video', args: '{}', result: VIDLINE }).parts).map(p => p.t + (p.path ? ' ' + p.path : '')), ['tool', 'video ' + MP4]);
});

test('saved and resync set refetch', () => {
  assert.equal(run({ e: 'saved' }).refetch, true);
  assert.equal(run({ e: 'resync' }).refetch, true);
  assert.equal(emptyLive().refetch, false);
});

test('state updates busy, queued and the prompt; hello also sets the reply so far', () => {
  const prompt = { title: 'T', message: 'M', nonce: 'n', choices: [{ label: 'Yes', value: 'y' }] };
  const s = run({ e: 'state', busy: true, queued: 2, prompt });
  assert.deepEqual([s.busy, s.queued, s.prompt], [true, 2, prompt]);
  const h = run({ e: 'delta', kind: 'text', text: 'stale' }, { e: 'hello', busy: true, queued: 0, prompt: null, reply: { text: 'so far' } });
  assert.deepEqual([h.busy, h.queued, h.prompt, bare(h.parts)], [true, 0, null, [{ t: 'text', text: 'so far' }]]);
});

test('a delegation shows a card for the worker', () => {
  const s = run({ e: 'chat_stage', role: 'coder', stage: 'delegate', title: 'Coder' }, { e: 'delta', kind: 'text', text: 'x' });
  assert.deepEqual(bare(s.parts), [{ t: 'stage', title: 'Coder' }, { t: 'text', text: 'x' }]);
});

test('a context event updates the ring', () => {
  const s = run({ e: 'context', n_ctx: 1000, prompt_tokens: 400, completion_tokens: 100, parts: { system: 100, messages: 300 } });
  assert.deepEqual(s.context, { nCtx: 1000, used: 500, fraction: 0.5, parts: { system: 100, messages: 300 } });
});

test('the ring is blue under 50%, amber from 50%, red from 90%', () => {
  assert.deepEqual([0, 0.49, 0.5, 0.89, 0.9, 1].map(ringColor), ['blue', 'blue', 'amber', 'amber', 'red', 'red']);
});

test('an older load response is ignored', () => {
  assert.equal(freshLoad(0, 1), true);
  assert.equal(freshLoad(2, 1), false);
  assert.equal(freshLoad(2, 2), false);
  assert.equal(freshLoad(2, 3), true);
});

test('an answered approval draws done; a new nonce draws clickable again', () => {
  assert.equal(approvalDone('n1', { nonce: 'n1' }), true);
  assert.equal(approvalDone('n1', { nonce: 'n2' }), false);
  assert.equal(approvalDone(null, { nonce: 'n1' }), false);
});

test('an outrun load writes nothing: no messages, no title', () => {
  const conv = { title: 'Old', worker: 'W', kind: 'chat', messages: [1] };
  assert.equal(landLoad(2, 1, conv, null), null);
  assert.deepEqual(landLoad(1, 2, conv, null), { messages: [1], context: null, title: 'Old', sub: 'Chat \u00b7 to W' });
});

// The wiring's own path: feed events like onEvent does, collect the cut it makes, land it later with landSaved.
const wire = () => {
  const w = { live: emptyLive(), cuts: [] };
  w.ev = (...evs) => evs.forEach(e => { w.live = applyEvent(w.live, e); const c = cutOf(w.live, e); if (c) w.cuts.push(c); });
  w.land = i => { w.live = landSaved(w.live, w.cuts[i]); };
  w.texts = () => w.live.parts.map(p => p.text ?? p.name ?? p.t);
  return w;
};
const text = t => ({ e: 'delta', kind: 'text', text: t }), tool = { e: 'tool', name: 'tool', args: '{}', result: '' };

test('turn after turn with tools: each landed saved leaves no stale parts', () => {
  const w = wire();
  w.ev(text('A'), { e: 'saved' }); w.land(0);
  assert.deepEqual(w.texts(), []);
  w.ev(text('B'), tool, { e: 'saved' }); w.land(1);
  assert.deepEqual(w.texts(), []);
  w.ev(tool, text('C'), { e: 'saved' }); w.land(2);
  assert.deepEqual(w.texts(), []);
});

test('text, saved, text: the new text survives the load whole', () => {
  const w = wire();
  w.ev(text('old'), { e: 'saved' }, text('Sure,'), text(' ok')); w.land(0);
  assert.deepEqual(w.texts(), ['Sure, ok']);
});

test('two saveds before either load lands: only the third turn remains, in either landing order', () => {
  for (const order of [[0, 1], [1, 0]]) {
    const w = wire();
    w.ev(text('A'), { e: 'saved' }, text('B'), tool, { e: 'saved' }, text('C'));
    order.forEach(w.land);
    assert.deepEqual(w.texts(), ['C']);
  }
});

test('a saved load issued before a reconnect drops nothing from what hello restored', () => {
  const w = wire();
  w.ev(text('A'), { e: 'saved' }, { e: 'hello', busy: true, reply: { text: 'restored' } }); w.land(0);
  assert.deepEqual(w.texts(), ['restored']);
});

test('a server resync reopens the stream, and the new hello replaces a reply with a hole', () => {
  const s = run(text('Hel'), text('o'), { e: 'resync' }); // the server dropped the 'l' between the two
  assert.equal(s.reopen, true);
  const h = applyEvent({ ...s, reopen: false }, { e: 'hello', busy: true, reply: { text: 'Hello' } });
  assert.deepEqual(bare(h.parts), [{ t: 'text', text: 'Hello' }]);
});

test('hello refetches: a turn saved between the first GET and the subscription is loaded', () => {
  const s = run({ e: 'hello', busy: false, queued: 0, prompt: null, reply: { text: '' } });
  assert.equal(s.refetch, true);
  assert.equal(cutOf(s, { e: 'hello' }), null); // a plain load: it drops no live parts
});

test('chat menu: a chat in a project; moves to the other projects of its kind (no kind = either, as the desktop); Archive', () => {
  const c = (id, kind = 'chat') => ({ id, kind, title: id });
  const list = { projects: [{ id: 'p1', name: 'One', kind: 'chat', items: [c('a'), c('k', 'code')] }, { id: 'p2', name: 'Two', kind: 'chat', items: [] },
    { id: 'p3', name: 'Old', items: [] }, { id: 'p4', name: 'Coding', kind: 'code', items: [] }], recents: [c('r'), c('rc', 'code')], archived: [c('x')] };
  assert.deepEqual(chatMenu(list, 'a'), { kind: 'chat', project: { id: 'p1', name: 'One' }, archived: false, archiveLabel: 'Archive',
    targets: [{ id: 'p2', name: 'Two' }, { id: 'p3', name: 'Old' }] });
  assert.deepEqual(chatMenu(list, 'r').targets.map(p => p.id), ['p1', 'p2', 'p3']);
  assert.equal(chatMenu(list, 'r').project, null);
  assert.deepEqual(chatMenu(list, 'rc').targets.map(p => p.id), ['p3', 'p4']);
  assert.deepEqual(chatMenu(list, 'k').targets.map(p => p.id), ['p3', 'p4']);
  const x = chatMenu(list, 'x');
  assert.deepEqual([x.archived, x.archiveLabel], [true, 'Unarchive']);
  assert.equal(chatMenu(list, 'nope'), null);
  assert.equal(chatMenu(undefined, 'a'), null);
  // a project conversation (projectChats): found, and never offered a group to move to
  const pc = chatMenu({ ...list, projectChats: [{ ...c('pj', 'code'), project: true }] }, 'pj');
  assert.deepEqual([pc.kind, pc.project, pc.archived, pc.targets], ['code', null, false, []]);
});

test("copy reply: the last reply's text, skipping the user's messages and empty replies", () => {
  assert.equal(lastReply([{ role: 'user', text: 'q1' }, { role: 'assistant', text: 'a1' }, { role: 'user', text: 'q2' }]), 'a1');
  assert.equal(lastReply([{ role: 'assistant', text: 'a1' }, { role: 'assistant', text: '' }]), 'a1');
  assert.equal(lastReply([{ role: 'user', text: 'q' }]), '');
  assert.equal(lastReply(undefined), '');
});

test('workSummary: a run of steps by kind, as the desktop says it; isWork picks the steps', () => {
  const tool = name => ({ t: 'tool', name, args: '', result: '' });
  assert.equal(workSummary([{ t: 'thinking', text: 'a' }, tool('read_file'), tool('Read'), { t: 'stage', title: 'X' }, tool('bash'), tool('mystery')]),
    '2 thoughts · read 2 files · ran 1 command · 1 other step');
  assert.equal(workSummary([]), 'working');
  assert.deepEqual(['text', 'thinking', 'tool', 'stage', 'image', 'picture'].map(t => isWork({ t })), [false, true, true, true, false, false]);
});

test("state and hello carry the desktop's status line", () => {
  assert.equal(run({ e: 'state', busy: true, status: 'Writing run_command… 598 characters' }).status, 'Writing run_command… 598 characters');
  assert.equal(run({ e: 'state', busy: true, status: 'x' }, { e: 'state', busy: true }).status, '');
  assert.equal(run({ e: 'hello', busy: true, reply: { text: '', status: 'Lead is working…' } }).status, 'Lead is working…');
});

test('the suggestion chip: shown while the box is empty, hidden while typing, back when the box is emptied', () => {
  const s = run({ e: 'state', busy: false }, { e: 'suggestion', text: ' Add unit tests ' });
  assert.equal(suggestionShown(s, ''), 'Add unit tests');
  assert.equal(suggestionShown(s, 'A'), null);
  assert.equal(suggestionShown(s, ''), 'Add unit tests');
});

test('a tap on the suggestion chip fills the box (not sent) and tells the composer', () => {
  const s = run({ e: 'suggestion', text: 'Add unit tests' });
  const box = Object.assign(new EventTarget(), { value: '', focused: false, focus() { this.focused = true; } });
  let inputs = 0;
  box.addEventListener('input', () => inputs++);
  takeSuggestion(s, box);
  assert.deepEqual([box.value, box.focused, inputs], ['Add unit tests', true, 1]);
  takeSuggestion(s, Object.assign(box, { value: 'typed' })); // the box is not empty: the chip is hidden, nothing changes
  assert.deepEqual([box.value, inputs], ['typed', 1]);
});

test('a new turn clears the suggestion; another chat starts without one; no suggestion event, no chip', () => {
  const shown = run({ e: 'suggestion', text: 'Add unit tests' });
  assert.equal(suggestionShown(applyEvent(shown, { e: 'state', busy: true }), ''), null);
  assert.equal(applyEvent(applyEvent(shown, { e: 'state', busy: true }), { e: 'state', busy: false }).suggestion, '');
  assert.equal(suggestionShown(applyEvent(shown, { e: 'hello', busy: true }), ''), null);
  assert.equal(suggestionShown(applyEvent(shown, { e: 'hello', busy: false }), ''), 'Add unit tests'); // a reconnect keeps it
  assert.equal(suggestionShown(emptyLive(), ''), null);
  assert.equal(suggestionShown(run({ e: 'saved' }, { e: 'state', busy: false }), ''), null); // the setting off: the PC sends none
});

test('hello mid-turn replays the turn so far: its thinking and tools, not only the text', () => {
  const s = run({ e: 'hello', busy: true, reply: { text: 'Hi' }, events: [
    { e: 'delta', kind: 'thinking', text: 'Let me ' }, { e: 'delta', kind: 'thinking', text: 'think.' }, { e: 'delta', kind: 'text', text: 'Hi' }] });
  assert.deepEqual(bare(s.parts), [{ t: 'thinking', text: 'Let me think.' }, { t: 'text', text: 'Hi' }]);
});

test("a picture reply's ChatResult lines become the picture and a short caption, as the desktop's; other text stays", async () => {
  const { pictureLines } = await import('../js/chat.js');
  const line = 'Image generated and shown to the user. Model: Qwen-Image. Size: 1920x1088. Seed: 7. Saved: C:\\u\\images\\a.png. Prompt: a long prompt';
  assert.deepEqual(pictureLines(line), { text: '', pictures: [{ path: 'C:\\u\\images\\a.png', caption: 'Qwen-Image · 1920x1088 · seed 7' }] });
  assert.deepEqual(pictureLines('Here it is:\n' + line), { text: 'Here it is:', pictures: [{ path: 'C:\\u\\images\\a.png', caption: 'Qwen-Image · 1920x1088 · seed 7' }] });
  assert.deepEqual(pictureLines('Image generated and shown to the user. Model: m. Size: 1x1. Prompt: p').pictures, [{ path: null, caption: 'm · 1x1' }]);
  assert.deepEqual(pictureLines('Hello'), { text: 'Hello', pictures: [] });
});

test("the queue's messages come with hello and state (Send now draws from them); none is []", async () => {
  const { applyEvent, emptyLive } = await import('../js/chat.js');
  const queue = [{ text: 'also this', files: 0, steering: false, canSteer: true }];
  assert.deepEqual(applyEvent(emptyLive(), { e: 'hello', busy: true, queued: 1, queue }).queue, queue);
  assert.deepEqual(applyEvent(emptyLive(), { e: 'state', busy: true, queued: 1, queue }).queue, queue);
  assert.deepEqual(applyEvent(emptyLive(), { e: 'state', busy: false, queued: 0 }).queue, []);
});

test('View thinking on: a new thinking section opens and the older ones shut, an earlier turn\'s too; a tool call keeps its state', () => {
  const think = text => ({ e: 'delta', kind: 'thinking', text });
  const thinkingKeys = s => keyed(s).filter(([p]) => p.t === 'thinking').map(([, k]) => k);
  let s = run({ e: 'hello', busy: true }, think('old'), { e: 'saved' }, think('first'));
  const open = new Set();
  let auto = foldThinking(open, thinkingKeys(s), null, true);
  const [old, first] = thinkingKeys(s);
  assert.deepEqual([...open], [first]);
  s = applyEvent(s, { e: 'tool', name: 'read_file', args: '{}', result: 'OK' });
  const tool = keyed(s).find(([p]) => p.t === 'tool')[1];
  open.add(tool); // the user opens the call
  open.delete(first); // and shuts the thinking: it stays shut until a new section starts
  auto = foldThinking(open, thinkingKeys(s), auto, true);
  assert.deepEqual([...open], [tool]);
  s = applyEvent(s, think('second'));
  const second = thinkingKeys(s)[2];
  auto = foldThinking(open, thinkingKeys(s), auto, true);
  assert.ok(open.has(second) && !open.has(first) && !open.has(old) && open.has(tool));
  // off: every thinking section shuts, the streaming one too; the call is left alone
  auto = foldThinking(open, thinkingKeys(s), auto, false);
  assert.deepEqual([...open], [tool]);
  open.add(first); // off, a tap inside the WORKED row stands
  auto = foldThinking(open, thinkingKeys(s), auto, false);
  assert.ok(open.has(first));
  // on again: only the newest opens
  auto = foldThinking(open, thinkingKeys(s), auto, true);
  assert.deepEqual([...open].sort(), [second, tool].sort());
});

test('a live redraw builds only the part that grew: applyEvent keeps every other part object, and part() reuses their nodes', async () => {
  let s = { ...emptyLive(), parts: [], turn: 0 };
  s = applyEvent(s, { e: 'delta', kind: 'thinking', text: 'Let me look' });
  s = applyEvent(s, { e: 'tool', name: 'read_file', args: '{}', result: 'a long file' });
  s = applyEvent(s, { e: 'delta', kind: 'text', text: 'The cat' });
  const [think, tool] = s.parts;
  s = applyEvent(s, { e: 'delta', kind: 'text', text: ' is grey' });
  assert.equal(s.parts[0], think); assert.equal(s.parts[1], tool); // the same objects: their nodes are reused
  assert.equal(s.parts[2].text, 'The cat is grey');
  const src = (await import('node:fs')).readFileSync(new URL('../js/chat.js', import.meta.url), 'utf8');
  assert.match(src, /let el = built\.get\(p\);\r?\n\s*if \(!el\) built\.set\(p, el = buildPart\(p, key, shown\)\);/);
  // a reused fold is opened or shut as the redraw decides (foldThinking shuts the older thinking), not only opened
  assert.match(src, /el\.querySelectorAll\('details\[data-key\]'\)\.forEach\(d => \{ d\.open = open\.has\(d\.dataset\.key\); \}\)/);
});

test('tool_rerun drops the running turn partial reply; the re-run streams a fresh one, earlier turns stay', () => {
  let s = { ...emptyLive(), parts: [{ t: 'text', text: 'old reply', turn: 0 }], turn: 1 };
  for (const ev of [{ e: 'delta', kind: 'thinking', text: 'hmm' }, { e: 'delta', kind: 'text', text: 'I cannot draw' }, { e: 'tool_rerun', tool: 'generate_image', scope: 'message' },
    { e: 'done' }, { e: 'usage' }, { e: 'delta', kind: 'text', text: 'Here it is' }]) s = applyEvent(s, ev);
  assert.deepEqual(s.parts.map(p => p.text), ['old reply', 'Here it is']);
});

test('a tandem event adds its line to the reply', () => {
  const s = applyEvent(emptyLive(), { e: 'tandem', phase: 'deep', reason: '`npm test` failed twice after edits', model: 'Flash Next' });
  assert.deepEqual(s.parts.map(p => [p.t, p.text]), [['note', 'Switching to Flash Next: `npm test` failed twice after edits']]);
  assert.equal(tandemLine({ phase: 'fast', reason: '`npm test` passes now.', model: 'Qwen4' }), 'Back to Qwen4: `npm test` passes now.');
  assert.equal(tandemLine({ phase: 'suggest', reason: 'x', model: 'Qwen4', partner: 'Flash Next' }), 'Qwen4 looks stuck: x. Use Next message: Flash Next in the options to hand it over.');
});

test('contextCards: one card without contexts; Lead then Partner when the Partner is measured; an unmeasured Partner is one card', () => {
  const one = { nCtx: 1000, used: 250, fraction: 0.25, parts: {} }, lead = { nCtx: 32000, used: 8000, fraction: 0.25, parts: {} }, partner = { nCtx: 64000, used: 9000, fraction: 0.140625, parts: {} };
  assert.deepEqual(contextCards(null, one), [{ title: 'Main Context', context: one }]);
  assert.deepEqual(contextCards(undefined, null), [{ title: 'Main Context', context: null }]);
  assert.deepEqual(contextCards([{ role: 'planner', title: 'Lead Context', context: lead }, { role: 'partner', title: 'Partner Context', context: partner }], one),
    [{ title: 'Lead Context', context: lead }, { title: 'Partner Context', context: partner }]);
  assert.deepEqual(contextCards([{ role: 'planner', title: 'Lead Context', context: lead }, { role: 'partner', title: 'Partner Context', context: null }], one),
    [{ title: 'Main Context', context: one }]);
  assert.deepEqual(contextCards([{ role: 'planner', title: 'Lead Context', context: lead }], one), [{ title: 'Main Context', context: one }]);
});

test('splitShots: a reply\'s browser screenshots apart from its other pictures, each in order', () => {
  const url = p => '/api/file?path=' + encodeURIComponent(p);
  const shot1 = url('C:\\Data\\screenshots\\shot-1.png'), shot2 = url('C:\\Data\\screenshots\\shot-2.jpg'), made = url('C:\\Data\\images\\fox.png');
  assert.deepEqual(splitShots([shot1, made, shot2]), { shots: [shot1, shot2], pictures: [made] });
  assert.deepEqual(splitShots(undefined), { shots: [], pictures: [] });
});

test('seenPicture: the same file whatever its slashes or case; another file is not', () => {
  const url = p => '/api/file?path=' + encodeURIComponent(p);
  const shown = new Set([url('C:\\AO\\images\\dragon 1.png')]);
  assert.equal(seenPicture(shown, url('c:/AO/Images/dragon 1.png')), true);
  assert.equal(seenPicture(shown, url('C:\\AO\\images\\dragon 2.png')), false);
  assert.equal(seenPicture(new Set(), url('C:\\AO\\images\\dragon 1.png')), false);
});

test("a live reply shows each picture and video once: a text's line or a thought's ![](…) of one it shows adds no second element", async () => {
  const { mediaShown, unshownVideos, videoLines, pictureLines } = await import('../js/chat.js');
  // the video's card turned player, its tool result, then the model repeats the result line in its text while it works on
  const s = run(pic('start', { width: 1920, height: 1080, video: true }), pic('done', { path: MP4 }), pic('end'),
    { e: 'tool', name: 'generate_video', args: '{}', result: VIDLINE }, { e: 'delta', kind: 'text', text: 'Done:\n' + VIDLINE });
  const shown = mediaShown(s.parts);
  assert.ok(shown.has(MP4));
  // without this every redraw made the text's copy anew (the same key twice in one draw): the player reloaded and the chat jumped
  assert.deepEqual(unshownVideos(videoLines(s.parts.at(-1).text).videos, shown), []);
  assert.deepEqual(unshownVideos([MP4, MP4], new Set()), [MP4]); // the same video twice in one text: once
  // two generated pictures: both in shown, so their result lines in the text add none
  const url = p => '/api/file?path=' + encodeURIComponent(p);
  const two = run(pic('start', { width: 1, height: 1 }), pic('done', { path: 'C:\\AO\\images\\a.png' }), pic('end'),
    pic('start', { width: 1, height: 1 }), pic('done', { path: 'C:\\AO\\images\\b.png' }), pic('end'));
  const both = mediaShown(two.parts);
  assert.ok(both.has(url('C:\\AO\\images\\a.png')) && both.has(url('C:\\AO\\images\\b.png')));
  const line = 'Image generated and shown to the user. Model: m. Size: 1x1. Saved: C:\\AO\\images\\b.png. Prompt: p';
  assert.ok(pictureLines(line).pictures.every(p => both.has(url(p.path))));
  // a thought's ![](…) of a shown picture goes through md with the reply's shown (a thought without it made a copy each redraw)
  const src = (await import('node:fs')).readFileSync(new URL('../js/chat.js', import.meta.url), 'utf8');
  assert.match(src, /\.fold-body'\)\.append\(md\(p\.text, shown\)\)/);
  assert.match(src, /syncThinking\(\);\r?\n\s*draw\(false\);/); // the View thinking toggle draws anew (drawLive alone remade every medium)
});
