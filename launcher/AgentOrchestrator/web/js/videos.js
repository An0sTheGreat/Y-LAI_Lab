// The Video Generation screen: the desktop's tab on the phone (GET /api/videos and its status, generate, the queue, the setup steps,
// the gallery, delete). The form -> job mapping, the setup card's state and the stage's state are pure (Node tests them); the DOM
// part loads only in a page.
import { api, apiUrl } from './api.js';
import { h, icon } from './h.js';
import { openViewer } from './viewer.js';
import { videoSrc, tookText, deleteText } from './util.js';

export { videoSrc };

/* ---------- pure ---------- */
const clamp = (v, lo, hi, fallback) => { const n = parseInt(v, 10); return Number.isFinite(n) ? Math.min(hi, Math.max(lo, n)) : fallback; };
const mpOf = v => { const n = parseFloat(v); return Number.isFinite(n) ? Math.round(Math.min(2, Math.max(0.25, n)) * 100) / 100 : 1; };
const strengthOf = v => { const n = parseFloat(v); return Number.isFinite(n) ? Math.round(Math.min(1, Math.max(0.5, n)) * 100) / 100 : 0.7; }; // VideoGen.ClampStrength
// As VideoGen.MaxSecondsFor: one shot is at most 20 s; split into shots, a video runs to 30 s.
export const maxSecondsFor = split => split ? 30 : 20;
// The job to send from the form's strings: seconds kept to 1..maxSecondsFor(split), Quality to 0.25..2 MP, a blank or bad seed is
// random (-1); the model, encoder, split, on twos, mode, strength (0.5..1) and compression (0..100 %) as the desktop keeps them.
export const formToJob = f => {
  const plan = f.plan !== false, split = !!f.split && plan; // no planner, no shots
  return {
    prompt: (f.prompt || '').trim(), negative: (f.negative || '').trim(), seconds: clamp(f.seconds, 1, maxSecondsFor(split), 10), fps: clamp(f.fps, 1, 60, 24),
    aspect: f.aspect || '16:9', seed: /^\s*\d+\s*$/.test(f.seed || '') ? parseInt(f.seed, 10) : -1, megapixels: mpOf(f.megapixels),
    model: ['uncensored', 'minimax-h3'].includes(f.model) ? f.model : '', encoder: f.encoder || '', split, onTwos: !!f.onTwos, replan: !!f.replan, plan, planner: f.planner || '',
    upscale: !!f.upscale, upscaleTo: [1080, 1440, 2160].includes(Number(f.upscaleTo)) ? Number(f.upscaleTo) : 1080,
    mode: modeOf(f.mode), strength: strengthOf(f.strength), compression: clamp(f.compression, 0, 100, 18) };
};

// The Quality line, as the desktop's (VideoGen.ScaledSize, EstimateVramGb, VramBand): the size the aspect makes at mp (each side to 64),
// the peak VRAM from the PC's constants (GET /api/videos' vram) and its band against the card's total (green, amber, red; '' unknown).
// As VideoGen.VramPlan: a film (vram.film: MiniMax H3 with the planner on, split on, 6 s or more) is rendered whole or in even parts, at the
// most the card holds; any other split video of 10 s or more one 6 s shot (VideoGen.ShotMax) at a time. fill: the meter's share of the card.
const ASPECT = { '9:16': [1080, 1920], '1:1': [1080, 1080] };
export function qualityLine(mp, seconds, fps, aspect, vram, split = false) {
  const [w, h] = ASPECT[aspect] || [1920, 1080], picked = mpOf(mp), total = vram?.totalGb || 0, rate = clamp(fps, 1, 60, 24);
  const secs = clamp(seconds, 1, maxSecondsFor(split), 10), film = !!vram?.film && split && secs >= 6, perShot = !film && split && secs >= 10;
  const fit = s => total > 0 ? mpOf(Math.min(picked, Math.floor((total * 0.92 - vram.fixedGb) / (vram.perMpFrameGb * (s * rate + 1)) * 100) / 100)) : picked; // VideoGen.FitMegapixels
  let parts = 1;
  if (film) { // VideoGen.ScenePartSeconds
    let most = 20;
    while (most > 0 && fit(most) < picked - 0.011) most--;
    parts = Math.ceil(secs / Math.min(20, Math.max(8, Math.ceil(most * 1.2))));
  }
  const one = film ? Math.ceil(secs / parts) : perShot ? 6 : Math.min(secs, 20), m = film ? fit(one) : picked, k = Math.sqrt(m * 1024 * 1024 / (w * h));
  const size = `${m.toFixed(2)} MP · about ${Math.max(1, Math.round(w * k / 64)) * 64}×${Math.max(1, Math.round(h * k / 64)) * 64}` + (m < picked ? ' (the most your card holds)' : '');
  const est = (vram?.fixedGb ?? 0) + (vram?.perMpFrameGb ?? 0) * m * (one * rate + 1);
  const band = total <= 0 ? '' : est > total ? 'red' : est > total * 0.85 ? 'amber' : 'green';
  const text = (total > 0 ? `≈ ${est.toFixed(1)} GB of ${total.toFixed(0)} GB VRAM` : `≈ ${est.toFixed(1)} GB VRAM`) + (perShot ? ' · per shot' : parts > 1 ? ` · in ${parts} parts` : '')
    + (band === 'red' ? ' · likely to run out of GPU memory: lower Quality or Duration' : '');
  return { size, text, band, fill: total > 0 ? Math.min(1, est / total) : 0 };
}

// The Text encoder picker for a model (GET /api/videos' encoders and recommended): its recommended one marked, as VideoGen.EncoderLabels.
// Only the encoders the model can use (an encoder lists its models; one without a list fits any).
export const encoderChoices = (r, model) => (r?.encoders || []).filter(e => !e.models || e.models.includes(model))
  .map(e => ({ value: e.id, label: e.name + (e.id === r.recommended?.[model] ? ' (recommended)' : '') }));
// The negative prompt's fold: how many comma-separated terms it holds.
// The Look summary, as the desktop's: MiniMax H3's steps (its first frame has no strength or compression), else the two knobs.
// A mode the server knows, else Fast (VideoGen.ModeOf).
export const modeOf = m => ['fast', 'balanced', 'quality', 'ultra'].includes(m) ? m : 'fast';
// H3's steps per mode (VideoGen.H3StepsText): turbo LoRAs at 4, 8 and 12 steps, Ultra 20 steps without one.
export const lookLine = (model, mode, strength, compression) => model === 'minimax-h3'
  ? ({ ultra: '20 steps', quality: 'Turbo LoRA · 12 steps', balanced: 'Turbo LoRA · 8 steps' }[mode] || 'Turbo LoRA · 4 steps') : `Strength ${(+strength).toFixed(2)} · Compression ${compression} %`;
// The note under the model picker (H3: its licence's territories, and what it ignores); '' none.
export const modelNote = (r, model) => {
  const note = r?.models?.find(x => x.id === model)?.note || '';
  return model === 'minimax-h3' ? `${note} H3 renders at 24 fps with no negative prompt; Fast, Balanced and Quality run turbo LoRAs at 4, 8 and 12 steps, Ultra 20 steps without one.`.trim() : note;
};
export const negLabel = s => { const n = (s || '').split(',').filter(t => t.trim()).length; return 'Negative prompt · ' + (n ? `${n} term${n > 1 ? 's' : ''}` : 'empty'); };

const gb = bytes => (bytes / 2 ** 30).toFixed(1) + ' GB';
// Which setup step the card shows: install (no engine), models (files missing), token (a download was refused), or ready.
export function setupView({ engine, missing = [], tokenNeeded = false }) {
  if (!engine) return { show: 'install', text: 'Video generation needs its own ComfyUI on this PC. Install it first.' };
  if (!missing.length) return { show: 'ready', text: '' };
  const size = gb(missing.reduce((n, m) => n + (m.size || 0), 0));
  return tokenNeeded ? { show: 'token', text: `Hugging Face refused the download (${size}). Paste a token to try again.` }
    : { show: 'models', text: `${missing.length} model files to download (${size}).` };
}

// The setup sheet from the page's setupItems (only what this PC still needs) and the Sage tick: each row's button ('Install' for ComfyUI
// and Sage, else 'Download'; a model file waits while ComfyUI is listed), the total of what Download all fetches, and whether it can.
export function setupSheetView(items = [], sage = false) {
  const engine = items.some(i => i.kind === 'engine'), needed = items.filter(i => !i.optional || sage);
  return {
    rows: items.map(i => ({ ...i, label: i.kind === 'file' ? 'Download' : 'Install', waits: i.kind !== 'engine' && engine, size: gb(i.size || 0) })),
    total: needed.length ? `${needed.length} to download · ${gb(needed.reduce((n, i) => n + (i.size || 0), 0))}` : 'Everything this model needs is installed.',
    canAll: needed.length > 0,
  };
}

// The stage card from /api/videos/status: 'busy' (the status text and percentage), 'setup' (a step's own words), 'error' (the last
// video's failure, a red card until its ✕ or the next video), 'done' (a job seen running here has ended) or 'none'. bar: the whole
// render's 0..100 (every shot), for the line along the card's foot.
export function stageView(st, sawBusy) {
  const bar = p => typeof p === 'number' ? Math.min(100, Math.max(0, p)) : 0, pct = p => typeof p === 'number' ? Math.round(bar(p)) + '%' : '';
  if (st?.busy) return { mode: 'busy', text: st.status || '', pct: pct(st.percent), bar: bar(st.percent) };
  if (st?.setup?.running) return { mode: 'setup', text: st.setup.text || '', pct: pct(st.setup.percent), bar: bar(st.setup.percent) };
  if (st?.error) return { mode: 'error', text: st.error };
  return { mode: sawBusy ? 'done' : 'none' };
}
// The video a finished job saved: the newest in the gallery after that was not in it before; null when none is new.
export const newVideo = (before, after) => (after || []).find(v => !(before || []).some(b => b.path === v.path)) || null;
// Which video the stage shows after a refresh: a just-finished job's new one, else the selected path if it is still there, else the newest.
export const pickVideo = (gallery, selPath, made) => made?.path || ((gallery || []).some(v => v.path === selPath) ? selPath : gallery?.[0]?.path || '');
// The line under the setup when videos render on the primary PC (a connected PC); '' otherwise.
export const renderNote = r => r?.onPrimary ? 'Renders on the primary PC' : '';
// Source's one line: the primary PC's note, "Setup needed", or the model and encoder (their names without the brackets) and whether ready.
const short = n => (n || '').replace(/\s*\(.*\)\s*$/, '');
export function sourceLine(r, model, encoder) {
  if (r?.onPrimary) return { text: renderNote(r), band: r.ready ? 'green' : 'amber' };
  if (setupView(r || {}).show !== 'ready') return { text: 'Setup needed', band: 'amber' };
  const m = r.models?.find(x => x.id === model)?.name || 'LTX 2.5', e = r.encoders?.find(x => x.id === encoder)?.name;
  return { text: [short(m), short(e)].filter(Boolean).join(' · ') + (r.ready ? ' — ready' : ''), band: r.ready ? 'green' : 'amber' };
}
// The next status poll: every second while something runs, every 5 s while idle.
export const pollDelay = busy => busy ? 1000 : 5000;

/* ---------- the screen ---------- */
if (typeof document !== 'undefined') {
  const { registerScreen, fail, toast, confirmSheet, deletesForGood, pinned, openSheet, closeOverlays } = await import('./main.js');
  const $ = s => document.querySelector(s);
  const view = $('#view-videos'), form = $('#vidform'), card = $('#vidstage'), field = name => form.elements[name];
  let board = null; // a sent storyboard (GET /api/videos' settings.storyboard): its stills, and the settings it locks
  let gen = 0, timer = 0, sawBusy = false, pollSeq = 0, frame = null, kept = false, thumb = '', wasRunning = false, gallery = [], vram = null, selPath = '', watcher = null, page = {};
  const isOn = sel => $(sel).classList.contains('on');
  // body.vbig: a large screen with a mouse (Remote mode on a PC, a desktop browser) shows the desktop's two columns; phones and iPads,
  // in either orientation, the header's Generation / Gallery switch (styles.css).
  const fine = matchMedia('(hover: hover) and (pointer: fine)');
  const big = () => document.body.classList.toggle('vbig', pinned.matches && fine.matches);
  pinned.addEventListener('change', big);
  fine.addEventListener('change', big);
  big();
  view.dataset.vview = 'gen';

  // The Quality line and its meter, the Look summary and the negative prompt's fold, from the form as it stands.
  function drawForm() {
    const v = { ...vram, ...(vram?.byModel?.[field('model').value] || {}) }; // a model's own constants (H3: always 24 fps)
    v.film = !!v.film && isOn('#vidplan');
    const q = qualityLine(field('megapixels').value, field('seconds').value, v.fps ?? field('fps').value, field('aspect').value, v, isOn('#vidsplit'));
    $('#vidqsize').textContent = q.size;
    $('#vidqvram').textContent = q.text;
    $('#vidqdot').className = 'vramdot ' + q.band;
    $('#vidqdot').hidden = !q.band;
    $('#vidqbar').className = q.band;
    $('#vidqbar').style.width = (q.fill * 100).toFixed(1) + '%';
    const model = field('model').value, h3 = model === 'minimax-h3'; // H3 ignores the negative prompt and the first frame's knobs
    $('#vidlooksum').textContent = lookLine(model, $('#vidmode').dataset.value, field('strength').value, field('compression').value);
    $('.vidneg').hidden = h3;
    $('.vidfold').hidden = h3;
    const note = modelNote(page, model);
    $('#vidmodelnote').textContent = note;
    $('#vidmodelnote').hidden = !note;
    $('#vidnegsum').textContent = negLabel(field('negative').value);
    $('#vidsplitrow').hidden = !isOn('#vidplan'); // Split only with the planner on
    $('#vidplannerrow').hidden = !isOn('#vidsplit') || !isOn('#vidplan'); // the Shot planner only while Split is on
    $('#vidreplanrow').hidden = !isOn('#vidsplit') || !isOn('#vidplan'); // Plan the shots again too
  }

  function drawSource() {
    const l = sourceLine(page, field('model').value, field('encoder').value);
    $('#vidsrcline').textContent = l.text;
    $('#vidsrcdot').className = 'vramdot ' + l.band;
  }

  function drawEncoders(model, value) {
    const choices = encoderChoices(page, model);
    field('encoder').replaceChildren(...choices.map(c => h('option', { value: c.value }, c.label)));
    field('encoder').value = value || page.recommended?.[model] || choices[0]?.value || '';
  }

  // The first frame: its thumbnail, name, Replace and ✕; Aspect is off while one is set (the picture keeps its own shape).
  function setFrame(file) {
    if (!file || !/^image\//.test(file.type)) return;
    const rd = new FileReader();
    rd.onload = () => {
      kept = false;
      frame = rd.result; // the data: URL is what is sent; the thumbnail shows a blob: URL, as the page's CSP allows (img-src blob:, not data:)
      if (thumb) URL.revokeObjectURL(thumb);
      $('#viddropthumb').src = thumb = URL.createObjectURL(file);
      $('#viddropthumb').hidden = false;
      shownFrame(file.name);
    };
    rd.readAsDataURL(file);
  }
  function shownFrame(name) {
    $('#viddropthumb').hidden = false;
    $('#viddropname').textContent = name;
    $('#viddrophint').textContent = 'Its own shape is kept';
    $('#viddropacts').hidden = false;
    $('#viddrop').classList.add('has');
    field('aspect').disabled = true;
  }
  // The PC's saved first frame (the last one used): shown and sent as keepFrame until replaced or cleared, so a reload keeps it.
  function keepSavedFrame(saved) {
    if (frame || !saved) return;
    kept = true;
    if (thumb) URL.revokeObjectURL(thumb);
    thumb = '';
    $('#viddropthumb').src = saved.url;
    shownFrame(saved.name);
  }
  function clearFrame() {
    frame = null;
    kept = false;
    if (thumb) URL.revokeObjectURL(thumb);
    thumb = '';
    field('frame').value = '';
    $('#viddropthumb').hidden = true;
    $('#viddropthumb').removeAttribute('src');
    $('#viddropname').textContent = 'Drop a picture, or click to browse';
    $('#viddrophint').textContent = 'PNG, JPG or WebP';
    $('#viddropacts').hidden = true;
    $('#viddrop').classList.remove('has');
    field('aspect').disabled = false;
  }

  function drawSetup(r) {
    const v = setupView(r);
    $('#vidsetup').hidden = v.show === 'ready';
    $('#vidsetupcard').hidden = v.show === 'ready' || !!r.onPrimary || !(r.setupItems || []).some(i => !i.optional);
    $('#vidsetupmodel').replaceChildren(...(r.models || []).map(m => h('option', { value: m.id }, m.name)));
    $('#vidsetupmodel').value = r.settings?.model || '';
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
    drawSource();
    if (v.show !== 'ready' && !r.onPrimary) $('#vidsource').open = true; // setup needed: its steps in view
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
        ...(/-(1080p|2k|4k)\.mp4$/i.test(p.path) ? [] : [h('button', { class: 'iconbtn sm', 'aria-label': 'Upscale (the size set under Options)', title: 'Upscale', onclick: () => upscale(p.path) }, '⤢')]),
        h('button', { class: 'iconbtn sm', 'aria-label': 'Delete video', onclick: () => askDelete(p.path) }, '✕')));
  }

  // A thumbnail opens its video (above the gallery on a phone); the open one tapped again closes it.
  function pickPath(path) {
    const again = path === selPath && view.classList.contains('vopen');
    selPath = path;
    view.classList.toggle('vopen', !again);
    drawGallery();
    if (!again && view.dataset.vview === 'gallery') view.querySelector('.vbody').scrollTo({ top: 0, behavior: 'smooth' });
  }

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
        clip, h('span', { class: 'vidplay' }, '▶'), ...(tookText(p.took) ? [h('span', { class: 'gentime' }, tookText(p.took))] : []));
    }));
    drawMain();
  }

  async function upscale(path) { // a "-1080p" copy beside it; the gallery shows it when the PC is done
    const height = Number($('#vidupscaleto').value);
    try { await api.post('/api/videos/upscale', { path, height }); } catch (err) { fail(err); return; }
    toast(`Upscaling to ${$('#vidupscaleto').selectedOptions[0].textContent} on the PC…`);
  }

  async function askDelete(path) {
    confirmSheet('Delete video', deleteText('video', $('[data-pc-name]').textContent, await deletesForGood()), async () => {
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
    page = r;
    if (all) {
      const s = r.settings || {};
      field('aspect').replaceChildren(...(r.aspects || ['16:9', '9:16', '1:1']).map(a => h('option', { value: a }, a)));
      field('model').replaceChildren(...(r.models || [{ id: '', name: 'LTX 2.5' }]).map(m => h('option', { value: m.id }, m.name)));
      field('model').value = s.model || '';
      drawEncoders(field('model').value, s.encoder);
      field('prompt').value = s.prompt || ''; field('negative').value = s.negative || '';
      keepSavedFrame(s.firstFrame); // the last first frame, so an app update's reload doesn't drop it
      $('#vidsplit').classList.toggle('on', !!s.split);
      $('#vidtwos').classList.toggle('on', !!s.onTwos);
      $('#vidupscale').classList.toggle('on', !!s.upscale);
      $('#vidupscaleto').value = String(s.upscaleTo || 1080);
      $('#vidreplan').classList.toggle('on', !!s.replan);
      $('#vidplan').classList.toggle('on', s.plan !== false);
      field('planner').replaceChildren(...(r.planners || []).map(p => h('option', { value: p.id }, p.name))); // the Shot planner: the Lead unless picked
      field('planner').value = s.planner || 'planner';
      field('seconds').value = s.seconds ?? 10; field('fps').value = s.fps ?? 24;
      field('aspect').value = s.aspect || '16:9'; field('seed').value = s.seed >= 0 ? s.seed : '';
      field('seconds').min = r.minSeconds || 1; field('seconds').max = r.maxSeconds || maxSecondsFor(!!s.split);
      field('megapixels').value = s.megapixels ?? 1;
      const mode = modeOf(s.mode);
      $('#vidmode').dataset.value = mode;
      $('#vidmode').querySelectorAll('button').forEach(b => b.classList.toggle('on', b.dataset.segOn === mode));
      field('strength').value = s.strength ?? 0.7; field('compression').value = s.compression ?? 18;
      vram = r.vram || null;
      drawForm();
    }
    drawBoard(r.settings?.storyboard || null);
    drawSetup(r);
    drawGallery();
  }

  // A storyboard sent from Storyboard: its stills by shot, and what would drop it locked until Reset (as the desktop's).
  function drawBoard(b) {
    board = b;
    $('#vidboard').hidden = !b;
    const lock = b?.locked || {};
    field('prompt').readOnly = 'prompt' in lock;
    field('seconds').readOnly = 'seconds' in lock;
    field('model').disabled = 'model' in lock;
    field('planner').disabled = 'planner' in lock;
    for (const [id, key] of [['#vidplan', 'plan'], ['#vidsplit', 'split'], ['#vidreplan', 'replan']]) $(id).disabled = key in lock;
    $('#viddrop').classList.toggle('locked', !!b);
    $('#viddropacts').hidden = !!b || !$('#viddrop').classList.contains('has');
    if (!b) return;
    const stills = b.shots.filter(s => s.still).map(s => ({ src: apiUrl(s.still) }));
    $('#vidboardstills').replaceChildren(...b.shots.map(s => h('figure', { class: 'vidboardshot' },
      s.still ? h('img', { src: apiUrl(s.still), alt: `Shot ${s.index + 1}`, loading: 'lazy',
        onclick: () => openViewer(stills, stills.findIndex(x => x.src === apiUrl(s.still))) }) : h('span', { class: 'pic-missing' }, 'picture missing'),
      h('figcaption', {}, `Shot ${s.index + 1} · ${s.seconds} s`))));
    $('#vidboardnote').textContent = b.note || '';
  }

  function drawStage(st) {
    const v = stageView(st, sawBusy);
    card.hidden = v.mode === 'none';
    if (v.mode === 'none') return;
    card.classList.toggle('err', v.mode === 'error');
    $('#vidstatus').textContent = v.mode === 'done' ? 'Done' : v.text;
    $('#vidpct').textContent = v.pct || '';
    $('#vidpct').hidden = !v.pct;
    $('#viddismiss').hidden = v.mode !== 'error';
    $('#vidbar').hidden = v.bar === undefined;
    $('#vidbar').style.width = (v.bar || 0) + '%';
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
        const job0 = formToJob({ ...Object.fromEntries(new FormData(form)), aspect: field('aspect').value, // the aspect even while a first frame greys it
          mode: $('#vidmode').dataset.value, split: isOn('#vidsplit'), onTwos: isOn('#vidtwos'), replan: isOn('#vidreplan'), plan: isOn('#vidplan'), upscale: isOn('#vidupscale'), upscaleTo: Number($('#vidupscaleto').value) });
        const job = { ...job0, ...(board?.locked || {}) }; // a storyboard's locked values, as the PC holds them
        let r;
        try { r = await api.post('/api/videos/generate', { settings: job, ...(frame ? { firstFrame: frame } : kept ? { keepFrame: true } : {}) }); } catch (err) { fail(err); return; }
        toast('Video queued');
        poll(gen);
      });
      form.addEventListener('input', drawForm); // Quality, seconds, fps, the sliders, the negative prompt
      form.addEventListener('change', drawForm); // the aspect, the mode
      field('model').addEventListener('change', () => { drawEncoders(field('model').value); drawSource(); drawForm(); }); // a model starts on its recommended encoder
      field('encoder').addEventListener('change', drawSource);
      $('#vidmode').addEventListener('change', () => { // Fast, Balanced or Quality sets both knobs to its defaults
        const m = page.modes?.[$('#vidmode').dataset.value];
        if (m) { field('strength').value = m.strength; field('compression').value = m.compression; }
        drawForm(); // H3's steps follow the mode
      });
      $('#vidplan').addEventListener('click', () => { // off: no shots, so Split off too
        if (!isOn('#vidplan') && isOn('#vidsplit')) $('#vidsplit').click();
        drawForm();
      });
      $('#vidsplit').addEventListener('click', () => { // off: Duration back to at most 20 s
        const max = maxSecondsFor(isOn('#vidsplit'));
        field('seconds').max = max;
        if (+field('seconds').value > max) field('seconds').value = max;
        drawForm();
      });
      // the first frame: a picture dropped on the box, or the box clicked (or Enter) for the file picker
      const drop = $('#viddrop');
      drop.addEventListener('click', e => { if (board) return; if (!drop.classList.contains('has') || e.target.closest('#viddropreplace')) field('frame').click(); });
      drop.addEventListener('keydown', e => { if (e.target === drop && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); field('frame').click(); } });
      $('#viddropclear').addEventListener('click', e => { e.stopPropagation(); clearFrame(); });
      drop.addEventListener('dragover', e => { e.preventDefault(); drop.classList.add('over'); });
      drop.addEventListener('dragleave', e => { if (!drop.contains(e.relatedTarget)) drop.classList.remove('over'); });
      drop.addEventListener('drop', e => { e.preventDefault(); drop.classList.remove('over'); if (board) return; setFrame(e.dataTransfer.files[0]); });
      field('frame').addEventListener('change', e => setFrame(e.target.files[0]));
      $('#vidtokenbox').addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); $('#vidtokensave').click(); } }); // not the form's Generate
      // the setup sheet: its rows' own steps, Download all (Sage when ticked) and Cancel; a step's progress is the stage card's
      let sageTick = false;
      const drawSheet = items => {
        const v = setupSheetView(items, sageTick);
        $('#vidsetupfor').textContent = (page.models?.find(m => m.id === (page.settings?.model || ''))?.name || 'LTX 2.5') + ": what this PC still needs. Anything installed isn't listed.";
        $('#vidsetuplist').replaceChildren(...v.rows.map(r => h('div', { class: 'rowline' },
          h('div', {}, h('b', {}, r.name), h('small', {}, r.size + (r.optional ? ' · optional' : '') + (r.waits ? ' · after ComfyUI' : ''))),
          r.optional ? h('button', { type: 'button', class: 'switch' + (sageTick ? ' on' : ''), 'aria-label': 'Add Sage Attention with Download all',
            onclick: () => { sageTick = !sageTick; drawSheet(items); } }) : null,
          h('button', { type: 'button', class: 'chip', disabled: r.waits, onclick: () => { closeOverlays(); step(r.kind === 'engine' ? 'install' : r.kind === 'sage' ? 'sage' : 'file', { name: r.id }); } }, r.label))));
        $('#vidsetuptotal').textContent = v.total;
        $('#vidsetupall').disabled = !v.canAll;
      };
      $('#vidsetupopen').addEventListener('click', () => { drawSheet(page.setupItems || []); openSheet('sheet-vidsetup'); });
      $('#vidsetupmodel').addEventListener('change', async () => {
        let r;
        try { r = await api.post('/api/videos/setup', { action: 'model', model: $('#vidsetupmodel').value }); } catch (err) { fail(err); return; }
        page.setupItems = r.items;
        load(gen); // the Source pickers follow
      });
      $('#vidsetupall').addEventListener('click', () => { closeOverlays(); step('all', { sage: sageTick }); });
      $('#vidsetupcancel').addEventListener('click', () => { closeOverlays(); step('cancel'); });
      $('#vidinstall').addEventListener('click', () => step('install'));
      $('#vidmodels').addEventListener('click', () => step('models'));
      $('#vidsage').addEventListener('click', () => step('sage'));
      $('#vidtokensave').addEventListener('click', () => {
        const box = $('#vidtokenbox'), token = box.value;
        box.value = ''; // never kept here
        step('token', { token });
      });
      $('#vidswitch').addEventListener('change', () => { view.dataset.vview = $('#vidswitch').dataset.value; view.classList.remove('vopen'); });
      $('#vidboardreset').addEventListener('click', () => api.post('/api/videos/boardreset').then(() => { clearFrame(); load(gen); toast('Storyboard cleared'); }, fail));
      $('#vidqueued').addEventListener('click', () => { $('#vidqueue').hidden = !$('#vidqueue').hidden; });
      $('#vidcancel').addEventListener('click', () => api.post('/api/videos/cancel').then(() => poll(gen), fail));
      $('#viddismiss').addEventListener('click', () => { sawBusy = false; card.hidden = true; api.post('/api/videos/dismiss').then(() => poll(gen), fail); });
    },
    show,
  });
}
