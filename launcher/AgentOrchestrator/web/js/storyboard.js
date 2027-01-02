// The Storyboard screen: the desktop's tab on the phone (GET /api/storyboard and its actions). One board on the PC, shared with the
// desktop: 1 the idea, 2 the look the writer wrote, 3 Send to Video Generation; the shot cards four a page on a large screen. One queue
// on the PC runs repaints, camera changes and rewrites in order. The pure parts are tested in Node; the DOM part loads only in a page.
import { api, apiUrl } from './api.js';
import { h } from './h.js';

/* ---------- pure ---------- */
export const ASPECTS = ['16:9', '4:3', '3:2', '21:9', '1:1', '3:4', '2:3', '9:16'];
export const RESOLUTIONS = ['480p', '720p', '1080p', '1440p', '4K'];
export const LENGTHS = [30, 25, 20, 15, 10];

export const ratio = aspect => { const [w, h] = String(aspect || '16:9').split(':').map(Number); return w > 0 && h > 0 ? w / h : 16 / 9; };

// The page of cards: four a page (per: Infinity shows them all); at kept inside the pages. ending: the last card is the ending, not a shot.
export function pageOf(count, at, per = 4, ending = false) {
  if (!Number.isFinite(per) || count <= per) return { at: 0, pages: count ? 1 : 0, from: 0, to: count, label: '' };
  const pages = Math.ceil(count / per), page = Math.max(0, Math.min(at, pages - 1)), from = page * per, to = Math.min(count, from + per);
  const shots = ending ? count - 1 : count, last = Math.min(shots, to);
  const label = from >= shots ? 'Ending' : `${from + 1 === last ? `Shot ${last}` : `Shots ${from + 1}-${last}`} of ${shots}${to > shots ? ' and the ending' : ''}`;
  return { at: page, pages, from, to, label };
}

// When a shot's still happens, as the PC's "Picture at" list: its start, then every half second to a second before its end.
export const stillTimes = seconds => Array.from({ length: Math.max(0, seconds - 1) * 2 + 1 }, (_, i) => [i / 2, i ? `${i / 2} s` : 'Start']);

// A card's heading: a shot with its length, or the picture the video ends on.
export const cardName = s => s.end ? 'Ending' : `Shot ${s.index + 1} · ${s.seconds} s`;

// The status line while the queue runs; '' leaves the PC's own status.
export function queueLine(queue, shots = []) {
  const run = queue?.running, n = queue?.waiting?.length || 0;
  if (!run) return '';
  return `${run.kind === 'paint' ? 'Painting' : 'Rewriting'} ${shots[run.shot]?.end ? 'the ending' : `shot ${run.shot + 1}`}${n ? ` · ${n} waiting` : ''}`;
}

// The buttons as the PC's page has them (Write is the one locked while jobs run: it replaces the cards), Write also only with an idea
// typed here (its save may still be on the way).
export const buttons = (b, idea = b?.idea) => ({
  write: !!b?.canWrite && !!String(idea || '').trim(), paint: !!b?.canPaint, send: !!b?.canSend, cancel: !!b?.cancel,
});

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
    setText($('#sbidea'), b.idea, 'inputs');
    setText($('#sborig'), b.original, 'inputs');
    setText($('#sblook'), b.look, 'look');
    if (!sends.has('inputs')) {
      options($('#sbwriter'), (b.writers || []).map(w => [w.id, w.name]), b.writer);
      options($('#sblen'), (b.lengths || LENGTHS).map(s => [s, `${s} s`]), b.seconds);
      options($('#sbaspect'), (b.aspects || ASPECTS).map(a => [a, a]), b.aspect);
      options($('#sbres'), (b.resolutions || RESOLUTIONS).map(r => [r, r]), b.resolution);
    }
    $('#sbwho').textContent = (b.writers || []).find(w => w.id === b.writer)?.name || 'the writer';
    $('#sbshape').textContent = b.note || ''; // the video takes your picture's shape (the PC's note)
    $('#sbshape').hidden = !b.note;
    $('#sbpic').hidden = !b.picture;
    if (b.picture && $('#sbpic').dataset.url !== b.picture.url) { $('#sbpic').src = apiUrl(b.picture.url); $('#sbpic').dataset.url = b.picture.url; }
    if (!b.picture) delete $('#sbpic').dataset.url;
    $('#sbpicclear').hidden = !b.picture;
    $('#sbpicbtn').textContent = b.picture ? 'Another picture' : 'Start from my picture';
    $('#sbstatus').textContent = queueLine(b.queue, b.shots) || b.status || (b.shots?.length ? '' : 'Paint the stills unlocks once the shots are written.');
    const on = buttons(b, $('#sbidea').value);
    $('#sbwrite').disabled = !on.write;
    $('#sbpaint').disabled = !on.paint;
    $('#sbsend').disabled = !on.send;
    $('#sbcancel').hidden = !on.cancel;
    drawFaces(b.faces || []);
    drawShots(b);
  }

  // Everybody's own picture, painted first and used for every shot they are in (tap: full screen); Use mine puts the user's in its place.
  function drawFaces(faces) {
    const row = $('#sbfaces'), key = JSON.stringify(faces);
    row.hidden = !faces.length;
    if (row.dataset.key === key) return;
    row.dataset.key = key;
    row.replaceChildren(...faces.map((f, index) => {
      const file = h('input', { type: 'file', accept: 'image/png,image/jpeg,image/webp', hidden: true,
        onchange: e => { const picked = e.target.files[0]; e.target.value = ''; sendPicture('face', picked, { index }); } });
      return h('figure', {},
        f.still ? h('img', { src: apiUrl(f.still), alt: f.name, onclick: () => openViewer([{ src: apiUrl(f.still) }], 0) }) : h('div', { class: 'sbnoface' }, 'Not painted yet'),
        h('figcaption', {}, f.name), file, h('button', { type: 'button', class: 'chip', onclick: () => file.click() }, 'Use mine'),
        f.again ? h('button', { type: 'button', class: 'chip', onclick: () => post('face', { index, again: true }).catch(report) }, 'Paint again') : '');
    }));
  }

  function drawShots(b) {
    const shots = b.shots || [], wide = pinned.matches;
    $('#sbnoshots').hidden = shots.length > 0;
    view.style.setProperty('--sbar', ratio(b.aspect));
    if (cards.length !== shots.length || cards.some((c, i) => c.index !== shots[i].index)) // a new board: new cards
      cards = shots.map(card);
    const p = pageOf(shots.length, pageAt, wide ? 4 : Infinity, !!shots.at(-1)?.end);
    pageAt = p.at;
    $('#sbpager').hidden = p.pages < 2;
    $('#sbrange').textContent = p.label;
    $('#sbprev').disabled = p.at === 0;
    $('#sbnext').disabled = p.at >= p.pages - 1;
    cards.forEach((c, i) => fill(c, shots[i]));
    $('#sbshots').replaceChildren(...cards.slice(p.from, p.to).map(c => c.el));
  }

  // A shot's card: its still (tap: full screen), Picture at, state and action; Shot n, Camera, its picture prompt, Ask for a change, Rewrite, Repaint.
  // A picture file sent as a data: URL to a route (picture: the one the video starts on; still: a shot's own).
  const sendPicture = (action, file, extra = {}) => {
    if (!file || !/^image\//.test(file.type)) { if (file) toast('That isn\'t a picture'); return; }
    const rd = new FileReader();
    rd.onload = () => post(action, { ...extra, name: file.name, data: rd.result }).then(r => r?.note && toast(r.note), report);
    rd.readAsDataURL(file);
  };

  function card(s) {
    const c = { index: s.index };
    c.frame = h('div', { class: 'sbframe', title: 'Drop your own picture here to use it for this shot',
      ondragover: e => { e.preventDefault(); c.frame.classList.add('drop'); }, ondragleave: () => c.frame.classList.remove('drop'),
      ondrop: e => { e.preventDefault(); c.frame.classList.remove('drop'); sendPicture('still', e.dataTransfer.files[0], { index: c.index }); } });
    c.file = h('input', { type: 'file', accept: 'image/png,image/jpeg,image/webp', hidden: true,
      onchange: e => { const f = e.target.files[0]; e.target.value = ''; sendPicture('still', f, { index: c.index }); } });
    c.mine = h('button', { type: 'button', class: 'chip sbmine', onclick: () => c.file.click() }, 'Use my picture');
    c.at = h('select', { 'aria-label': `Shot ${s.index + 1}: when its picture happens`,
      onchange: () => post('at', { index: c.index, at: Number(c.at.value) }).catch(report) });
    c.when = h('label', { class: 'sbwhen', title: 'When this picture happens in the shot. Start: the shot opens on it. Later: the video moves into it, and waits for it if the action gets there first.' },
      h('span', { class: 'muted' }, 'Picture at'), c.at);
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
      h('div', { class: 'sbleft' }, c.frame, c.state, c.act, h('div', { class: 'sbminerow' }, c.mine, c.file, c.when)),
      h('div', { class: 'sbright' }, h('div', { class: 'sbhead' }, c.head, h('span', { class: 'muted' }, 'Camera'), c.cam), c.own, c.edit));
    return c;
  }

  function fill(c, s) {
    c.head.textContent = cardName(s);
    c.act.textContent = s.end ? 'The video ends on this picture.' : s.summary || s.action || '';
    c.act.title = s.action || '';
    c.state.textContent = s.state || ''; // the PC card's: Painting…, Queued: paint #1, a failure
    const cams = s.cameras?.length ? s.cameras : [s.camera].filter(Boolean);
    if (c.cam.dataset.list !== cams.join('|')) { options(c.cam, cams.map(x => [x, x]), s.camera); c.cam.dataset.list = cams.join('|'); }
    if (document.activeElement !== c.cam) c.cam.value = s.camera || '';
    setText(c.text, s.picture, 'shot' + c.index);
    c.when.hidden = s.index === 0 || !!s.end; // shot 1's picture is the video's start, the ending its last frame
    if (c.at.dataset.seconds !== String(s.seconds)) { options(c.at, stillTimes(s.seconds), s.at || 0); c.at.dataset.seconds = s.seconds; }
    if (document.activeElement !== c.at) c.at.value = String(s.at || 0);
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
  pinned.addEventListener('change', () => { if (board) drawShots(board); });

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
      $('#sbprev').addEventListener('click', () => { pageAt--; drawShots(board); });
      $('#sbnext').addEventListener('click', () => { pageAt++; drawShots(board); });
      $('#sbpicbtn').addEventListener('click', () => $('#sbpicfile').click());
      $('#sbpicfile').addEventListener('change', e => {
        const file = e.target.files[0];
        e.target.value = '';
        sendPicture('picture', file); // the PC picks its Aspect
      });
      $('#sbpicclear').addEventListener('click', () => post('picture', { data: '' }).catch(report));
      $('#sbpic').addEventListener('click', () => board?.picture && openViewer([{ src: apiUrl(board.picture.url) }], 0));
    },
    show,
  });
}
