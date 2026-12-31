// The Storyboard screen: the desktop's tab on the phone (GET /api/storyboard and its actions). One board on the PC, shared with the
// desktop: 1 the idea, 2 the look the writer wrote, 3 Send to Video Generation; the shot cards four a page on a large screen. One queue
// on the PC runs repaints, camera changes and rewrites in order. The pure parts are tested in Node; the DOM part loads only in a page.
import { api, apiUrl } from './api.js';
import { h } from './h.js';

/* ---------- pure ---------- */
export const ASPECTS = ['16:9', '4:3', '3:2', '21:9', '1:1', '3:4', '2:3', '9:16'];
export const RESOLUTIONS = ['480p', '720p', '1080p', '1440p', '4K'];
export const LENGTHS = [30, 25, 20, 15, 10];

// The video starts on shot 1's still and takes its shape, so every Aspect works. A picture of the user's own is that still: the
// Aspect nearest its size is picked with it, and another Aspect gets a note (the later stills won't match the video).
export const nearestAspect = (w, h) => !(w > 0 && h > 0) ? '16:9'
  : ASPECTS.reduce((best, a) => Math.abs(Math.log(ratio(a) * h / w)) < Math.abs(Math.log(ratio(best) * h / w)) ? a : best);
export const pictureNote = (aspect, picture) => picture && picture !== aspect ? "The video takes your picture's shape: its other stills won't match it." : '';
export const ratio = aspect => { const [w, h] = String(aspect || '16:9').split(':').map(Number); return w > 0 && h > 0 ? w / h : 16 / 9; };

// The page of cards: four a page (per: Infinity shows them all); at kept inside the pages.
export function pageOf(count, at, per = 4) {
  if (!Number.isFinite(per) || count <= per) return { at: 0, pages: count ? 1 : 0, from: 0, to: count, label: '' };
  const pages = Math.ceil(count / per), page = Math.max(0, Math.min(at, pages - 1)), from = page * per, to = Math.min(count, from + per);
  return { at: page, pages, from, to, label: `Shots ${from + 1}-${to} of ${count}` };
}

const VERB = { paint: 'paint', rewrite: 'rewrite', camera: 'camera' };
// What each card says about the queue: "Painting…" / "Rewriting…" for the running job, then its waiting jobs by place in the queue.
export function shotStates(queue, count) {
  const run = queue?.running, waiting = queue?.waiting || [];
  return Array.from({ length: count }, (_, i) => {
    const now = run?.shot === i ? (run.kind === 'paint' ? 'Painting…' : 'Rewriting…') : '';
    const next = waiting.flatMap((j, n) => j.shot === i ? [`${VERB[j.kind] || j.kind} #${n + 1}`] : []);
    return [now, next.length ? 'Queued: ' + next.join(', ') : ''].filter(Boolean).join(' · ');
  });
}

// The status line while the queue runs; '' leaves the PC's own status.
export function queueLine(queue) {
  const run = queue?.running, n = queue?.waiting?.length || 0;
  if (!run) return '';
  return `${run.kind === 'paint' ? 'Painting' : 'Rewriting'} shot ${run.shot + 1}${n ? ` · ${n} waiting` : ''}`;
}

// The buttons: Write is the one locked while jobs run (it replaces the cards); Paint once written; Send once every still is painted.
export function buttons(b, idea = b?.idea) {
  const busy = !!b?.busy, written = !!b?.shots?.length;
  return {
    write: !busy && !!String(idea || '').trim(),
    paint: written,
    send: !busy && written && b.shots.every(s => s.still),
    cancel: busy,
  };
}

/* ---------- the screen ---------- */
if (typeof document !== 'undefined') {
  const { registerScreen, fail, toast, pinned, go } = await import('./main.js');
  const { openViewer } = await import('./viewer.js');
  const $ = s => document.querySelector(s);
  const view = $('#view-storyboard');
  let gen = 0, timer = 0, board = null, pageAt = 0, cards = [];
  const sends = new Map(); // a typed field's pending save: its key -> timeout

  const options = (sel, items, value) => {
    sel.replaceChildren(...items.map(([v, l]) => h('option', { value: String(v) }, l)));
    sel.value = String(value ?? '');
  };
  // A field the user is typing in, or whose save is still pending, keeps its text when a poll comes in.
  const setText = (el, text, key) => { if (document.activeElement !== el && !sends.has(key)) el.value = text || ''; };

  // The user's picture's nearest Aspect, from its thumbnail once loaded ('' none).
  const picAspect = () => board?.picture && $('#sbpic').naturalWidth ? nearestAspect($('#sbpic').naturalWidth, $('#sbpic').naturalHeight) : '';
  const post = (action, body = {}) => api.post('/api/storyboard/' + action, body).then(r => { if (r?.board) draw(r.board); return r; });
  const report = err => [400, 409].includes(err?.status) && err.message ? toast(err.message) : fail(err);

  // A typed field saved shortly after the typing stops (now: at once, e.g. before Write).
  function later(key, run, now = false) {
    clearTimeout(sends.get(key));
    if (now) { sends.delete(key); return run(); }
    sends.set(key, setTimeout(() => { sends.delete(key); run().catch(report); }, 700));
  }
  const inputs = () => post('inputs', {
    idea: $('#sbidea').value, original: $('#sborig').value, writer: $('#sbwriter').value, seconds: Number($('#sblen').value),
    aspect: $('#sbaspect').value, resolution: $('#sbres').value });
  async function flush() { // every pending typed save, before a step that reads them on the PC
    const keys = [...sends.keys()];
    for (const k of keys) clearTimeout(sends.get(k));
    sends.clear();
    if (keys.includes('inputs')) await inputs();
    if (keys.includes('look')) await post('look', { text: $('#sblook').value });
    for (const k of keys.filter(k => k.startsWith('shot'))) await post('edit', { index: Number(k.slice(4)), prompt: cards[Number(k.slice(4))]?.text.value || '' });
  }

  function draw(b) {
    board = b;
    const st = shotStates(b.queue, b.shots?.length || 0);
    setText($('#sbidea'), b.idea, 'inputs');
    setText($('#sborig'), b.original, 'inputs');
    setText($('#sblook'), b.look, 'look');
    if (!sends.has('inputs')) {
      options($('#sbwriter'), (b.writers || []).map(w => [w.id, w.name]), b.writer);
      options($('#sblen'), (b.lengths || LENGTHS).map(s => [s, `${s} s`]), b.seconds);
      options($('#sbaspect'), (b.aspects || ASPECTS).map(a => [a, a]), b.aspect);
      options($('#sbres'), (b.resolutions || RESOLUTIONS).map(r => [r, r]), b.resolution);
    }
    $('#sbwho').textContent = b.writerName || 'the writer';
    const note = pictureNote($('#sbaspect').value, picAspect());
    $('#sbshape').textContent = note;
    $('#sbshape').hidden = !note;
    $('#sbpic').hidden = !b.picture;
    if (b.picture && $('#sbpic').dataset.url !== b.picture.url) { $('#sbpic').src = apiUrl(b.picture.url); $('#sbpic').dataset.url = b.picture.url; }
    if (!b.picture) delete $('#sbpic').dataset.url;
    $('#sbpicclear').hidden = !b.picture;
    $('#sbpicbtn').textContent = b.picture ? 'Another picture' : 'Start from my picture';
    $('#sbstatus').textContent = queueLine(b.queue) || b.status || (b.shots?.length ? '' : 'Paint the stills unlocks once the shots are written.');
    const on = buttons(b, $('#sbidea').value);
    $('#sbwrite').disabled = !on.write;
    $('#sbpaint').disabled = !on.paint;
    $('#sbsend').disabled = !on.send;
    $('#sbcancel').hidden = !on.cancel;
    drawShots(b, st);
  }

  function drawShots(b, st) {
    const shots = b.shots || [], wide = pinned.matches;
    $('#sbnoshots').hidden = shots.length > 0;
    view.style.setProperty('--sbar', ratio(b.aspect));
    if (cards.length !== shots.length || cards.some((c, i) => c.index !== shots[i].index)) // a new board: new cards
      cards = shots.map(card);
    const p = pageOf(shots.length, pageAt, wide ? 4 : Infinity);
    pageAt = p.at;
    $('#sbpager').hidden = p.pages < 2;
    $('#sbrange').textContent = p.label;
    $('#sbprev').disabled = p.at === 0;
    $('#sbnext').disabled = p.at >= p.pages - 1;
    cards.forEach((c, i) => fill(c, shots[i], st[i]));
    $('#sbshots').replaceChildren(...cards.slice(p.from, p.to).map(c => c.el));
  }

  // A shot's card: its still (tap: full screen), state and action; Shot n, Camera, its picture prompt, Ask for a change, Rewrite, Repaint.
  function card(s) {
    const c = { index: s.index };
    c.frame = h('div', { class: 'sbframe' });
    c.state = h('div', { class: 'sbstate' });
    c.act = h('div', { class: 'sbact' });
    c.head = h('b', {});
    c.cam = h('select', { 'aria-label': `Shot ${s.index + 1} camera`, onchange: () => post('enqueue', { index: c.index, kind: 'camera', text: c.cam.value }).catch(report) });
    c.text = h('textarea', { rows: 3, 'aria-label': `Shot ${s.index + 1} picture prompt`,
      oninput: () => { c.frame.classList.add('stale'); later('shot' + c.index, () => post('edit', { index: c.index, prompt: c.text.value })); } });
    const change = () => {
      const q = c.ask.value.trim();
      if (!q) return;
      c.ask.value = '';
      post('enqueue', { index: c.index, kind: 'rewrite', text: q }).catch(report);
    };
    c.ask = h('input', { type: 'text', placeholder: 'Ask for a change, e.g. show his face close up', 'aria-label': `Shot ${s.index + 1}: ask for a change`,
      onkeydown: e => { if (e.key === 'Enter') { e.preventDefault(); change(); } } });
    c.repaint = h('button', { type: 'button', class: 'chip', onclick: () => post('enqueue', { index: c.index, kind: 'paint' }).catch(report) }, 'Repaint');
    c.own = h('p', { class: 'muted', hidden: true }, 'Your picture: the video starts on it.');
    c.edit = h('div', { class: 'sbedit' }, c.text, h('div', { class: 'sbask' }, c.ask, h('button', { type: 'button', class: 'chip', onclick: change }, 'Rewrite'), c.repaint));
    c.el = h('div', { class: 'card sbshot' },
      h('div', { class: 'sbleft' }, c.frame, c.state, c.act),
      h('div', { class: 'sbright' }, h('div', { class: 'sbhead' }, c.head, h('span', { class: 'muted' }, 'Camera'), c.cam), c.own, c.edit));
    return c;
  }

  function fill(c, s, state) {
    c.head.textContent = `Shot ${s.index + 1} · ${s.seconds} s`;
    c.act.textContent = s.summary || s.action || '';
    c.act.title = s.action || '';
    c.state.textContent = state;
    const cams = [...new Set([s.camera, ...(board.cameras || [])].filter(Boolean))];
    if (c.cam.dataset.list !== cams.join('|')) { options(c.cam, cams.map(x => [x, x]), s.camera); c.cam.dataset.list = cams.join('|'); }
    if (document.activeElement !== c.cam) c.cam.value = s.camera || '';
    setText(c.text, s.picture, 'shot' + c.index);
    c.own.hidden = !s.own;
    c.cam.hidden = c.edit.hidden = !!s.own;
    c.cam.previousSibling.hidden = !!s.own;
    c.repaint.hidden = !s.still;
    const busy = board.queue?.running?.shot === c.index && board.queue.running.kind === 'paint';
    c.frame.classList.toggle('busy', busy);
    c.frame.classList.toggle('stale', !!s.stale || sends.has('shot' + c.index));
    if (!s.still) { if (c.frame.dataset.url !== '') { c.frame.replaceChildren(h('span', {}, 'Not painted yet')); c.frame.dataset.url = ''; } return; }
    if (c.frame.dataset.url === s.still) return;
    c.frame.dataset.url = s.still;
    c.frame.replaceChildren(h('img', { src: apiUrl(s.still), alt: `Shot ${s.index + 1} still`, onclick: () => view1(c.index) }));
  }

  // Full screen, also while others paint: every painted still, from this one.
  function view1(index) {
    const painted = (board.shots || []).filter(s => s.still);
    openViewer(painted.map(s => ({ src: apiUrl(s.still) })), Math.max(0, painted.findIndex(s => s.index === index)));
  }

  async function poll(mine) {
    clearTimeout(timer);
    let b;
    try { b = await api.get('/api/storyboard'); } catch (err) { if (mine === gen) fail(err); return; }
    if (mine !== gen) return;
    draw(b);
    timer = setTimeout(() => poll(mine), b.busy ? 1000 : 4000);
  }

  function show() { const mine = ++gen; poll(mine); }
  document.addEventListener('ao:pc', () => { gen++; clearTimeout(timer); board = null; cards = []; });
  pinned.addEventListener('change', () => { if (board) drawShots(board, shotStates(board.queue, board.shots?.length || 0)); });

  registerScreen('storyboard', {
    mount() {
      for (const id of ['#sbidea', '#sborig']) $(id).addEventListener('input', () => { later('inputs', inputs); $('#sbwrite').disabled = !buttons(board, $('#sbidea').value).write; });
      for (const id of ['#sbwriter', '#sblen', '#sbaspect', '#sbres']) $(id).addEventListener('change', () => later('inputs', inputs, true).catch(report));
      $('#sblook').addEventListener('input', () => later('look', () => post('look', { text: $('#sblook').value })));
      $('#sbwrite').addEventListener('click', async () => {
        try { await flush(); await post('write'); } catch (err) { report(err); return; }
        pageAt = 0;
        poll(gen);
      });
      $('#sbpaint').addEventListener('click', () => flush().then(() => post('paint')).then(() => poll(gen), report));
      $('#sbcancel').addEventListener('click', () => post('cancel').then(() => poll(gen), report));
      $('#sbsend').addEventListener('click', async () => {
        let r;
        try { await flush(); r = await post('send'); } catch (err) { report(err); return; }
        toast(r?.note || 'Sent to Video Generation');
        go('videos');
      });
      $('#sbprev').addEventListener('click', () => { pageAt--; drawShots(board, shotStates(board.queue, board.shots.length)); });
      $('#sbnext').addEventListener('click', () => { pageAt++; drawShots(board, shotStates(board.queue, board.shots.length)); });
      $('#sbpicbtn').addEventListener('click', () => $('#sbpicfile').click());
      $('#sbpicfile').addEventListener('change', e => {
        const file = e.target.files[0];
        e.target.value = '';
        if (!file) return;
        const rd = new FileReader();
        rd.onload = () => post('picture', { name: file.name, data: rd.result }).then(r => r?.note && toast(r.note), report);
        // picking a picture picks the Aspect nearest its size (the video takes its shape)
        const img = new Image();
        img.onload = () => { URL.revokeObjectURL(img.src); $('#sbaspect').value = nearestAspect(img.naturalWidth, img.naturalHeight); later('inputs', inputs, true).catch(report); };
        img.src = URL.createObjectURL(file);
        rd.readAsDataURL(file);
      });
      $('#sbpic').addEventListener('load', () => board && draw(board)); // the note needs its size
      $('#sbpicclear').addEventListener('click', () => post('picture', { data: '' }).catch(report));
      $('#sbpic').addEventListener('click', () => board?.picture && openViewer([{ src: apiUrl(board.picture.url) }], 0));
    },
    show,
  });
}
