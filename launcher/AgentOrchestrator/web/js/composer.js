// The Chat screen's composer: send (photos from the phone are uploaded as they are picked), the + sheet bound to
// GET/POST /api/composer, and / completion of the composer's skills. main.js keeps the pill's expand and fold.
// sizeBody, sizeBoxes, slashMatches and sendPayload are pure (Node tests them); the DOM part loads only in a page.
import { api, unsupported, isOff, UNAVAILABLE } from './api.js';
import { h, icon } from './h.js';
import { aspectOptions, flipRatio } from './util.js';

/* ---------- pure ---------- */
// The app's commands the / list offers besides the skills (the PC takes /compact from the phone).
export const COMMANDS = [{ name: 'compact', help: 'Summarise this conversation now', insert: '/compact ' }];

// The / pop-up's rows for the box's text: a "/" word alone at the start (a space closes it), prefix-matched; null = closed.
// As the PC's list: COMMANDS first, then SKILLS by name (kind says which); favoritesOnly (Show Favorites) keeps only starred skills.
// A skill is listed as /name but inserts $name (the desktop's other skill syntax): the PC refuses /name from the phone.
export function slashMatches(text, skills, favoritesOnly = false) {
  const m = /^\/([\w.-]*)$/.exec(text);
  if (!m) return null;
  const q = m[1].toLowerCase(), fits = r => r.name.toLowerCase().startsWith(q);
  const listed = skills.filter(s => !favoritesOnly || s.favorite).slice().sort((a, b) => a.name.localeCompare(b.name, undefined, { sensitivity: 'base' }));
  return [...COMMANDS.filter(fits).map(c => ({ ...c, kind: 'command' })),
    ...listed.map(s => ({ name: s.name, help: s.description || (s.on ? 'Skill, on for this turn' : 'Skill'), insert: '$' + s.name + ' ', kind: 'skill' })).filter(fits)];
}

// The ↑↓ swap: the ratio flipped (portrait ⇄ landscape) and the typed boxes swapped.
export const swapBody = g => ({ imageGen: { aspect: flipRatio(g.aspect), width: g.height > 0 ? g.height : 0, height: g.width > 0 ? g.width : 0 } });

// An edited size box posts that field alone (empty = 0): the server keeps the other box, so a height edit is never lost
// to an echoed effective width.
export function sizeBody(field, value) {
  const n = parseInt(value, 10);
  return { imageGen: { [field]: n > 0 ? n : 0 } };
}

// The boxes show the stored box values (0 = empty); the effective size ("1280×720") is only their placeholder.
export function sizeBoxes(g) {
  const [hintWidth = '', hintHeight = ''] = g.size ? g.size.split('×') : [];
  return { width: g.width > 0 ? String(g.width) : '', height: g.height > 0 ? String(g.height) : '', hintWidth, hintHeight };
}

// POST /api/send's body: a new chat (id null) sends id ""; null when there is nothing to send.
export function sendPayload(id, text, attachments) {
  const t = text.trim();
  return t || attachments.length ? { id: id || '', text: t, attachments } : null;
}

// What a tap on a composer chip does: 'set' with the options loaded, 'unavailable' (say so) once the PC answered 501,
// else 'load' (the options are not here yet: ask the PC).
export const chipTap = (opts, off) => opts ? 'set' : off ? 'unavailable' : 'load';

const EFFORT = { off: 'Off', minimal: 'Minimal', low: 'Low', medium: 'Medium', high: 'High', xhigh: 'Extra high', max: 'Max' };

/* ---------- the composer ---------- */
if (typeof document !== 'undefined') {
  const { fail, toast, closeOverlays } = await import('./main.js');
  const chat = await import('./chat.js');
  const $ = s => document.querySelector(s);
  const box = $('#chatbox'), pop = $('#skillpop'), picker = $('#photoinput'), strip = $('#attachrow'), sendBtn = $('#sendbtn');
  let opts = null, offBase = null, photos = [], sending = false; // photos: {name, path} (path null while uploading)

  // quiet: the screens show the PC's own errors; a 501 is remembered (no asking again) until the PC changes
  const off = () => isOff(offBase, api.base);
  const refresh = () => {
    if (off()) return Promise.resolve();
    const base = api.base; // a 501 counts for the PC that sent it, even if it lands after a switch
    return api.get('/api/composer').then(draw, err => { if (unsupported(err)) offBase = base; });
  };
  // A chip tap: set with the options in hand, say "not available" on a PC without them, else load them.
  const tap = fn => { const a = chipTap(opts, off()); if (a === 'set') fn(); else if (a === 'unavailable') toast(UNAVAILABLE); else refresh().then(() => off() && toast(UNAVAILABLE)); };
  const set = body => {
    if (off()) { toast(UNAVAILABLE); return Promise.resolve(); }
    const base = api.base; // as refresh: a 501 from this PC is remembered, so the next tap asks no more
    return api.post('/api/composer', body).then(draw, err => {
      if (unsupported(err)) { offBase = base; toast(UNAVAILABLE); return; }
      fail(err); if (opts) draw(opts);
    });
  };

  function options(sel, list, value, empty) {
    if (!list.some(([v]) => v === value)) list = [[value, value || empty], ...list];
    sel.replaceChildren(...list.map(([v, label]) => h('option', { value: v }, label)));
    sel.value = value;
  }

  function draw(o) {
    opts = o;
    document.querySelectorAll('[data-opt]').forEach(sw => sw.classList.toggle('on', !!o[sw.dataset.opt]));
    $('#visionchip').classList.toggle('on', o.vision);
    $('#researchchip').classList.toggle('on', !!o.research);
    $('#workerchip span').textContent = o.workers.find(w => w.role === o.worker)?.name || o.worker || 'Lead';
    if (!workerPop.classList.contains('hidden')) drawWorkers();
    $('#effortchip span').textContent = 'Effort: ' + (EFFORT[o.effort] || 'Default');
    $('#effortseg').replaceChildren(...['', ...o.efforts].map(v =>
      h('button', { class: v === o.effort ? 'on' : null, dataset: { segOn: v } }, EFFORT[v] || 'Default')));
    $('#workerchips').replaceChildren(...o.workers.map(w =>
      h('button', { class: w.role === o.worker ? 'chip on' : 'chip', onclick: () => set({ worker: w.role }) }, ...(w.role === o.worker ? [icon('orb', 'ic sm'), ' '] : []), w.name)));
    $('#skillchips').replaceChildren(...o.skills.map(s =>
      h('button', { class: s.on ? 'chip on' : 'chip', onclick: () => set({ skills: [{ name: s.name, on: !s.on }] }) }, icon('layers', 'ic sm'), ' ' + s.name)));
    const g = o.imageGen, b = sizeBoxes(g);
    options($('#imgmodel'), g.models.map(m => [m.id, m.note ? `${m.name} · ${m.note}` : m.name]), g.model, 'Pick a model');
    options($('#imgaspect'), aspectOptions(g.aspects, g.aspect), g.aspect, 'Square 1:1');
    for (const k of ['width', 'height']) {
      const el = $('#img' + k);
      el.placeholder = k === 'width' ? b.hintWidth : b.hintHeight;
      if (document.activeElement !== el) el.value = b[k];
    }
    if (document.activeElement !== $('#imgsteps')) $('#imgsteps').value = g.steps > 0 ? g.steps : '';
    $('#cimglock').classList.toggle('on', !g.unlocked);
    // Auto Aspect: the aspect and size controls give way to the Resolution menu (the chat model picks the shape)
    $('#cimgauto').classList.toggle('on', !!g.autoAspect);
    $('#imgresrow').hidden = !g.autoAspect;
    document.querySelectorAll('#sheet-tools [data-manual]').forEach(el => { el.hidden = !!g.autoAspect; });
    options($('#imgres'), (g.resolutions || []).map(r => [String(r.shortSide), r.label]), String(g.autoShortSide ?? ''), '1080p');
    $('#imgsize').textContent = g.size ? 'Makes ' + g.size : 'No image model ready';
  }

  // The agent chip's menu: the composer's workers, the current one ticked; a pick sets it for the next send.
  const workerPop = $('#workerpop');
  function drawWorkers() {
    workerPop.replaceChildren(h('p', { class: 'skillpop-head' }, 'Send to'), ...opts.workers.map(w =>
      h('button', { class: w.role === opts.worker ? 'on' : null, role: 'menuitem', onclick: () => { workerPop.classList.add('hidden'); if (w.role !== opts.worker) set({ worker: w.role }); } },
        h('b', null, w.name), ...(w.role === opts.worker ? [icon('check', 'ic sm')] : []))));
  }
  $('#workerchip').addEventListener('click', async e => {
    e.stopPropagation();
    $('#effortpop').classList.add('hidden');
    if (!workerPop.classList.contains('hidden')) { workerPop.classList.add('hidden'); return; }
    await refresh(); // the desktop may have changed the target meanwhile
    if (!opts) { if (off()) toast(UNAVAILABLE); return; }
    drawWorkers();
    workerPop.classList.remove('hidden');
  });
  // The effort chip's menu, as the agent chip's: Default and the levels the target takes, the current one ticked.
  const effortPop = $('#effortpop');
  $('#effortchip').addEventListener('click', async e => {
    e.stopPropagation();
    workerPop.classList.add('hidden');
    if (!effortPop.classList.contains('hidden')) { effortPop.classList.add('hidden'); return; }
    await refresh();
    if (!opts) { if (off()) toast(UNAVAILABLE); return; }
    effortPop.replaceChildren(h('p', { class: 'skillpop-head' }, 'Effort'), ...['', ...opts.efforts].map(v =>
      h('button', { class: v === opts.effort ? 'on' : null, role: 'menuitem', onclick: () => { effortPop.classList.add('hidden'); if (v !== opts.effort) set({ effort: v }); } },
        h('b', null, EFFORT[v] || 'Default'), ...(v === opts.effort ? [icon('check', 'ic sm')] : []))));
    effortPop.classList.remove('hidden');
  });
  document.addEventListener('click', e => {
    if (!workerPop.contains(e.target)) workerPop.classList.add('hidden');
    if (!effortPop.contains(e.target)) effortPop.classList.add('hidden');
  });

  function drawStrip() {
    strip.classList.toggle('hidden', !photos.length);
    strip.replaceChildren(...photos.map(p => h('span', { class: 'chip' }, icon('image', 'ic sm'), p.path ? ' ' + p.name : ` Uploading ${p.name}…`,
      h('button', { class: 'x', 'aria-label': 'Remove ' + p.name, onclick: () => { photos = photos.filter(x => x !== p); drawStrip(); } }, '×'))));
  }

  function upload(files) {
    for (const f of files) {
      if (f.size > 25 * 1024 * 1024) { toast('That file is over 25 MB'); continue; }
      const p = { name: f.name || 'photo', path: null };
      photos.push(p);
      api.upload(f).then(path => { p.path = path; }, err => { photos = photos.filter(x => x !== p); fail(err); }).finally(drawStrip);
    }
    drawStrip();
  }

  // The / list: COMMANDS, then SKILLS (FAVORITE SKILLS with Show Favorites on), and the Show Favorites chip at the bottom left.
  function drawPop() {
    const rows = opts && slashMatches(box.value, opts.skills, opts.favoritesOnly);
    const on = !!opts?.favoritesOnly;
    pop.classList.toggle('hidden', !rows || !rows.length && !on);
    if (!rows) return;
    const pick = r => h('button', { onclick: () => { box.value = r.insert; box.focus(); box.dispatchEvent(new Event('input')); } }, h('b', null, '/' + r.name), h('small', null, r.help));
    const commands = rows.filter(r => r.kind === 'command'), skills = rows.filter(r => r.kind === 'skill');
    const hidden = on ? slashMatches(box.value, opts.skills).filter(r => r.kind === 'skill').length - skills.length : 0;
    const favs = h('button', { class: 'chip skillfav' + (on ? ' on' : ''), 'aria-pressed': String(on),
      onpointerdown: e => e.preventDefault(), // the box keeps its focus (and the list stays)
      onclick: () => set({ favoritesOnly: !on }).then(drawPop) }, icon('star', 'ic sm'), ' Show Favorites');
    pop.replaceChildren(
      ...(commands.length ? [h('p', { class: 'skillpop-head' }, 'Commands'), ...commands.map(pick)] : []),
      ...(skills.length ? [h('p', { class: 'skillpop-head' }, on ? 'Favorite skills' : 'Skills'), ...skills.map(pick)]
        : on ? [h('p', { class: 'skillpop-none' }, opts.skills.some(s => s.favorite) ? `No favourite matches (${hidden} other skill${hidden === 1 ? '' : 's'})` : 'No favourites yet: star skills on the Skills page')] : []),
      h('div', { class: 'skillpop-foot' }, favs));
  }

  // The Chat screen's box (with its photos), or the Code screen's (code.js: chat.chatId is its conversation then).
  async function send(box = $('#chatbox'), sendBtn = $('#sendbtn')) {
    if (sending) return;
    const own = box.id === 'chatbox';
    if (own && photos.some(p => !p.path)) { toast('The photos are still uploading'); return; }
    const body = sendPayload(chat.chatId, box.value, own ? photos.map(p => p.path) : []);
    if (!body) return;
    sending = sendBtn.disabled = true;
    chat.outgoing(body.id, body.text, body.attachments);
    let ok = false, r = null;
    try {
      r = await api.post('/api/send', body);
      ok = true;
      box.value = '';
      box.dispatchEvent(new Event('input'));
      if (own) { photos = []; drawStrip(); }
      if (!body.id && r?.id) chat.follow(r.id);
    } catch (err) { fail(err); } finally { sending = sendBtn.disabled = false; chat.sent(ok, !!r?.queued); }
  }

  box.addEventListener('input', drawPop);
  box.addEventListener('focus', () => { if (!opts && !off()) refresh(); });
  box.addEventListener('keydown', e => {
    if (e.key !== 'Enter' || e.shiftKey || e.isComposing) return;
    e.preventDefault();
    const first = pop.classList.contains('hidden') ? null : pop.querySelector('button');
    if (first) first.click(); else send();
  });
  sendBtn.addEventListener('click', () => send());
  const codeBox = $('#codebox'), codeSend = $('#codesend');
  codeSend.addEventListener('click', () => send(codeBox, codeSend));
  codeBox.addEventListener('keydown', e => { if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) { e.preventDefault(); send(codeBox, codeSend); } });
  document.addEventListener('click', e => { if (!off() && e.target.closest('[data-sheet="sheet-tools"]')) refresh(); });
  document.querySelectorAll('[data-opt]').forEach(sw => sw.addEventListener('click', () => tap(() => set({ [sw.dataset.opt]: !opts[sw.dataset.opt] }))));
  $('#visionchip').addEventListener('click', () => tap(() => set({ vision: !opts.vision })));
  $('#researchchip').addEventListener('click', () => tap(() => set({ research: !opts.research }))); // on turns Search on too (the PC)
  $('#effortseg').addEventListener('change', e => set({ effort: e.currentTarget.dataset.value }));
  $('#imgmodel').addEventListener('change', e => set({ imageGen: { model: e.target.value } }));
  $('#imgaspect').addEventListener('change', e => set({ imageGen: { aspect: e.target.value } }));
  $('#imgwidth').addEventListener('change', e => set(sizeBody('width', e.target.value)));
  $('#imgheight').addEventListener('change', e => set(sizeBody('height', e.target.value)));
  $('#imgsteps').addEventListener('change', e => set({ imageGen: { steps: parseInt(e.target.value, 10) || 0 } }));
  $('#cimglock').addEventListener('click', () => tap(() => set({ imageGen: { unlocked: !opts.imageGen.unlocked } })));
  $('#cimgauto').addEventListener('click', () => tap(() => set({ imageGen: { autoAspect: !opts.imageGen.autoAspect } })));
  $('#imgres').addEventListener('change', e => set({ imageGen: { autoShortSide: parseInt(e.target.value, 10) } }));
  $('#cimgswap').addEventListener('click', () => tap(() => set(swapBody(opts.imageGen))));
  $('#photobtn').addEventListener('click', () => { closeOverlays(); picker.click(); });
  picker.addEventListener('change', () => { upload([...picker.files]); picker.value = ''; });
  // A PC switch (main.js usePc): the options and the uploaded photos belong to the old PC.
  document.addEventListener('ao:pc', () => { opts = null; photos = []; drawStrip(); });
  refresh();
}
