import test from 'node:test';
import assert from 'node:assert/strict';
import { formToJob, setupView, stageView, videoSrc, pollDelay, newVideo, renderNote, pickVideo, setupSheetView } from '../js/videos.js';
import { videoLines } from '../js/chat.js';

test('formToJob clamps the seconds to 1..20, a blank or bad seed is random (-1), the prompt is trimmed', () => {
  assert.equal(formToJob({ seconds: '0' }).seconds, 1);
  assert.equal(formToJob({ seconds: '99' }).seconds, 20);
  assert.equal(formToJob({ seconds: '' }).seconds, 10);
  assert.equal(formToJob({ model: 'minimax-h3' }).model, 'minimax-h3'); // H3 renders as H3, not LTX
  assert.equal(formToJob({ model: 'nope' }).model, '');
  assert.equal(formToJob({ mode: 'balanced' }).mode, 'balanced');
  assert.equal(formToJob({ mode: 'ultra' }).mode, 'ultra');
  assert.equal(formToJob({ mode: 'nope' }).mode, 'fast');
  assert.equal(formToJob({ planner: 'reviewer' }).planner, 'reviewer');
  assert.equal(formToJob({}).planner, '');
  assert.equal(formToJob({ seed: '' }).seed, -1);
  assert.equal(formToJob({ seed: 'x' }).seed, -1);
  assert.equal(formToJob({ seed: ' 42 ' }).seed, 42);
  assert.deepEqual(formToJob({ prompt: ' a fox ', negative: ' n ', seconds: '5', fps: '30', aspect: '9:16', seed: '7' }),
    { prompt: 'a fox', negative: 'n', seconds: 5, fps: 30, aspect: '9:16', seed: 7, megapixels: 1,
      model: '', encoder: '', split: false, onTwos: false, replan: false, plan: true, planner: '', upscale: false, upscaleTo: 1080, mode: 'fast', strength: 0.7, compression: 18 });
  assert.equal(formToJob({ upscale: true }).upscale, true); // the upscale switch and its size go with the job's settings
  assert.equal(formToJob({ upscaleTo: 2160 }).upscaleTo, 2160);
  assert.equal(formToJob({ upscaleTo: 999 }).upscaleTo, 1080); // not 1080, 1440 or 2160: 1080
  assert.equal(formToJob({ plan: false, split: true }).split, false); // the planner off: no shots
  assert.equal(formToJob({ replan: true }).replan, true); // Plan the shots again: off unless switched on
  assert.equal(formToJob({}).aspect, '16:9');
  assert.equal(formToJob({}).fps, 24);
});

test('setupView: no engine installs, missing models download (or ask for the token), else ready', () => {
  assert.equal(setupView({ engine: null }).show, 'install');
  assert.equal(setupView({ engine: {}, missing: [{ name: 'a', size: 1 }] }).show, 'models');
  assert.equal(setupView({ engine: {}, missing: [1], tokenNeeded: true }).show, 'token');
  assert.equal(setupView({ engine: {}, missing: [] }).show, 'ready');
  assert.ok(setupView({ engine: {}, missing: [{ name: 'a', size: 2 * 2 ** 30 }] }).text.includes('2.0 GB'));
});

test('stageView: busy shows the status and percent; a job seen running that has ended is done; setup shows its own words', () => {
  assert.deepEqual(stageView({ busy: true, percent: 41.6, status: 'Sampling' }, false), { mode: 'busy', text: 'Sampling', pct: '42%', bar: 41.6 });
  assert.equal(stageView({ busy: false }, true).mode, 'done');
  assert.equal(stageView({ busy: false }, false).mode, 'none');
  assert.deepEqual(stageView({ busy: false, setup: { running: true, percent: 10, text: 'Downloading' } }, false), { mode: 'setup', text: 'Downloading', pct: '10%', bar: 10 });
});

test('stageView: a failed video shows its error as a red card until it is closed or a video starts; the bar runs 0 to 100', () => {
  assert.deepEqual(stageView({ busy: false, error: 'The shot plan failed: shot 3 repeats' }, true), { mode: 'error', text: 'The shot plan failed: shot 3 repeats' });
  assert.deepEqual(stageView({ busy: false, error: 'ComfyUI stopped answering' }, false), { mode: 'error', text: 'ComfyUI stopped answering' });
  assert.equal(stageView({ busy: true, percent: 150, status: 'x', error: 'old' }, false).bar, 100);
  assert.equal(stageView({ busy: true, status: 'Planning shots…' }, false).bar, 0);
});

test("the stage shows ComfyUI's step and percent; a finished job's video (new in the gallery) goes on the stage", () => {
  assert.deepEqual(stageView({ busy: true, percent: 37.5, status: 'Load Diffusion Model · Step 3/8' }, false), { mode: 'busy', text: 'Load Diffusion Model · Step 3/8', pct: '38%', bar: 37.5 });
  const old = { path: 'C:\\v\\old.mp4' }, made = { path: 'C:\\v\\new.mp4', url: '/api/videos/file?path=new' };
  assert.equal(newVideo([old], [made, old]), made);
  assert.equal(newVideo([old], [old]), null);
  assert.equal(newVideo([], []), null);
});

test('videoSrc encodes the path; pollDelay is 1 s busy, 5 s idle', () => {
  assert.equal(videoSrc('C:\\v\\a b.mp4'), '/api/videos/file?path=C%3A%5Cv%5Ca%20b.mp4');
  assert.equal(pollDelay(true), 1000);
  assert.equal(pollDelay(false), 5000);
});

test("a chat's video ChatResult line becomes its path; the rest of the text stays", () => {
  const line = 'Video generated and shown to the user. Size: 1344x768. Length: 10 s at 24 fps. Seed: 7. Saved: C:\\u\\videos\\a b.mp4. Prompt: a fox';
  assert.deepEqual(videoLines(line), { text: '', videos: ['C:\\u\\videos\\a b.mp4'] });
  assert.deepEqual(videoLines('Here:\n' + line), { text: 'Here:', videos: ['C:\\u\\videos\\a b.mp4'] });
  assert.deepEqual(videoLines('Hello'), { text: 'Hello', videos: [] });
});

test('reuse: the same key in a later draw is the same element; twice in one draw, or fresh, makes a new one', async () => {
  const { reuse } = await import('../js/chat.js');
  const cache = new Map(), make = () => ({ dataset: {} });
  const a = reuse(cache, 'k', 1, make);
  assert.equal(reuse(cache, 'k', 2, make), a); // a redraw keeps the playing video
  const b = reuse(cache, 'k', 2, make); // the same video twice in one draw
  assert.notEqual(b, a);
  assert.notEqual(reuse(cache, 'k', 3, make, true), b);
});

test('reuse: an element that errored (and was swapped for "video missing") is not handed back by the next draw', async () => {
  const { reuse } = await import('../js/chat.js');
  const cache = new Map(), make = () => ({ dataset: {} });
  const a = reuse(cache, 'k', 1, make);
  a.dataset.failed = '1'; // what the video's onerror sets before it replaces itself
  const b = reuse(cache, 'k', 2, make);
  assert.notEqual(b, a);
  assert.equal(reuse(cache, 'k', 3, make), b); // the fresh one is kept as usual
});

test('formToJob keeps Quality to 0.25..2 MP; qualityLine sizes it, estimates VRAM and turns red over the card', async () => {
  assert.equal(formToJob({ megapixels: '3' }).megapixels, 2);
  assert.equal(formToJob({ megapixels: '0.1' }).megapixels, 0.25);
  assert.equal(formToJob({}).megapixels, 1);
  const { qualityLine } = await import('../js/videos.js');
  const vram = { fixedGb: 9, perMpFrameGb: 0.012, totalGb: 16 };
  assert.equal(qualityLine('1', '10', '24', '16:9', vram).size, '1.00 MP · about 1344×768');
  assert.equal(qualityLine('1', '10', '24', '16:9', vram).band, 'green');
  const big = qualityLine('2', '20', '24', '16:9', vram);
  assert.equal(big.band, 'red');
  assert.ok(big.text.includes('of 16 GB VRAM') && big.text.includes('run out'));
  assert.equal(qualityLine('1', '10', '24', '16:9', { ...vram, totalGb: 13 }).band, 'amber');
  assert.equal(qualityLine('1', '10', '24', '16:9', { ...vram, totalGb: 0 }).band, '');
});

test('renderNote: a line only when the primary PC renders the videos', () => {
  assert.equal(renderNote({ onPrimary: true }), 'Renders on the primary PC');
  assert.equal(renderNote({ onPrimary: false }), '');
  assert.equal(renderNote({}), '');
  assert.equal(renderNote(null), '');
});

test('pickVideo keeps the selected path while it is in the gallery, else the newest; a finished job selects its new video', () => {
  const g = [{ path: 'c' }, { path: 'b' }, { path: 'a' }];
  assert.equal(pickVideo(g, 'b'), 'b');
  assert.equal(pickVideo(g, 'gone'), 'c');
  assert.equal(pickVideo(g, ''), 'c');
  assert.equal(pickVideo(g, 'b', { path: 'c' }), 'c');
  assert.equal(pickVideo([], 'b'), '');
  assert.equal(pickVideo(undefined, ''), '');
});

test('formToJob: split keeps the seconds to 30, off to 20; strength to 0.5..1, compression to 0..100, mode fast or quality', () => {
  assert.equal(formToJob({ seconds: '25', split: true }).seconds, 25);
  assert.equal(formToJob({ seconds: '99', split: true }).seconds, 30);
  assert.equal(formToJob({ seconds: '25', split: false }).seconds, 20);
  assert.equal(formToJob({ strength: '2' }).strength, 1);
  assert.equal(formToJob({ strength: '0.1' }).strength, 0.5);
  assert.equal(formToJob({ compression: '150' }).compression, 100);
  assert.equal(formToJob({ mode: 'quality' }).mode, 'quality');
  assert.equal(formToJob({ mode: 'x' }).mode, 'fast');
  assert.equal(formToJob({ model: 'uncensored' }).model, 'uncensored');
  assert.equal(formToJob({ model: 'other' }).model, '');
});

test('qualityLine: split on and 10 s or more estimates one 6 s shot; under 10 s, or split off, the whole length', async () => {
  const { qualityLine } = await import('../js/videos.js');
  const vram = { fixedGb: 9, perMpFrameGb: 0.012, totalGb: 16 };
  const shot = qualityLine('1', '25', '24', '16:9', vram, true), six = qualityLine('1', '6', '24', '16:9', vram, false);
  assert.equal(shot.text, six.text + ' · per shot');
  assert.equal(qualityLine('1', '9', '24', '16:9', vram, true).text, qualityLine('1', '9', '24', '16:9', vram, false).text);
  assert.equal(qualityLine('2', '20', '24', '16:9', vram, false).band, 'red');
  assert.equal(qualityLine('2', '20', '24', '16:9', vram, false).fill, 1);
  assert.ok(Math.abs(six.fill - (9 + 0.012 * 145) / 16) < 1e-9);
});

test('qualityLine: a film is estimated by its parts, at the size that fits the card', async () => {
  const { qualityLine } = await import('../js/videos.js');
  const vram = { fixedGb: 9, perMpFrameGb: 0.023, totalGb: 15.92, film: true };
  const two = qualityLine('1', '20', '24', '16:9', vram, true), one = qualityLine('0.5', '20', '24', '16:9', vram, true), fine = qualityLine('2', '8', '24', '16:9', vram, true);
  assert.match(two.text, / · in 2 parts$/);
  assert.match(two.size, /^1\.00 MP/);
  assert.ok(!/part|shot|run out/.test(one.text), one.text);
  assert.match(fine.size, /^1\.\d\d MP · about .* \(the most your card holds\)$/);
  assert.notEqual(fine.band, 'red');
  assert.match(qualityLine('1', '20', '24', '16:9', { ...vram, film: false }, true).text, / · per shot$/);
});

test('encoderChoices marks the model\'s recommended encoder; sourceLine; negLabel counts the terms', async () => {
  const { encoderChoices, sourceLine, negLabel } = await import('../js/videos.js');
  const r = { encoders: [{ id: 'a', name: 'Gemma 4 12B (LTX 2.5)' }, { id: 'b', name: 'Gemma 4 12B uncensored (community merge)' }], recommended: { '': 'a', uncensored: 'b' },
    models: [{ id: '', name: 'LTX 2.5' }, { id: 'uncensored', name: 'LTX 2.5 Uncensored (community merge, NSFW)' }], engine: {}, missing: [], ready: true };
  assert.deepEqual(encoderChoices(r, 'uncensored').map(c => c.label), ['Gemma 4 12B (LTX 2.5)', 'Gemma 4 12B uncensored (community merge) (recommended)']);
  assert.equal(sourceLine(r, 'uncensored', 'a').text, 'LTX 2.5 Uncensored · Gemma 4 12B — ready');
  assert.equal(sourceLine({ ...r, engine: null }, '', 'a').text, 'Setup needed');
  assert.equal(sourceLine({ onPrimary: true, ready: true }, '', '').text, 'Renders on the primary PC');
  assert.equal(negLabel('blur, , warp,flicker'), 'Negative prompt · 3 terms');
  // MiniMax H3 reads prompts with its own Qwen3-VL only; the LTX models never list it
  const h3 = { encoders: [{ id: 'a', name: 'Gemma', models: ['', 'uncensored'] }, { id: 'q', name: 'Qwen3-VL 32B (MiniMax H3)', models: ['minimax-h3'] }], recommended: { '': 'a', 'minimax-h3': 'q' } };
  assert.deepEqual(encoderChoices(h3, 'minimax-h3').map(c => c.label), ['Qwen3-VL 32B (MiniMax H3) (recommended)']);
  assert.deepEqual(encoderChoices(h3, '').map(c => c.value), ['a']);
  const { lookLine, modelNote } = await import('../js/videos.js');
  assert.equal(lookLine('minimax-h3', 'fast', 0.7, 18), 'Turbo LoRA · 4 steps');
  assert.equal(lookLine('minimax-h3', 'balanced', 0.85, 13), 'Turbo LoRA · 8 steps');
  assert.equal(lookLine('minimax-h3', 'quality', 1, 8), 'Turbo LoRA · 12 steps');
  assert.equal(lookLine('minimax-h3', 'ultra', 1, 8), '20 steps');
  assert.equal(lookLine('', 'fast', 0.7, 18), 'Strength 0.70 · Compression 18 %');
  const page = { models: [{ id: '', name: 'LTX 2.5', note: '' }, { id: 'minimax-h3', name: 'MiniMax H3', note: 'Not for use in the US, EU, UK or South Korea.' }] };
  assert.match(modelNote(page, 'minimax-h3'), /^Not for use in the US, EU, UK or South Korea\. H3 renders at 24 fps/);
  assert.equal(modelNote(page, ''), '');
  assert.equal(negLabel(''), 'Negative prompt · empty');
});

test('Video Generation: the Generation / Gallery switch, Shot in two rows, the planner under Split, and nothing scrolls sideways', async () => {
  const fs = await import('node:fs');
  const read = f => fs.readFileSync(new URL('../' + f, import.meta.url), 'utf8').replace(/\r\n/g, '\n');
  const html = read('index.html'), css = read('styles.css'), js = read('js/videos.js');
  const page = html.slice(html.indexOf('id="view-videos"'), html.indexOf('id="view-skills"'));
  assert.match(page, /<header class="vhead">[\s\S]*id="vidswitch"[\s\S]*data-seg-on="gen"[^>]*>Generation<[\s\S]*data-seg-on="gallery"[^>]*>Gallery<[\s\S]*<\/header>/);
  assert.match(page, /<span>Duration<\/span>[\s\S]*<span>Frame rate<\/span>[\s\S]*<label class="span"><span>Aspect<\/span>/);
  assert.match(css, /\.fields\.vidshot \{ grid-template-columns: repeat\(2, minmax\(0, 1fr\)\)/);
  assert.match(css, /\.vidpromptbox > textarea \{ min-height: 150px; \}/);
  // the desktop's two columns only on a large screen with a mouse; phones and iPads get the switch
  assert.match(js, /classList\.toggle\('vbig', pinned\.matches && fine\.matches\)/);
  assert.match(css, /body\.vbig #view-videos \.vbody \{ display: grid;/);
  assert.doesNotMatch(css, /body\.pinned #(view-videos|vidform|vidstage|vidmain)/);
  assert.match(css, /body:not\(\.vbig\) #view-videos\[data-vview="gallery"\]:not\(\.vopen\) \.vidview \{ display: none; \}/);
  assert.match(js, /\$\('#vidplannerrow'\)\.hidden = !isOn\('#vidsplit'\)/);
  assert.match(css, /\.view \{[^}]*overflow-x: clip;/);
  assert.match(css, /\.fields \{ display: grid; grid-template-columns: minmax\(0, 1fr\) minmax\(0, 1fr\);/);
});

test('the first frame thumbnail is a blob: URL (the CSP allows blob: pictures, not data:), freed when replaced or removed', async () => {
  const fs = await import('node:fs');
  const js = fs.readFileSync(new URL('../js/videos.js', import.meta.url), 'utf8').replace(/\r\n/g, '\n');
  assert.match(js, /\$\('#viddropthumb'\)\.src = thumb = URL\.createObjectURL\(file\)/);
  assert.doesNotMatch(js, /\$\('#viddropthumb'\)\.src = frame/);
  assert.equal(js.match(/if \(thumb\) URL\.revokeObjectURL\(thumb\)/g)?.length, 3); // a file replaced, removed, or the saved first frame shown in its place
});

test('setupSheetView: only what is needed, files wait for ComfyUI, Sage counts only when ticked', () => {
  const items = [{ kind: 'engine', id: 'engine', name: 'ComfyUI', size: 2 ** 31 }, { kind: 'file', id: 'a.safetensors', name: 'a.safetensors', size: 2 ** 30 },
    { kind: 'sage', id: 'sage', name: 'Sage', size: 2 ** 28, optional: true }];
  const v = setupSheetView(items);
  assert.deepEqual(v.rows.map(r => [r.label, r.waits]), [['Install', false], ['Download', true], ['Install', true]]);
  assert.equal(v.total, '2 to download · 3.0 GB');
  assert.equal(setupSheetView(items, true).total, '3 to download · 3.3 GB');
  assert.equal(setupSheetView(items.slice(1)).rows[0].waits, false); // ComfyUI installed: a file downloads at once
  assert.equal(setupSheetView([]).canAll, false);
});
