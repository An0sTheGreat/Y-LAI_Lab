// The Images screen: the desktop's Images page on the phone (GET /api/images and its status, generate, the queue, the live preview,
// the gallery, the viewer, delete). The form <-> settings mapping, which fields a model shows and the stage's state are pure (Node
// tests them); the DOM part loads only in a page.
import { api, apiUrl } from './api.js';
import { h } from './h.js';
import { longPress, aspectOptions, flipRatio, tookText, deleteText } from './util.js';

/* ---------- pure ---------- */
export const SOURCES = [['local', 'This PC'], ['shared', 'Primary PC'], ['remote', 'OpenRouter']];
// The model picker's groups, in SOURCES order; an empty group is left out.
export const groupModels = models => SOURCES.map(([src, label]) => [label, models.filter(m => m.source === src)]).filter(([, ms]) => ms.length);
// What a model runs with: a model with a turbo LoRA (lora: {on, strength, plain}) has its own steps, guidance and negative with the
// LoRA, plain's without it.
export const runOf = (model, turbo = true) => model?.lora && !turbo ? model.lora.plain : { steps: model?.steps, cfg: model?.cfg, negative: !!model?.negative };
// Which fields a model shows: the negative prompt when it takes one; steps, guidance, width/height and seed only for a model run on a
// PC (OpenRouter is sent the prompt and the nearest aspect ratio, as the desktop's _imgLocalOnly); the Turbo LoRA switch for a model
// with one, and its strength while the switch is on.
export const fieldsFor = (model, turbo = true) => ({ negative: !!runOf(model, turbo).negative, local: !!model && model.source !== 'remote',
  lora: !!model?.lora, strength: !!model?.lora && turbo });
// The Turbo LoRA switch flipped (the desktop's TurboFlip): steps and guidance still at the other side's defaults follow it; typed ones stay.
export function turboFlip(model, on, steps, cfg) {
  const from = runOf(model, !on), to = runOf(model, on);
  return { steps: Number(steps) === from.steps ? String(to.steps) : steps, cfg: Number(cfg) === from.cfg ? String(to.cfg) : cfg };
}
export const strengthText = v => Number(v).toFixed(2);
// A locked size: the height for this width at the aspect ratio ("3:2"), a multiple of the model's step; null for Custom.
export function lockedHeight(aspect, width, multiple = 64) {
  const m = /^(\d+):(\d+)$/.exec(aspect || ''), step = multiple > 0 ? multiple : 1;
  return m && width > 0 ? Math.max(step, Math.round(width * m[2] / m[1] / step) * step) : null;
}

// The form's values (strings and booleans, as the inputs hold them) from the PC's settings; a random seed (-1) is an empty box.
export const settingsToForm = s => ({
  model: s.model || '', prompt: s.prompt || '', negative: s.negative || '', steps: String(s.steps ?? ''), cfg: String(s.cfg ?? ''),
  aspect: s.aspect || '', width: String(s.width || ''), height: String(s.height || ''), unlocked: !!s.unlocked,
  count: String(s.count || 1), seed: s.seed >= 0 ? String(s.seed) : '', lowVram: !!s.lowVram,
  turbo: s.turbo !== false, loraStrength: String(s.loraStrength ?? 1) });

// The settings to send from the form: numbers, the count kept to 1..maxBatch, an empty or bad seed is random (-1, as ReadSeed),
// no negative for a model without one, the picked quant only when it differs from the one the PC runs (a quant picked on the PC
// since stays).
export function formToSettings(f, model, maxBatch = 20) {
  const int = v => parseInt(v, 10), seed = /^\s*\d+\s*$/.test(f.seed) ? int(f.seed) : -1, turbo = f.turbo !== false;
  const lora = model?.lora ? { turbo, loraStrength: Math.min(1.5, Math.max(0.1, parseFloat(f.loraStrength) || 1)) } : {};
  return { ...lora, ...(model?.quants?.length && f.quant !== model.quant ? { quant: f.quant } : {}),
    model: f.model, prompt: f.prompt.trim(), negative: fieldsFor(model, turbo).negative ? f.negative.trim() : '',
    steps: int(f.steps) || null, cfg: Number.isFinite(parseFloat(f.cfg)) ? parseFloat(f.cfg) : null, /* empty: the model's default */ aspect: f.aspect, width: int(f.width) || 0, height: int(f.height) || 0,
    unlocked: !!f.unlocked, count: Math.min(maxBatch, Math.max(1, int(f.count) || 1)), seed, lowVram: !!f.lowVram };
}

export const pictureUrl = path => '/api/file?path=' + encodeURIComponent(path);
// The stage card from /api/images/status: 'busy' (text, the percentage pill, the preview frame), 'done' (the newest picture, once
// a job seen running here has ended) or 'none'.
export function stageView(st, sawBusy) {
  if (st?.busy) {
    const p = typeof st.progress === 'number' ? Math.round(Math.min(1, Math.max(0, st.progress)) * 100) + '%' : '';
    return { mode: 'busy', text: st.text || '', pct: p, frame: st.frame || 0 };
  }
  return sawBusy && st?.latest ? { mode: 'done', src: pictureUrl(st.latest) } : { mode: 'none' };
}
// The next status poll: every second while a job runs, every 5 s while idle.
export const pollDelay = busy => busy ? 1000 : 5000;

/* ---------- the screen ---------- */
if (typeof document !== 'undefined') {
  const { registerScreen, fail, toast, confirmSheet, deletesForGood, pinned } = await import('./main.js');
  const { openViewer, viewerRemove, closeViewer } = await import('./viewer.js');
  const $ = s => document.querySelector(s);
  const view = $('#view-images'), form = $('#imgform'), card = $('#imgstage'), shot = card.querySelector('.pcard-img');
  const [, , status, step, pill] = card.children;
  let aspects = [], models = [], maxBatch = 20, pictures = [], gen = 0, timer = 0, sawBusy = false;
  let sel = 0; // the gallery's picture in the big view (a pinned screen)
  const big = $('#imgbig'), imgview = $('#imgview');
  // Steps and Guidance's sliders (a pinned screen) follow their boxes
  const syncSliders = () => form.querySelectorAll('[data-for]').forEach(r => { r.value = field(r.dataset.for).value || r.min; });
  const field = name => form.elements[name];
  const model = () => models.find(m => m.id === field('model').value);
  const lock = $('#imglock'), lowVram = $('#imglowvram'), turbo = $('#imgturbo'), strengthVal = $('#imgstrengthval');
  let loras = {}; // model id -> {on, strength}: each model's Turbo LoRA switch and strength, as the PC remembers them per recipe
  const turboOn = () => turbo.classList.contains('on');
  const loraOf = m => loras[m.id] ??= { on: m.lora.on, strength: m.lora.strength };
  let quantPicks = {}; // model id -> quant key: each model's pick here, the one it runs until changed
  // The quant picker: a model with a quant list (a row of the PC's Images page) shows it, its labels as the page words them.
  function drawQuant() {
    const m = model(), qs = m?.quants || [];
    $('#imgquant').hidden = !qs.length;
    field('quant').replaceChildren(...qs.map(q => h('option', { value: q.key }, q.label)));
    if (qs.length) field('quant').value = quantPicks[m.id] ??= m.quant;
  }
  function drawModels(value) {
    field('model').replaceChildren(...groupModels(models).map(([label, ms]) =>
      h('optgroup', { label }, ms.map(m => h('option', { value: m.id }, m.name + (m.note ? ` (${m.note})` : ''))))));
    field('model').value = value;
    drawQuant();
  }

  function showFields() {
    const f = fieldsFor(model(), turboOn());
    form.querySelectorAll('[data-neg]').forEach(el => { el.hidden = !f.negative; });
    form.querySelectorAll('[data-local]').forEach(el => { el.hidden = !f.local; });
    form.querySelectorAll('[data-lora]').forEach(el => { el.hidden = !f.lora; });
    form.querySelectorAll('[data-strength]').forEach(el => { el.hidden = !f.strength; });
  }
  // The switch and slider show the picked model's own (on and 1 for a model without a LoRA, where both are hidden).
  function drawLora() {
    const m = model(), l = m?.lora ? loraOf(m) : { on: true, strength: 1 };
    turbo.classList.toggle('on', l.on);
    field('loraStrength').value = l.strength;
    strengthVal.textContent = strengthText(l.strength);
  }
  // The presets in the orientation of `current` (portrait shows them flipped, as the desktop's swap).
  function drawAspects(current) {
    field('aspect').replaceChildren(...aspectOptions(aspects, current).map(([v, label]) => h('option', { value: v }, label)));
    field('aspect').value = current;
  }
  function relock() {
    const height = lock.classList.contains('on') ? null : lockedHeight(field('aspect').value, +field('width').value, model()?.multiple);
    if (height) field('height').value = height;
  }
  function fill(s, picture = false) {
    const f = settingsToForm(s);
    drawAspects(f.aspect);
    for (const k of ['model', 'prompt', 'negative', 'steps', 'cfg', 'aspect', 'width', 'height', 'count', 'seed']) field(k).value = f[k];
    lock.classList.toggle('on', f.unlocked); // on: unlocked, any size as typed
    lowVram.classList.toggle('on', f.lowVram);
    if (picture && model()?.lora) loras[model().id] = { on: f.turbo, strength: +f.loraStrength }; // a picture's own, as the page applies it
    drawLora();
    drawQuant();
    showFields();
    syncSliders();
  }
  const read = () => formToSettings({ ...Object.fromEntries(new FormData(form)), unlocked: lock.classList.contains('on'),
    lowVram: lowVram.classList.contains('on'), turbo: turboOn() }, model(), maxBatch);

  // The grid shows each picture's thumb (a small JPEG the phone keeps), newest first; the viewer and big view load the file.
  function drawGallery() {
    $('#imggallery').replaceChildren(...pictures.map((p, i) => {
      const el = h('img', { class: 'imgthumb' + (i === sel ? ' on' : ''), loading: 'lazy', decoding: 'async', // lazy before src: set after, a fetch may have begun
        fetchpriority: i < 12 ? 'high' : 'low', src: apiUrl(p.thumb || p.url), alt: '',
        onclick: () => pinned.matches ? pick(i) : showPicture(i) });
      longPress(el, () => askDelete(p.path));
      const took = tookText(p.took); // its time to make, at the lower left
      return took ? h('div', { class: 'imgcell' }, el, h('span', { class: 'gentime' }, took)) : el;
    }));
    $('#imgempty').hidden = pictures.length > 0;
    $('#imgcount').textContent = pictures.length || '';
    drawBig();
  }
  // The big view (a pinned screen, as the desktop): the picked picture; a new one picks the newest.
  function drawBig() {
    if (sel >= pictures.length) sel = 0;
    const p = pictures[sel], src = p ? apiUrl(p.url) : '';
    big.hidden = !p;
    if (big.dataset.src !== src) { big.dataset.src = src; if (src) big.src = src; }
  }
  function pick(i) { sel = i; drawGallery(); }

  // all: the form too (on show); a new picture from the poll refreshes only the gallery, so typing in the form is kept.
  async function load(mine, all = true) {
    let r;
    try { r = await api.get('/api/images'); } catch (err) { if (mine === gen) fail(err); return; }
    if (mine !== gen) return;
    models = r.models || [];
    maxBatch = r.maxBatch || 20;
    pictures = r.pictures || [];
    if (!all) return drawGallery();
    loras = {}; quantPicks = {}; // the PC's switches and quants afresh (a gallery-only load keeps the flips made here)
    $('#imgnomodels').hidden = models.some(m => m.source === 'local');
    drawModels('');
    aspects = r.aspects || []; // {name, ratio} from the server
    field('count').replaceChildren(...Array.from({ length: maxBatch }, (_, i) => h('option', { value: i + 1 }, i + 1)));
    fill(r.settings || {});
    drawGallery();
  }

  function drawStage(st) {
    const v = stageView(st, sawBusy);
    card.hidden = v.mode === 'none';
    status.hidden = v.mode !== 'busy';
    if (v.mode === 'done') {
      if (card.dataset.src !== v.src) { card.dataset.src = v.src; card.dataset.frame = ''; shot.src = apiUrl(v.src); shot.hidden = false; }
      step.textContent = ''; pill.hidden = true;
      return;
    }
    if (v.mode !== 'busy') return;
    delete card.dataset.src;
    if (step.textContent !== v.text) step.textContent = v.text;
    if (pill.textContent !== v.pct) { pill.textContent = v.pct; pill.hidden = !v.pct; }
    if (card.dataset.frame !== String(v.frame)) { // a new preview: the only time src is set (the route is no-store)
      card.dataset.frame = v.frame;
      if (v.frame) shot.src = apiUrl('/api/images/preview?frame=' + v.frame);
      else card.classList.remove('shot');
      shot.hidden = !v.frame;
    }
  }

  function drawQueue(queue) {
    const n = queue.length;
    $('#imgqueued').hidden = !n;
    $('#imgqueued').textContent = `${n} queued`;
    if (!n) $('#imgqueue').hidden = true;
    $('#imgqueue .imgqlist').replaceChildren(...queue.map(q => h('div', { class: 'rowline' },
      h('div', {}, h('b', {}, q.prompt || 'Picture'), h('small', {}, q.seed >= 0 ? `Seed ${q.seed}` : 'Random seed')),
      h('button', { class: 'iconbtn sm', 'aria-label': 'Remove from the queue', onclick: () =>
        api.post('/api/images/unqueue', { index: q.index }).then(() => poll(gen), fail) }, '✕'))));
  }

  // Polls while the Images screen is shown (a hidden view, a new show or a PC switch ends this loop).
  let pollSeq = 0; // the newest poll call; an older one in flight stops instead of starting a second loop
  async function poll(mine) {
    const me = ++pollSeq;
    clearTimeout(timer);
    if (mine !== gen || !view.classList.contains('on')) return;
    let st;
    try { st = await api.get('/api/images/status'); } catch (err) { if (mine === gen) fail(err); return; }
    if (mine !== gen || me !== pollSeq) return;
    if (st.busy) sawBusy = true;
    $('#imgcancel').hidden = !st.busy;
    drawStage(st);
    drawQueue(st.queue || []);
    if (st.latest && st.latest !== pictures[0]?.path) { sel = 0; load(mine, false); } // a new picture: the gallery's newest, shown
    timer = setTimeout(() => poll(mine), pollDelay(st.busy));
  }

  /* the viewer (viewer.js): the gallery's pictures, with Use these settings and Delete */
  const srcOf = p => apiUrl(p.url);
  function showPicture(i) {
    openViewer(pictures.map(p => ({ src: srcOf(p), path: p.path })), i, { actions: [
      { label: 'Use these settings', run: x => useSettings(x.path) },
      { label: 'Delete', icon: 'trash', run: x => askDelete(x.path) },
    ] });
  }
  async function useSettings(path) {
    let s;
    try { s = await api.get('/api/images/picture?path=' + encodeURIComponent(path)); }
    catch (err) { if (err.status === 404) toast('No settings were saved with this picture'); else fail(err); return; }
    fill(s, true);
    closeViewer();
    view.querySelector('.vbody').scrollTop = form.scrollTop = 0;
  }

  async function askDelete(path) {
    confirmSheet('Delete picture', deleteText('picture', $('[data-pc-name]').textContent, await deletesForGood()), async () => {
      try { await api.post('/api/picture/delete', { path }); } catch (err) { fail(err); return; }
      const i = pictures.findIndex(p => p.path === path);
      if (i >= 0) { viewerRemove(pictures[i].path); pictures.splice(i, 1); }
      drawGallery();
      toast('Picture deleted');
    });
  }

  function show() {
    const mine = ++gen;
    sawBusy = false;
    card.hidden = true;
    closeViewer();
    load(mine).then(() => poll(mine));
  }

  // Another PC (main.js usePc): the loop and any load on its way are the old PC's.
  document.addEventListener('ao:pc', () => { gen++; clearTimeout(timer); });

  registerScreen('images', {
    mount() {
      field('model').addEventListener('change', () => {
        const m = model();
        drawLora();
        drawQuant();
        const run = runOf(m, turboOn());
        if (run.steps) field('steps').value = run.steps; // a new model brings its own steps and guidance, as on the PC
        if (run.cfg != null) field('cfg').value = run.cfg;
        syncSliders();
        showFields();
        relock();
      });
      field('quant').addEventListener('change', e => { if (model()) quantPicks[model().id] = e.target.value; });
      field('aspect').addEventListener('change', relock);
      $('#imgswap').addEventListener('click', () => {
        drawAspects(flipRatio(field('aspect').value));
        [field('width').value, field('height').value] = [field('height').value, field('width').value];
        relock();
      });
      field('width').addEventListener('input', relock);
      lock.addEventListener('click', () => { lock.classList.toggle('on'); relock(); });
      lowVram.addEventListener('click', () => lowVram.classList.toggle('on'));
      turbo.addEventListener('click', () => {
        const m = model();
        if (!m?.lora) return;
        const on = loraOf(m).on = !turboOn();
        turbo.classList.toggle('on', on);
        const f = turboFlip(m, on, field('steps').value, field('cfg').value);
        [field('steps').value, field('cfg').value] = [f.steps, f.cfg];
        syncSliders();
        showFields();
      });
      field('loraStrength').addEventListener('input', e => {
        strengthVal.textContent = strengthText(e.target.value);
        if (model()?.lora) loraOf(model()).strength = +e.target.value;
      });
      form.addEventListener('submit', async e => {
        e.preventDefault();
        const s = read();
        card.style.setProperty('--ar', (s.height || 1) / (s.width || 1));
        let r;
        try { r = await api.post('/api/images/generate', { settings: s }); } catch (err) { fail(err); return; }
        toast(r?.queued > 1 ? `${r.queued} pictures queued` : 'Picture queued');
        poll(gen);
        if (s.quant) { // a file on this PC as the quant makes the row's id local:<file>: the PC's models afresh, the rest of the form kept
          const mine = gen;
          try { r = await api.get('/api/images'); } catch { return; }
          if (mine !== gen) return;
          models = r.models || []; quantPicks = {}; // keyed by id, which the pick may have changed: the PC's afresh
          drawModels(r.settings?.model || s.model);
        }
      });
      $('#imgqueued').addEventListener('click', () => { $('#imgqueue').hidden = !$('#imgqueue').hidden; });
      $('#imgcancel').addEventListener('click', () => api.post('/api/images/cancel').then(() => poll(gen), fail));
      shot.addEventListener('load', () => card.classList.add('shot'));
      form.querySelectorAll('[data-for]').forEach(r => {
        r.addEventListener('input', () => { field(r.dataset.for).value = r.value; });
        field(r.dataset.for).addEventListener('input', syncSliders);
      });
      big.addEventListener('click', () => showPicture(sel));
      // 100% (its own pixels, scrolling), Fit (the default) or Full size (the viewer)
      view.querySelectorAll('[data-zoom]').forEach(b => b.addEventListener('click', () => {
        if (b.dataset.zoom === 'full') { if (pictures[sel]) showPicture(sel); return; }
        imgview.classList.toggle('actual', b.dataset.zoom === 'actual');
        view.querySelectorAll('[data-zoom]').forEach(x => x.classList.toggle('on', x === b));
      }));
    },
    show,
  });
}
