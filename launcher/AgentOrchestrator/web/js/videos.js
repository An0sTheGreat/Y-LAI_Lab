// The Video Generation screen: the desktop's tab on the phone (GET /api/videos and its status, generate, the queue, the setup steps,
// the gallery, delete). The form -> job mapping, the setup card's state and the stage's state are pure (Node tests them); the DOM
// part loads only in a page.
import { api, apiUrl } from './api.js';
import { h, icon } from './h.js';
import { videoSrc } from './util.js';

export { videoSrc };

/* ---------- pure ---------- */
const clamp = (v, lo, hi, fallback) => { const n = parseInt(v, 10); return Number.isFinite(n) ? Math.min(hi, Math.max(lo, n)) : fallback; };
const mpOf = v => { const n = parseFloat(v); return Number.isFinite(n) ? Math.round(Math.min(2, Math.max(0.25, n)) * 100) / 100 : 1; };
// The job to send from the form's strings: seconds kept to 1..20, Quality to 0.25..2 MP, a blank or bad seed is random (-1).
export const formToJob = f => ({
  prompt: (f.prompt || '').trim(), negative: (f.negative || '').trim(), seconds: clamp(f.seconds, 1, 20, 10), fps: clamp(f.fps, 1, 60, 24),
  aspect: f.aspect || '16:9', seed: /^\s*\d+\s*$/.test(f.seed || '') ? parseInt(f.seed, 10) : -1, megapixels: mpOf(f.megapixels) });

// The Quality line, as the desktop's (VideoGen.ScaledSize, EstimateVramGb, VramBand): the size the aspect makes at mp (each side to 64),
// the peak VRAM from the PC's constants (GET /api/videos' vram) and its band against the card's total (green, amber, red; '' unknown).
const ASPECT = { '9:16': [1080, 1920], '1:1': [1080, 1080] };
export function qualityLine(mp, seconds, fps, aspect, vram) {
  const [w, h] = ASPECT[aspect] || [1920, 1080], m = mpOf(mp), k = Math.sqrt(m * 1024 * 1024 / (w * h));
  const size = `${m.toFixed(2)} MP · about ${Math.max(1, Math.round(w * k / 64)) * 64}×${Math.max(1, Math.round(h * k / 64)) * 64}`;
  const est = (vram?.fixedGb ?? 0) + (vram?.perMpFrameGb ?? 0) * m * (clamp(seconds, 1, 20, 10) * clamp(fps, 1, 60, 24) + 1), total = vram?.totalGb || 0;
  const band = total <= 0 ? '' : est > total ? 'red' : est > total * 0.85 ? 'amber' : 'green';
  const text = total > 0 ? `≈ ${est.toFixed(1)} GB of ${total.toFixed(0)} GB VRAM` + (band === 'red' ? ' · likely to run out of GPU memory: lower Quality or Duration' : '') : `≈ ${est.toFixed(1)} GB VRAM`;
  return { size, text, band };
}

const gb = bytes => (bytes / 2 ** 30).toFixed(1) + ' GB';
// Which setup step the card shows: install (no engine), models (files missing), token (a download was refused), or ready.
export function setupView({ engine, missing = [], tokenNeeded = false }) {
  if (!engine) return { show: 'install', text: 'Video generation needs its own ComfyUI on this PC. Install it first.' };
  if (!missing.length) return { show: 'ready', text: '' };
  const size = gb(missing.reduce((n, m) => n + (m.size || 0), 0));
  return tokenNeeded ? { show: 'token', text: `Hugging Face refused the download (${size}). Paste a token to try again.` }
    : { show: 'models', text: `${missing.length} model files to download (${size}).` };
}

// The stage card from /api/videos/status: 'busy' (the status text and percentage), 'setup' (a step's own words), 'done' (a job seen
// running here has ended) or 'none'.
export function stageView(st, sawBusy) {
  const pct = p => typeof p === 'number' ? Math.round(Math.min(100, Math.max(0, p))) + '%' : '';
  if (st?.busy) return { mode: 'busy', text: st.status || '', pct: pct(st.percent) };
  if (st?.setup?.running) return { mode: 'setup', text: st.setup.text || '', pct: pct(st.setup.percent) };
  return { mode: sawBusy ? 'done' : 'none' };
}
// The video a finished job saved: the newest in the gallery after that was not in it before; null when none is new.
export const newVideo = (before, after) => (after || []).find(v => !(before || []).some(b => b.path === v.path)) || null;
// Which video the stage shows after a refresh: a just-finished job's new one, else the selected path if it is still there, else the newest.
export const pickVideo = (gallery, selPath, made) => made?.path || ((gallery || []).some(v => v.path === selPath) ? selPath : gallery?.[0]?.path || '');
// The line under the setup when videos render on the primary PC (a connected PC); '' otherwise.
export const renderNote = r => r?.onPrimary ? 'Renders on the primary PC' : '';
// The next status poll: every second while something runs, every 5 s while idle.
export const pollDelay = busy => busy ? 1000 : 5000;

/* ---------- the screen ---------- */
if (typeof document !== 'undefined') {
  const { registerScreen, fail, toast, confirmSheet } = await import('./main.js');
  const $ = s => document.querySelector(s);
  const view = $('#view-videos'), form = $('#vidform'), card = $('#vidstage'), field = name => form.elements[name];
  let gen = 0, timer = 0, sawBusy = false, pollSeq = 0, frame = null, wasRunning = false, gallery = [], vram = null, selPath = '', watcher = null;

  function drawQuality() {
    const q = qualityLine(field('megapixels').value, field('seconds').value, field('fps').value, field('aspect').value, vram);
    $('#vidqsize').textContent = q.size;
    $('#vidqvram').textContent = q.text;
    $('#vidqdot').className = 'vramdot ' + q.band;
    $('#vidqdot').hidden = !q.band;
  }

  function drawSetup(r) {
    const v = setupView(r);
    $('#vidsetup').hidden = v.show === 'ready';
    $('#vidsetuptext').textContent = v.text;
    $('#vidinstall').hidden = v.show !== 'install';
    $('#vidmodels').hidden = v.show !== 'models';
    $('#vidtoken').hidden = v.show !== 'token';
    $('#vidsage').hidden = !(v.show === 'ready' || v.show === 'models' || v.show === 'token') || !r.engine || !r.sage?.canAdd;
    $('#vidgo').disabled = !r.ready;
    $('#vidreason').hidden = r.ready || !r.reason;
    $('#vidreason').textContent = r.reason || '';
    $('#vidonprimary').textContent = renderNote(r);
    $('#vidonprimary').hidden = !renderNote(r);
  }

  // Thumbnails load their first frame only when near the screen (a plain src where there is no IntersectionObserver).
  const lazySrc = v => {
    if (typeof IntersectionObserver === 'undefined') { v.src = v.dataset.src; return; }
    watcher ||= new IntersectionObserver(es => es.forEach(e => {
      if (!e.isIntersecting) return;
      watcher.unobserve(e.target);
      e.target.src = e.target.dataset.src;
    }), { rootMargin: '200px' });
    watcher.observe(v);
  };

  // The stage's selected video; its element is kept while the path is unchanged, so a poll never restarts playback.
  function drawMain() {
    const p = gallery.find(v => v.path === selPath), box = $('#vidmain');
    box.hidden = !p;
    if (!p) { box.replaceChildren(); delete box.dataset.path; return; }
    if (box.dataset.path === p.path) return;
    box.dataset.path = p.path;
    const prompt = h('p', { class: 'vidprompt', onclick: e => e.currentTarget.classList.toggle('open') }, p.prompt || 'Video');
    box.replaceChildren(
      h('video', { controls: true, playsinline: true, preload: 'metadata', src: apiUrl(p.url),
        onerror: e => e.currentTarget.replaceWith(h('span', { class: 'pic-missing' }, 'video missing')) }),
      prompt,
      h('div', { class: 'rowline' },
        h('small', {}, [p.seconds ? `${p.seconds} s` : '', p.fps ? `${p.fps} fps` : '', p.seed != null ? `seed ${p.seed}` : ''].filter(Boolean).join(' · ')),
        h('a', { class: 'iconbtn sm', href: apiUrl(p.url + '&download=1'), download: '', 'aria-label': 'Download video', title: 'Download' }, icon('download', 'ic sm')),
        h('button', { class: 'iconbtn sm', 'aria-label': 'Delete video', onclick: () => askDelete(p.path) }, '✕')));
  }

  function pickPath(path) { selPath = path; drawGallery(); }

  function drawGallery() {
    selPath = pickVideo(gallery, selPath);
    $('#vidempty').hidden = gallery.length > 0;
    $('#vidcount').textContent = gallery.length || '';
    watcher?.disconnect();
    $('#vidgallery').replaceChildren(...gallery.map(p => {
      const clip = h('video', { muted: true, playsinline: true, preload: 'metadata', 'data-src': apiUrl(p.url) + '#t=0.1' });
      clip.muted = true;
      lazySrc(clip);
      return h('div', { class: 'vidthumb' + (p.path === selPath ? ' on' : ''), role: 'button', tabindex: '0',
        'aria-label': 'Select video: ' + (p.prompt || 'Video').slice(0, 60), onclick: () => pickPath(p.path),
        onkeydown: e => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); pickPath(p.path); } } },
        clip, h('span', { class: 'vidplay' }, '▶'));
    }));
    drawMain();
  }

  function askDelete(path) {
    confirmSheet('Delete video', `Delete this video from ${$('[data-pc-name]').textContent} for good? It can't be brought back.`, async () => {
      try { await api.post('/api/videos/delete', { path }); } catch (err) { fail(err); return; }
      gallery = gallery.filter(p => p.path !== path);
      drawGallery();
      toast('Video deleted');
    });
  }

  async function load(mine, all = true) {
    let r;
    try { r = await api.get('/api/videos'); } catch (err) { if (mine === gen) fail(err); return; }
    if (mine !== gen) return;
    const made = all ? null : newVideo(gallery, r.gallery);
    gallery = r.gallery || [];
    selPath = pickVideo(gallery, selPath, made); // a job just ended: its video on the stage
    drawSetup(r);
    drawGallery();
    if (!all) return;
    const s = r.settings || {};
    field('aspect').replaceChildren(...(r.aspects || ['16:9', '9:16', '1:1']).map(a => h('option', { value: a }, a)));
    field('prompt').value = s.prompt || ''; field('negative').value = s.negative || '';
    field('seconds').value = s.seconds ?? 10; field('fps').value = s.fps ?? 24;
    field('aspect').value = s.aspect || '16:9'; field('seed').value = s.seed >= 0 ? s.seed : '';
    field('seconds').min = r.minSeconds || 1; field('seconds').max = r.maxSeconds || 20;
    field('megapixels').value = s.megapixels ?? 1;
    vram = r.vram || null;
    drawQuality();
  }

  function drawStage(st) {
    const v = stageView(st, sawBusy);
    card.hidden = v.mode === 'none';
    if (v.mode === 'none') return;
    $('#vidstatus').textContent = v.mode === 'done' ? 'Done' : v.text;
    $('#vidpct').textContent = v.pct || '';
    $('#vidpct').hidden = !v.pct;
  }

  function drawQueue(queue) {
    const n = queue.length;
    $('#vidqueued').hidden = !n;
    $('#vidqueued').textContent = `${n} queued`;
    if (!n) $('#vidqueue').hidden = true;
    $('#vidqueue').replaceChildren(...queue.map(q => h('div', { class: 'rowline' },
      h('div', {}, h('b', {}, q.prompt || 'Video'), h('small', {}, q.seed >= 0 ? `Seed ${q.seed}` : 'Random seed')),
      q.index > 0 ? h('button', { class: 'iconbtn sm', 'aria-label': 'Remove from the queue', onclick: () =>
        api.post('/api/videos/unqueue', { index: q.index }).then(() => poll(gen), fail) }, '✕') : null)));
  }

  async function poll(mine) {
    const me = ++pollSeq;
    clearTimeout(timer);
    if (mine !== gen || !view.classList.contains('on')) return;
    let st;
    try { st = await api.get('/api/videos/status'); } catch (err) { if (mine === gen) fail(err); return; }
    if (mine !== gen || me !== pollSeq) return;
    if (st.busy) sawBusy = true;
    const running = st.busy || !!st.setup?.running;
    $('#vidcancel').hidden = !st.busy;
    drawStage(st);
    drawQueue(st.queue || []);
    if (wasRunning && !running) load(mine, false); // a job or setup step ended: the gallery and setup card afresh
    wasRunning = running;
    timer = setTimeout(() => poll(mine), pollDelay(running));
  }

  const step = (action, body = {}) => api.post('/api/videos/setup', { action, ...body }).then(() => poll(gen), fail);

  function show() {
    const mine = ++gen;
    sawBusy = wasRunning = false;
    card.hidden = true;
    load(mine).then(() => poll(mine));
  }

  document.addEventListener('ao:pc', () => { gen++; clearTimeout(timer); });

  registerScreen('videos', {
    mount() {
      form.addEventListener('submit', async e => {
        e.preventDefault();
        const job = formToJob(Object.fromEntries(new FormData(form)));
        let r;
        try { r = await api.post('/api/videos/generate', { settings: job, ...(frame ? { firstFrame: frame } : {}) }); } catch (err) { fail(err); return; }
        toast('Video queued');
        poll(gen);
      });
      form.addEventListener('input', drawQuality); // Quality, seconds, fps
      form.addEventListener('change', drawQuality); // the aspect
      field('frame').addEventListener('change', e => {
        const f = e.target.files[0];
        if (!f) { frame = null; return; }
        const rd = new FileReader();
        rd.onload = () => { frame = rd.result; };
        rd.readAsDataURL(f);
      });
      $('#vidinstall').addEventListener('click', () => step('install'));
      $('#vidmodels').addEventListener('click', () => step('models'));
      $('#vidsage').addEventListener('click', () => step('sage'));
      $('#vidtokensave').addEventListener('click', () => {
        const box = $('#vidtokenbox'), token = box.value;
        box.value = ''; // never kept here
        step('token', { token });
      });
      $('#vidqueued').addEventListener('click', () => { $('#vidqueue').hidden = !$('#vidqueue').hidden; });
      $('#vidcancel').addEventListener('click', () => api.post('/api/videos/cancel').then(() => poll(gen), fail));
    },
    show,
  });
}
