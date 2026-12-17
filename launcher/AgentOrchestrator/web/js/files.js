// The explorer: the PC's files in Details, List and Thumbnails (the /api/files/* routes, behind Full access and the web app lock).
// The pure helpers below are Node-tested; the explorer's DOM part loads only in a page. Details view, navigation and the
// sidebar here, with List and Thumbnails, selection and keys (4b-2a), the menu and the actions (4b-2b), uploads, the editor and the
// preview (4b-2c).

/* ---------- pure ---------- */
// Folders first, then by `key` ('name', 'date', 'type' or 'size'), `dir` 1 up or -1 down; names compare numerically (file2 < file10).
export function sortItems(items, key = 'name', dir = 1) {
  const byName = (a, b) => a.name.localeCompare(b.name, undefined, { numeric: true, sensitivity: 'base' });
  const cmp = key === 'size' ? (a, b) => (a.size || 0) - (b.size || 0)
    : key === 'date' ? (a, b) => (a.mtime || 0) - (b.mtime || 0)
    : key === 'type' ? (a, b) => String(a.type || '').localeCompare(String(b.type || ''))
    : byName;
  return [...items].sort((a, b) => !!a.dir !== !!b.dir ? (a.dir ? -1 : 1) : cmp(a, b) * dir || byName(a, b));
}

// Keep both: "a.txt" -> the first free "a (n).txt" from n = 2 among `existingNames` (Windows names: case doesn't count).
export function keepBothName(existingNames, name) {
  const taken = new Set(existingNames.map(n => n.toLowerCase()));
  const dot = name.lastIndexOf('.'), base = dot > 0 ? name.slice(0, dot) : name, ext = dot > 0 ? name.slice(dot) : '';
  for (let i = 2; ; i++) { const n = `${base} (${i})${ext}`; if (!taken.has(n.toLowerCase())) return n; }
}

// An upload's chunks: [{offset, length}] of at most `size` bytes each (the PC takes 8 MB a request); an empty file is one empty chunk.
export function chunks(total, size = 8 << 20) {
  const out = [];
  for (let offset = 0; offset < total; offset += size) out.push({ offset, length: Math.min(size, total - offset) });
  return out.length ? out : [{ offset: 0, length: 0 }];
}

// A path's breadcrumbs: the drive, then each folder ("C:\Users\x" -> ["C:", "Users", "x"]).
export const crumbs = path => String(path || '').split(/[\\/]+/).filter(Boolean);

// Crumb i's path: the drive as its root ("C:\"), a folder below joined by "\"; before the drive (-1) This PC (''), the drives.
// ponytail: drive paths only; a UNC path (\\server\share) loses its leading \\, add a case when the PC lists network shares.
export const crumbPath = (parts, i) => i < 0 ? '' : i === 0 ? parts[0] + '\\' : parts.slice(0, i + 1).join('\\');
// `name` in the folder `dir`; at This PC ('') a drive's name ("C:\") is its path.
export const joinPath = (dir, name) => dir ? dir.replace(/[\\/]+$/, '') + '\\' + name : name;

// An item's icon and colour class, by its extension.
const KINDS = [['codefile', 'fi-code', 'js mjs cjs ts tsx jsx cs py json html css xml ps1 sh bat cmd c cpp h java go rs yml yaml toml ini cfg conf sql'],
  ['image', 'fi-img', 'png jpg jpeg gif webp bmp svg ico'], ['doc', 'fi-doc', 'txt md pdf doc docx rtf log csv xlsx'], ['zip', 'fi-zip', 'zip 7z rar tar gz']];
const extOf = name => /\.([^.]+)$/.exec(name)?.[1].toLowerCase();
export function fileKind(item) {
  if (item.dir) return ['folder', 'fi-dir'];
  const ext = extOf(item.name);
  const k = KINDS.find(([, , exts]) => exts.split(' ').includes(ext));
  return k ? [k[0], k[1]] : ['file', 'fi-other'];
}
// How an item opens: 'folder' in place, 'image' in the preview, 'text' in the editor (code, plain text, and no extension: the PC
// answers 415 NotText for a binary one, which then downloads), else 'download'.
const TEXT = ['txt', 'md', 'log', 'csv', 'tsv', 'gitignore', 'env', 'cfg', 'conf'];
export function opener(item) {
  if (item.dir) return 'folder';
  const kind = fileKind(item)[0], ext = extOf(item.name);
  return kind === 'image' ? 'image' : kind === 'codefile' || !ext || TEXT.includes(ext) ? 'text' : 'download';
}

// A touch tap on `name` at `now` (ms) after `prev` ({name, t} of the last tap, or null): open is true when it is the second tap on the
// same item within `gap` ms; next is the tap to remember (null once a pair is used up).
export const doubleTap = (prev, name, now, gap = 350) => prev && prev.name === name && now - prev.t <= gap ? { open: true, next: null } : { open: false, next: { name, t: now } };

// The Thumbnails tile width (px): 80 (small) to 260 (extra large), 132 by default, kept on this device with the view preferences.
export const THUMB = { min: 80, max: 260, def: 132 };
export const clampThumb = n => Number.isFinite(+n) && n !== null && n !== '' ? Math.max(THUMB.min, Math.min(THUMB.max, Math.round(+n))) : THUMB.def;
export const readThumb = st => clampThumb(st.getItem('filesThumb'));
export const saveThumb = (st, n) => st.setItem('filesThumb', clampThumb(n));

// Bytes as Explorer shows them: "0 B", "1.5 KB", "12 MB".
export function fmtSize(n) {
  if (n == null) return '';
  const u = ['B', 'KB', 'MB', 'GB', 'TB'];
  let i = 0;
  while (n >= 1024 && i < u.length - 1) { n /= 1024; i++; }
  return (i && n < 10 ? n.toFixed(1) : Math.round(n)) + ' ' + u[i];
}

// The selection after a click on `name` among `names` (the items in screen order): alone, Ctrl toggles it, Shift takes the run from
// the anchor (added to the selection with Ctrl too). s: {sel (a Set), anchor, focus}; returns a new one.
export function pick(names, s, name, { ctrl = false, shift = false } = {}) {
  if (shift && names.includes(s.anchor)) {
    const a = names.indexOf(s.anchor), b = names.indexOf(name);
    return { sel: new Set([...(ctrl ? s.sel : []), ...names.slice(Math.min(a, b), Math.max(a, b) + 1)]), anchor: s.anchor, focus: name };
  }
  if (!ctrl) return { sel: new Set([name]), anchor: name, focus: name };
  const sel = new Set(s.sel);
  if (!sel.delete(name)) sel.add(name);
  return { sel, anchor: name, focus: name };
}
// The arrow keys: the name `step` from the focus, held at the ends; the first with no focus.
export const stepTo = (names, focus, step) => { const i = names.indexOf(focus); return names[i < 0 ? 0 : Math.max(0, Math.min(names.length - 1, i + step))]; };
// An arrow key's step in `view`: Details runs down a line, List down its columns (n rows tall), Thumbnails across rows n wide;
// 0 when the key doesn't move in that view.
export function arrowStep(key, view, n = 1) {
  const steps = view === 'thumbs' ? { ArrowLeft: -1, ArrowRight: 1, ArrowUp: -n, ArrowDown: n }
    : view === 'list' ? { ArrowUp: -1, ArrowDown: 1, ArrowLeft: -n, ArrowRight: n } : { ArrowUp: -1, ArrowDown: 1 };
  return steps[key] || 0;
}
// A key on the items as an action's name: 'all', 'open', 'arrow', or an ACTS name ('up', 'back', 'fwd', 'refresh', 'delete', 'purge'
// (Shift+Del), 'rename', 'cut', 'copy', 'copypath' (Ctrl+Shift+C), 'paste', 'newfolder'); null for any other key.
export function keyAct({ key, ctrlKey, metaKey, altKey, shiftKey }) {
  if (altKey) return { ArrowUp: 'up', ArrowLeft: 'back', ArrowRight: 'fwd' }[key] || null;
  if (ctrlKey || metaKey) return shiftKey ? ({ n: 'newfolder', c: 'copypath' }[key.toLowerCase()] || null) : { a: 'all', x: 'cut', c: 'copy', v: 'paste' }[key.toLowerCase()] || null;
  if (key === 'Delete') return shiftKey ? 'purge' : 'delete';
  return { Enter: 'open', Backspace: 'up', F2: 'rename', F5: 'refresh' }[key] || (key.startsWith('Arrow') ? 'arrow' : null);
}
// The context menu for the chosen items (none: the empty space's): [act, label, icon, key, disabled], 0 a line. `clip`: something is
// cut or copied; `upload`: the upload action is there.
export function menuItems(chosen, { clip = false, upload = false } = {}) {
  const one = chosen.length === 1 ? chosen[0] : null;
  return chosen.length ? [
    ['open', 'Open', 'open', 'Enter', !one], ['download', 'Download', 'download', '', false], 0,
    ['cut', 'Cut', 'cut', 'Ctrl+X', false], ['copy', 'Copy', 'copy', 'Ctrl+C', false],
    ['copypath', 'Copy as path', 'file', 'Ctrl+Shift+C', false], ['pasteinto', 'Paste into folder', 'paste', '', !(clip && one?.dir)], 0,
    ['rename', 'Rename', 'pencil', 'F2', !one], ['delete', 'Delete', 'trash', 'Del', false],
  ] : [
    ['paste', 'Paste', 'paste', 'Ctrl+V', !clip], ['newfolder', 'New folder', 'folder-plus', 'Ctrl+Shift+N', false],
    ['upload', 'Upload files…', 'upload', '', !upload], 0, ['refresh', 'Refresh', 'refresh', 'F5', false],
  ];
}
// Copy as path's text, as Explorer's: each of `names` in `dir` as its full path in quotes, one a line.
export const pathsText = (dir, names) => names.map(n => `"${joinPath(dir, n)}"`).join('\n');
// Type-to-select, as Explorer: the name the letters `typed` so far go to from `focus`. One letter (or one letter again and again, when
// no name starts with the run) steps to the next name starting with it, round from the top; more letters stay on the focus while it
// still matches. Any case; null when no name matches.
export function typeTo(names, focus, typed) {
  const t = typed.toLowerCase(), i = names.indexOf(focus);
  const from = (s, start) => {
    for (let k = 0; k < names.length; k++) { const n = names[(start + k) % names.length]; if (n.toLowerCase().startsWith(s)) return n; }
    return null;
  };
  if (t.length > 1) { const hit = from(t, Math.max(i, 0)); if (hit || [...t].some(c => c !== t[0])) return hit; }
  return from(t[0], i + 1);
}
// Paths as the toasts name them: one by its name in quotes, more by their count.
export const itemsText = paths => paths.length === 1 ? `"${paths[0].split(/[\\/]/).pop()}"` : `${paths.length} items`;
// A refusal's words: the server's error code said plainly, else its text as it is (an IOException's message).
const SAYS = { Exists: 'There is already an item with that name', BadName: 'Windows doesn\'t allow that name', HiddenName: 'That name is kept hidden',
  BadPath: 'That is not a path on the PC', 'Not found': 'That is not there any more', IntoItself: 'A folder can\'t go into itself',
  Offset: 'The upload got out of step; try again', FullAccessOff: 'Full access is off on the PC (Settings > Security)', Stale: 'The file changed on the PC' };
export const errText = err => SAYS[err.message] || (err.status === 413 ? 'That piece was too big' : err.message);
// The names a clash meets, the first five and how many more.
export const nameList = names => names.slice(0, 5).join(', ') + (names.length > 5 ? ` and ${names.length - 5} more` : '');
// A new folder's first name: "New folder", or the next "New folder (n)" when that is taken.
export const newFolderName = names => names.some(n => n.toLowerCase() === 'new folder') ? keepBothName(names, 'New folder') : 'New folder';

// Deletes `paths` (post(body) sends /api/files/delete): to the Recycle Bin, or for good with `permanent`. When the Bin can't take
// them (500 RecycleFailed after `done` of them), confirm(the rest) asks; yes deletes the rest for good. Resolves to the toast's text,
// null when declined; any other error is thrown.
export async function deletePaths(paths, post, confirm, permanent = false) {
  if (!permanent) {
    try { await post({ paths, permanent: false }); return `Moved ${itemsText(paths)} to the PC's Recycle Bin`; } catch (err) {
      if (err.status !== 500 || err.message !== 'RecycleFailed') throw err;
      paths = paths.slice(err.body?.done || 0); // the first `done` are in the Bin already: sent again they'd 404 the lot
      if (!await confirm(paths)) return null;
    }
  }
  await post({ paths, permanent: true });
  return `Deleted ${itemsText(paths)} for good`;
}

// Moves (or copies) `paths` into `dest` (post(route, body) sends it), through the clash question ask(names). Resolves to the toast's
// text, null when the question was dismissed; a refusal part way ({error, done}) is told, any other error thrown.
export async function placePaths(move, paths, dest, post, ask) {
  const verb = move ? 'Moved' : 'Copied', told = done => done === paths.length ? `${verb} ${itemsText(paths)}` : `${verb} ${done} of ${paths.length} items`;
  try {
    const r = await retryClash(clash => post(`/api/files/${move ? 'move' : 'copy'}`, { paths, dest, clash }), ask);
    return r && told(r.done);
  } catch (err) {
    if (typeof err.body?.done !== 'number') throw err;
    return `${told(err.body.done)}: ${errText(err)}`;
  }
}
// The status bar's note on the chosen items: "2 selected · 1.5 KB" (the files' sizes; no size for folders alone); '' for none.
export function selNote(chosen) {
  const bytes = chosen.reduce((s, i) => s + (i.dir ? 0 : i.size || 0), 0);
  return chosen.length ? `${chosen.length} selected${bytes ? ' · ' + fmtSize(bytes) : ''}` : '';
}
// el's children, flattened as h() does (DOM replaceChildren would print an array as "[object HTMLButtonElement],..."); null and false skipped.
export const fill = (el, ...kids) => el.replaceChildren(...kids.flat(Infinity).filter(k => k != null && k !== false));

// A request that may meet names already there: run('ask') first; on a 409 Clash, ask(names) for 'replace', 'skip' or 'both' and run
// again with it. null when the question is dismissed (nothing sent again); any other error is thrown.
export async function retryClash(run, ask) {
  try { return await run('ask'); } catch (err) {
    if (err.status !== 409 || err.message !== 'Clash') throw err;
    const clash = await ask(err.body?.names || []);
    return clash ? run(clash) : null;
  }
}

// An upload's progress in whole percents; an empty file is done.
export const percent = (sent, total) => total ? Math.floor(sent / total * 100) : 100;
// The route for an upload's chunk at `offset` of `total` bytes, `clash` 'ask' (at offset 0), 'replace', 'skip' or 'both'.
export const uploadPath = (dir, name, offset, total, clash = 'ask') =>
  `/api/files/upload?dir=${encodeURIComponent(dir)}&name=${encodeURIComponent(name)}&offset=${offset}&total=${total}&clash=${clash}`;

// The editor's save (post(body) sends /api/files/save, which answers {mtime}). On 409 Stale (the file changed on the PC since
// `mtime`), ask() for 'overwrite' (sent again with the mtime on disk) or 'reload'. Resolves to the answer, 'reload', or null when
// the question was dismissed; any other error is thrown.
export async function saveText(path, text, mtime, post, ask) {
  try { return await post({ path, text, mtime }); } catch (err) {
    if (err.status !== 409 || err.message !== 'Stale') throw err;
    const pick = await ask();
    return pick === 'overwrite' ? post({ path, text, mtime: err.body?.mtime }) : pick || null;
  }
}

// The download of `items` in `dir`: one file as it is, a folder or several items one zip named for the folder (a root by its letter).
export function downloadPath(dir, items) {
  if (items.length === 1 && !items[0].dir) return '/api/files/download?path=' + encodeURIComponent(joinPath(dir, items[0].name));
  const name = items.length === 1 ? items[0].name : (crumbs(dir).pop() || 'files').replace(/:$/, '');
  return '/api/files/zip?paths=' + encodeURIComponent(items.map(i => joinPath(dir, i.name)).join('|')) + '&name=' + encodeURIComponent(name);
}

// The Sort menu (menuItems' rows): the keys, a line, the directions, the current ones ticked; acts 'sort:<key>', 'sort:1', 'sort:-1'.
export const sortRows = ({ key, dir }, showHidden) => [
  ...[['name', 'Name'], ['date', 'Date modified'], ['type', 'Type'], ['size', 'Size']].map(([k, label]) => ['sort:' + k, label, k === key ? 'check' : null, '', false]), 0,
  ...[[1, 'Ascending'], [-1, 'Descending']].map(([d, label]) => ['sort:' + d, label, d === dir ? 'check' : null, '', false]), 0,
  ['hidden', 'Hidden items', showHidden ? 'check' : null, '', false]];
// The folder list's URL; Hidden items on adds &hidden=1.
export const listUrl = (dir, showHidden) => '/api/files/list?dir=' + encodeURIComponent(dir) + (showHidden ? '&hidden=1' : '');
// Hidden items, kept on this device with the other view preferences (storage: localStorage).
export const readShowHidden = st => st.getItem('filesHidden') === '1';
export const saveShowHidden = (st, on) => st.setItem('filesHidden', on ? '1' : '0');
// The sort after a Sort menu pick: a key ('name', 'date', 'type', 'size') or a direction ('1', '-1').
export const sortPick = (sort, v) => v === '1' || v === '-1' ? { ...sort, dir: +v } : { ...sort, key: v };

// The selection kept to `names` (the items still shown): a hidden anchor or focus goes too, so Enter can't open what isn't shown.
export function prune(s, names) {
  const on = new Set(names);
  return { sel: new Set([...s.sel].filter(n => on.has(n))), anchor: on.has(s.anchor) ? s.anchor : null, focus: on.has(s.focus) ? s.focus : null };
}

// fn one call at a time: a call while one runs is dropped; busy(true / false) as it starts and ends. The editor's Save: a second
// Ctrl+S sent the old mtime and met its own first save as Stale.
export function single(fn, busy = () => {}) {
  let running = false;
  return async (...args) => {
    if (running) return;
    running = true; busy(true);
    try { return await fn(...args); } finally { running = false; busy(false); }
  };
}

// A desktop drop's items (DataTransferItems) as {files, folders}: each file's getAsFile() taken now (the list is empty once the drop
// event ends); a folder is counted and left out (uploads are files only).
export function droppedFiles(items) {
  const out = { files: [], folders: 0 };
  for (const it of items) {
    if (it.kind !== 'file') continue;
    if (it.webkitGetAsEntry?.()?.isDirectory) out.folders++;
    else { const f = it.getAsFile(); if (f) out.files.push(f); }
  }
  return out;
}

// Another PC: nothing of the last one's stays. Its uploads stop (each transfer's AbortController), the folder, the selection and
// the clip go (a paste would send the last PC's paths to this one).
export function onPcSwitch(state) {
  state.transfers.forEach(c => c.abort());
  Object.assign(state, { dir: null, transfers: new Set(), sel: new Set(), anchor: null, focus: null, clip: null });
}

// One file's upload, chunk by chunk. Its controller sits in `transfers` while it runs, so onPcSwitch aborts it; alive() turns false
// when the PC changed, and nothing more goes out (call reads the base at call time: it would reach the new PC). 'done', 'skipped' or 'stopped'.
export async function sendFile({ file, dir, ctl, transfers, call, alive, clashAsk, onChunk }) {
  transfers.add(ctl);
  try {
    let clash = 'ask';
    for (const { offset, length } of chunks(file.size)) {
      if (!alive() || ctl.signal.aborted) return 'stopped';
      const send = c => call(uploadPath(dir, file.name, offset, file.size, c), { method: 'POST', body: file.slice(offset, offset + length),
        headers: { 'Content-Type': 'application/octet-stream' }, signal: ctl.signal });
      const r = offset ? await send(clash) : await retryClash(c => send(clash = c), clashAsk);
      if (!r || r.skipped) return 'skipped';
      onChunk(offset + length);
    }
    return 'done';
  } finally { transfers.delete(ctl); }
}

/* ---------- the DOM part (a page only: Node imports the helpers above) ---------- */
if (typeof document !== 'undefined') {
  const { api, apiUrl, call } = await import('./api.js');
  const { registerScreen, go, current, fail, toast } = await import('./main.js');
  const { h, icon } = await import('./h.js');
  const view = document.getElementById('view-files'), $ = s => view.querySelector(s);
  const main = $('.main'), side = $('.side'), bar = $('.crumbs'), q = $('.search input');

  // The explorer's state. dir: the folder shown ('' This PC, null nothing yet); hist/at: Back and Forward; chat: the code chat's
  // folder it opened from ('' none); sel/anchor/focus: the chosen items' names (see pick); clip:
  // what Cut or Copy took ({cut, dir, names (a Set), paths}; null nothing); transfers: the running uploads' AbortControllers.
  const state = { dir: null, items: [], hist: [], at: -1, sort: { key: 'name', dir: 1 }, showHidden: false, view: 'details', q: '', chat: '', places: null,
    sel: new Set(), anchor: null, focus: null, clip: null, transfers: new Set() };
  let gen = 0; // bumped per listing: a late answer for a folder left since is dropped
  let pcGen = 0; // bumped per PC switch: an upload or editor started for the last PC stops
  // Opens the explorer: at the open code chat's folder (code.js mirrors it on #ws), else at Home.
  function openExplorer() {
    if (current().name === 'files') return;
    go('files', { folder: current().name === 'code' ? document.getElementById('ws').dataset.folder || '' : '' });
  }
  document.addEventListener('click', e => { if (e.target.closest('[data-files]')) openExplorer(); }); // the drawer, the Files tab
  document.addEventListener('ao:files', openExplorer); // tools.js aoOpenWorkspace('files'): the desktop's title bar in Remote
  // Another PC: its own places and folders. The last PC's uploads stop and its editor, preview, questions and menu close (each
  // would send to the new PC); a question still waiting answers null, as a tap outside does.
  document.addEventListener('ao:pc', () => {
    onPcSwitch(state); gen++; pcGen++;
    queue = Promise.resolve(); tx?.remove(); tx = null;
    view.querySelectorAll('.ask').forEach(d => d.click());
    view.querySelectorAll('.overlay').forEach(o => o.remove());
    closeMenu();
  });

  // An error: Full access off shows its message in place of the folder; a bad or missing path is a toast, the explorer stays put.
  function failed(err) {
    if (err.status === 403 && err.message === 'FullAccessOff') {
      state.dir = null;
      for (const el of [side, bar, $('.status')]) fill(el);
      fill(main, h('p', { class: 'empty' }, 'Full access is off on the PC (Settings > Security)'));
    } else if (err.status === 400 || err.status === 404) toast(err.status === 404 ? 'That folder is not there' : 'That is not a path on the PC');
    else fail(err);
  }

  async function loadPlaces() {
    try { state.places = await api.get('/api/files/places'); } catch (err) { failed(err); return false; }
    drawSide();
    return true;
  }

  // Lists `dir` into the state; false, with nothing changed, when it can't.
  async function load(dir) {
    const mine = ++gen;
    let r;
    try { r = await api.get(listUrl(dir, state.showHidden)); } catch (err) { if (mine === gen) failed(err); return false; }
    if (mine !== gen) return false;
    state.dir = r.dir; state.items = r.items;
    return true;
  }

  // Opens `dir`: a new place (step 0) cuts the forward history; Back and Forward (step -1, 1) move along it.
  async function openDir(dir, step = 0) {
    if (!await load(dir)) return;
    if (step) state.at += step;
    else if (state.hist[state.at] !== state.dir) { state.hist = [...state.hist.slice(0, state.at + 1), state.dir]; state.at = state.hist.length - 1; }
    state.q = q.value = '';
    Object.assign(state, { sel: new Set(), anchor: null, focus: null });
    render();
    navAt = Date.now();
  }
  let navAt = 0; // when a folder last opened: a tap that soon after is a double-tap's second, not a pick in the new folder
  const refresh = async () => { if (await loadPlaces() && await load(state.dir)) render(); };

  // The items on screen: the search's matches, sorted (folders first).
  const shown = () => sortItems(state.items.filter(i => i.name.toLowerCase().includes(state.q.toLowerCase())), state.sort.key, state.sort.dir);

  // The chosen items on screen, in screen order (the menu's and the actions' subject).
  const chosen = () => shown().filter(i => state.sel.has(i.name));

  // Draws the folder: the crumbs, the buttons, the lit place, the items in the current view and the status bar.
  const VIEWS = { details: drawDetails, list: drawList, thumbs: drawThumbs };
  function render() {
    drawCrumbs();
    $('[data-act="back"]').disabled = state.at <= 0;
    $('[data-act="fwd"]').disabled = state.at >= state.hist.length - 1;
    $('[data-act="up"]').disabled = !state.dir;
    lightSide();
    $('[data-act="hidden"]').setAttribute('aria-pressed', state.showHidden);
    $('[data-thumb]').hidden = state.view !== 'thumbs';
    const items = shown();
    fill(main, items.length ? VIEWS[state.view](items) : h('p', { class: 'empty' }, state.q ? 'Nothing here matches.' : 'This folder is empty.'));
    paint();
  }
  // The selection on screen: the chosen items lit, cut ones dimmed till pasted, and the status bar's count and note.
  function paint() {
    const cut = state.clip?.cut && state.clip.dir === state.dir ? state.clip.names : new Set();
    main.querySelectorAll('[data-name]').forEach(el => { el.classList.toggle('sel', state.sel.has(el.dataset.name)); el.classList.toggle('cut', cut.has(el.dataset.name)); });
    const n = shown().length, note = selNote(chosen());
    fill($('.status'), h('span', { class: 'count' + (note ? ' has-sel' : '') }, `${n} item${n === 1 ? '' : 's'}`), note && h('span', null, h('b', null, note)));
  }

  // The view and the sort, kept on this device.
  try {
    const v = localStorage.getItem('filesView'), s = JSON.parse(localStorage.getItem('filesSort'));
    if (VIEWS[v]) state.view = v;
    state.showHidden = readShowHidden(localStorage);
    state.thumb = readThumb(localStorage);
    if (['name', 'date', 'type', 'size'].includes(s?.key)) state.sort = { key: s.key, dir: s.dir < 0 ? -1 : 1 };
  } catch {}
  view.querySelectorAll('.seg [data-v]').forEach(b => b.classList.toggle('on', b.dataset.v === state.view));
  const save = () => { try { localStorage.setItem('filesView', state.view); localStorage.setItem('filesSort', JSON.stringify(state.sort)); saveShowHidden(localStorage, state.showHidden); saveThumb(localStorage, state.thumb); } catch {} };
  // The tile size: the slider resizes the tiles live (a CSS variable, no redraw) and is kept with the other preferences.
  const sizeBox = $('[data-thumb]');
  state.thumb = clampThumb(state.thumb);
  sizeBox.value = state.thumb;
  main.style.setProperty('--tile', state.thumb + 'px');
  sizeBox.addEventListener('input', () => { state.thumb = clampThumb(sizeBox.value); main.style.setProperty('--tile', state.thumb + 'px'); save(); });

  const COLS = [['name', 'Name', null], ['date', 'Date modified', 'c-date'], ['type', 'Type', 'c-type'], ['size', 'Size', 'c-size num']];
  function drawDetails(items) {
    const when = ms => ms ? new Date(ms).toLocaleString([], { dateStyle: 'short', timeStyle: 'short' }) : '';
    return h('table', { class: 'details' },
      h('thead', null, h('tr', null, COLS.map(([key, label, cls]) => h('th', { class: cls, dataset: { sort: key } }, label,
        state.sort.key === key && h('span', { class: 'arrow' }, state.sort.dir > 0 ? '\u25B2' : '\u25BC'))))),
      h('tbody', null, items.map(i => {
        const [ic, cls] = fileKind(i);
        return h('tr', { class: 'row' + (i.hidden ? ' ghost' : ''), dataset: { name: i.name } },
          h('td', null, h('div', { class: 'name' }, icon(ic, 'ic sm ' + cls), h('span', null, i.name))),
          h('td', { class: 'dim c-date' }, when(i.mtime)), h('td', { class: 'dim c-type' }, i.type || ''),
          h('td', { class: 'dim num c-size' }, i.dir ? '' : fmtSize(i.size)));
      })));
  }
  function drawList(items) {
    return h('div', { class: 'list' }, items.map(i => {
      const [ic, cls] = fileKind(i);
      return h('div', { class: 'item' + (i.hidden ? ' ghost' : ''), dataset: { name: i.name } }, icon(ic, 'ic sm ' + cls), h('span', null, i.name));
    }));
  }
  // Pictures show their thumbnail (the PC scales them), the type's icon if it can't; anything else its icon.
  function drawThumbs(items) {
    return h('div', { class: 'grid' }, items.map(i => {
      const [ic, cls] = fileKind(i), big = () => icon(ic, 'ic big ' + cls);
      const pic = ic === 'image' && h('img', { loading: 'lazy', alt: '', src: apiUrl('/api/files/thumb?path=' + encodeURIComponent(joinPath(state.dir, i.name)) + '&w=256'),
        onerror: e => e.target.replaceWith(big()) });
      return h('div', { class: 'item' + (i.hidden ? ' ghost' : ''), dataset: { name: i.name } }, h('div', { class: 'thumb' }, pic || big()), h('div', { class: 'label' }, i.name));
    }));
  }

  // Opens an item: a folder (or a drive) in place, a picture in the preview, a text file in the editor, anything else downloads.
  function openItem(item) {
    if (!item) return;
    const how = opener(item);
    if (how === 'folder') openDir(joinPath(state.dir, item.name));
    else if (how === 'image') preview(item);
    else if (how === 'text') edit(item);
    else download(state.dir, [item]);
  }
  const byName = name => state.items.find(i => i.name === name);
  function download(dir, items) {
    const a = h('a', { href: apiUrl(downloadPath(dir, items)), download: '' });
    view.append(a); a.click(); a.remove();
  }

  // An overlay over the explorer (the preview, the editor): its head and body; keys(e) gets its keys, Escape's included.
  function overlay(head, body, keys, cls = '') {
    const o = h('div', { class: 'overlay ' + cls, tabindex: '-1', onkeydown: e => { e.stopPropagation(); keys(e); } }, head, body);
    view.append(o);
    return o;
  }
  const btn = (cls, label, ic, onclick, text) => h('button', { class: cls, 'aria-label': label, title: label, onclick }, icon(ic, 'ic sm'), text);

  // The preview: the folder's pictures one at a time, the arrows (or ← →) step through them, Download, Escape closes.
  function preview(item) {
    const dir = state.dir, pics = shown().filter(i => opener(i) === 'image');
    let at = pics.indexOf(item);
    const step = n => { at = (at + n + pics.length) % pics.length; draw(); };
    const o = overlay(null, null, e => {
      if (e.key === 'Escape') o.remove();
      else if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') step(e.key === 'ArrowLeft' ? -1 : 1);
    }, 'pview');
    // A swipe left or right on a phone steps too (mostly sideways, over 50 px).
    let t0 = null;
    o.addEventListener('touchstart', e => { t0 = e.touches.length === 1 ? e.touches[0] : null; }, { passive: true });
    o.addEventListener('touchend', e => {
      const t = e.changedTouches[0], dx = t0 ? t.clientX - t0.clientX : 0;
      if (t0 && pics.length > 1 && Math.abs(dx) > 50 && Math.abs(dx) > 2 * Math.abs(t.clientY - t0.clientY)) step(dx < 0 ? 1 : -1);
      t0 = null;
    });
    function draw() {
      const x = pics[at];
      fill(o, h('div', { class: 'ohead' }, btn('iconbtn', 'Close (Esc)', 'back', () => o.remove()), icon('image', 'ic sm fi-img'), h('b', null, x.name),
        h('span', { class: 'path size' }, fmtSize(x.size)), h('span', { class: 'grow' }),
        pics.length > 1 && [btn('iconbtn', 'Previous (←)', 'back', () => step(-1)), h('span', { class: 'path' }, `${at + 1} / ${pics.length}`),
          btn('iconbtn', 'Next (→)', 'fwd', () => step(1))],
        btn('btn', 'Download', 'download', () => download(dir, [x]), 'Download')),
      h('div', { class: 'pv' }, h('img', { alt: x.name, src: apiUrl(downloadPath(dir, [x])) })));
      o.focus(); // the pressed Prev / Next is gone with the redraw: the keys reach the overlay again
    }
    draw();
  }

  // The editor: a text file in the mono font; Save (Ctrl+S) asks Overwrite / Reload when the file changed on the PC meanwhile.
  // Escape closes, asking first when there are unsaved changes. A file that isn't text (415 NotText) downloads instead.
  async function edit(item) {
    const g = pcGen; // a late answer after a PC switch would open the last PC's file
    const dir = state.dir, path = joinPath(dir, item.name), textOf = () => api.get('/api/files/text?path=' + encodeURIComponent(path));
    let r;
    try { r = await textOf(); } catch (err) { if (g !== pcGen) return; return err.status === 415 ? download(dir, [item]) : failed(err); }
    if (g !== pcGen) return;
    let { text: kept, mtime } = r;
    const ta = h('textarea', { spellcheck: 'false', 'aria-label': item.name }), dirty = h('span', { class: 'dirty', hidden: '' }, 'Unsaved');
    const mark = () => { dirty.hidden = ta.value === kept; };
    const take = t => { ta.value = kept = t.text; mtime = t.mtime; mark(); };
    ta.value = kept;
    ta.addEventListener('input', mark);
    const stale = () => ask('Changed on the PC', `${item.name} changed on the PC after you opened it.`, [['Reload', 'reload'], ['Overwrite', 'overwrite']]);
    // One save at a time (Save disabled meanwhile); a saved file's new size and date show in the folder behind.
    const saveBtn = btn('btn', 'Save (Ctrl+S)', 'save', () => save(), 'Save');
    const save = single(async () => {
      const text = ta.value;
      try {
        const done = await saveText(path, text, mtime, b => post('/api/files/save', b), stale);
        if (done === 'reload') take(await textOf());
        else if (done) { kept = text; mtime = done.mtime; mark(); toast(`Saved ${item.name}`); if (state.dir === dir) refresh(); }
      } catch (err) { if (err.status === 400 || err.status === 409) toast(errText(err)); else failed(err); } // 409: Stale again on Overwrite
      ta.focus(); // back from a question, so Escape and Ctrl+S reach the editor again
    }, b => { saveBtn.disabled = b; });
    const close = async () => {
      if (dirty.hidden || await ask('Discard changes?', `Your changes to ${item.name} haven't been saved.`, [['Discard', true, 'danger'], ['Keep editing', null]])) o.remove();
      else ta.focus();
    };
    const o = overlay(h('div', { class: 'ohead' }, btn('iconbtn', 'Close (Esc)', 'back', close), icon('codefile', 'ic sm fi-code'), h('b', null, item.name),
      h('span', { class: 'path' }, path), h('span', { class: 'grow' }), dirty, saveBtn), ta, e => {
      if (e.key === 'Escape') close();
      else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's') { e.preventDefault(); save(); }
    });
    ta.focus();
  }

  // A click sorts by a column, picks an item (Ctrl toggles, Shift takes the run) or, in the empty space, clears the selection. A tap
  // (no double-click on a phone) opens a folder and picks a file.
  let lastTap = null;
  let pointer = 'mouse', banded = false, held = false; // held: a long-press opened the menu, so the tap that ends it is no click
  main.addEventListener('pointerdown', e => { pointer = e.pointerType; held = false; }, true);
  main.addEventListener('click', e => {
    if (held) return;
    const key = e.target.closest('th[data-sort]')?.dataset.sort;
    if (key) return sortBy({ key, dir: state.sort.key === key ? -state.sort.dir : 1 });
    const name = e.target.closest('[data-name]')?.dataset.name;
    if (name == null) { if (!banded) { state.sel = new Set(); paint(); } return; }
    const mods = { ctrl: e.ctrlKey || e.metaKey, shift: e.shiftKey };
    if (pointer === 'touch' && Date.now() - navAt < 350) return;
    if (pointer === 'touch' && byName(name)?.dir && !mods.ctrl && !mods.shift) return openItem(byName(name));
    if (pointer === 'touch' && !mods.ctrl && !mods.shift) { // a file: the second tap within 350 ms opens it, the first selects
      const d = doubleTap(lastTap, name, Date.now());
      lastTap = d.next;
      if (d.open) return openItem(byName(name));
    }
    Object.assign(state, pick(shown().map(i => i.name), state, name, mods));
    paint();
  });
  main.addEventListener('dblclick', e => { if (pointer !== 'touch') openItem(byName(e.target.closest('[data-name]')?.dataset.name)); });

  // A mouse drag from the empty space draws a band that picks the items it crosses (added to the selection with Ctrl).
  main.addEventListener('pointerdown', e => {
    if (e.pointerType !== 'mouse' || e.button !== 0 || e.target.closest('[data-name], th, input')) return;
    e.preventDefault(); // no text selection while dragging
    main.focus();
    const r = main.getBoundingClientRect(), at = (x, y) => [x - r.left + main.scrollLeft, y - r.top + main.scrollTop];
    const [x0, y0] = at(e.clientX, e.clientY), base = e.ctrlKey || e.metaKey ? state.sel : new Set();
    let band = null;
    const move = m => {
      const [x1, y1] = at(m.clientX, m.clientY);
      if (!band && Math.hypot(x1 - x0, y1 - y0) < 5) return;
      band ||= main.appendChild(h('div', { class: 'band' }));
      const L = Math.min(x0, x1), T = Math.min(y0, y1), W = Math.abs(x1 - x0), H = Math.abs(y1 - y0);
      Object.assign(band.style, { left: L + 'px', top: T + 'px', width: W + 'px', height: H + 'px' });
      state.sel = new Set(base);
      for (const el of main.querySelectorAll('[data-name]')) {
        const b = el.getBoundingClientRect(), [bx, by] = at(b.left, b.top);
        if (bx < L + W && bx + b.width > L && by < T + H && by + b.height > T) state.sel.add(el.dataset.name);
      }
      paint();
    };
    const up = () => {
      document.removeEventListener('pointermove', move); document.removeEventListener('pointerup', up);
      if (band) { band.remove(); banded = true; setTimeout(() => { banded = false; }); } // the click that ends the drag keeps the band's pick
    };
    document.addEventListener('pointermove', move); document.addEventListener('pointerup', up);
  });

  // Keys on the items: Ctrl+A, the arrows (Shift for a run), Enter opens, Backspace / Alt+Up up a level, Alt+Left/Right the history.
  // 4b-2b: its keys (Delete, F2, Ctrl+C/X/V) extend keyAct and land in ACTS.
  // Letters with no Ctrl or Alt go to the item starting with them (typeTo); a pause of a second starts the word again.
  let typed = '', typedAt = 0;
  main.addEventListener('keydown', e => {
    const act = e.target === main && keyAct(e), names = shown().map(i => i.name);
    if (!act && e.target === main && e.key.length === 1 && !e.ctrlKey && !e.metaKey && !e.altKey) {
      if (e.timeStamp - typedAt > 1000) typed = '';
      typedAt = e.timeStamp;
      if (e.key === ' ' && !typed) return;
      e.preventDefault();
      const to = typeTo(names, state.focus, typed += e.key);
      if (to == null) return;
      Object.assign(state, pick(names, state, to));
      paint();
      main.querySelector(`[data-name="${CSS.escape(to)}"]`)?.scrollIntoView({ block: 'nearest' });
      return;
    }
    if (!act) return;
    e.preventDefault();
    if (act === 'all') { state.sel = new Set(names); paint(); }
    else if (act === 'open') openItem(byName(state.focus));
    else if (act === 'arrow') {
      const step = arrowStep(e.key, state.view, perLine());
      if (!step || !names.length) return;
      Object.assign(state, pick(names, state, stepTo(names, state.focus, step), { shift: e.shiftKey }));
      paint();
      main.querySelector(`[data-name="${CSS.escape(state.focus)}"]`)?.scrollIntoView({ block: 'nearest' });
    } else ACTS[act]();
  });
  // Items a line holds: a Thumbnails row, a List column (from where they sit).
  function perLine() {
    const els = [...main.querySelectorAll('[data-name]')], at = state.view === 'list' ? 'offsetLeft' : 'offsetTop';
    const n = els.findIndex(el => el[at] !== els[0][at]);
    return n < 0 ? els.length : n;
  }

  // The breadcrumb: This PC, then the drive and each folder (all but the last two fold away on a phone); its empty space types a path.
  function drawCrumbs() {
    const parts = crumbs(state.dir), far = i => i < parts.length - 2 ? 'far' : null;
    fill(bar, h('button', { class: parts.length > 1 ? 'far' : null, dataset: { path: '' } }, 'This PC'), parts.map((p, i) => [
      h('span', { class: 'sep' + (far(i) ? ' far' : '') }, '\u203A'), h('button', { class: far(i), dataset: { path: crumbPath(parts, i) } }, p)]));
  }
  bar.addEventListener('click', e => {
    const b = e.target.closest('button');
    if (b) return openDir(b.dataset.path);
    if (e.target !== bar || state.dir === null) return;
    const input = h('input', { value: state.dir, 'aria-label': 'Path', spellcheck: 'false' });
    let done = false;
    const end = open => { if (done) return; done = true; if (open && input.value.trim()) openDir(input.value.trim()); drawCrumbs(); };
    input.addEventListener('keydown', e => { if (e.key === 'Enter') end(true); else if (e.key === 'Escape') end(false); });
    input.addEventListener('blur', () => end(false));
    fill(bar, input);
    input.focus(); input.select();
  });

  // The sidebar: This chat (from a code chat), Quick access and the drives with their free space.
  function drawSide() {
    const p = state.places, place = (ic, label, path) => h('button', { dataset: { path } }, icon(ic, 'ic sm'), h('span', null, label));
    fill(side,
      state.chat && place('chat', 'This chat', state.chat),
      h('h4', null, 'QUICK ACCESS'),
      [['home', 'Home', p.home], ['desktop', 'Desktop', p.desktop], ['doc', 'Documents', p.documents], ['download', 'Downloads', p.downloads],
        ['image', 'Pictures', p.pictures]].filter(x => x[2]).map(x => place(...x)),
      h('h4', null, 'DRIVES'),
      (p.drives || []).map(d => [
        h('button', { dataset: { path: d.name } }, icon('drive', 'ic sm'), h('span', null, d.name.replace(/\\$/, '')), h('span', { class: 'free' }, fmtSize(d.free) + ' free')),
        h('div', { class: 'drivebar' }, h('i', { style: `width:${d.total ? Math.round((d.total - d.free) / d.total * 100) : 0}%` }))]));
    lightSide();
  }
  const norm = p => String(p).toLowerCase().replace(/[\\/]+$/, '');
  const lightSide = () => side.querySelectorAll('button').forEach(b => b.classList.toggle('on', state.dir !== null && norm(b.dataset.path) === norm(state.dir)));
  side.addEventListener('click', e => { const b = e.target.closest('button[data-path]'); if (b) { side.classList.remove('open'); openDir(b.dataset.path); } });

  // A question in the view: `text` and a button per [label, value, cls] (ghost buttons, the last a plain one); resolves to the pressed
  // button's value, null for Escape or a tap outside. With `field` (its first text) it asks for a name instead: Enter or a truthy
  // button resolves to the typed name.
  function ask(title, text, buttons, field) {
    return new Promise(resolve => {
      const done = v => { dlg.remove(); document.removeEventListener('keydown', esc, true); resolve(input && v ? input.value.trim() : v); };
      const esc = e => { if (e.key === 'Escape') { e.stopPropagation(); done(null); } };
      const input = field != null && h('input', { value: field, maxlength: '200', spellcheck: 'false', 'aria-label': title, onkeydown: e => { if (e.key === 'Enter') done(true); } });
      const dlg = h('div', { class: 'ask', onclick: e => { if (e.target === dlg) done(null); } },
        h('div', { class: 'box', role: 'dialog', 'aria-label': title }, h('h4', null, title), text && h('p', null, text), input,
          h('div', { class: 'btns' }, buttons.map(([label, value, cls], i) =>
            h('button', { class: 'btn ' + (cls ?? (i === buttons.length - 1 ? '' : 'ghost')), onclick: () => done(value) }, label)))));
      document.addEventListener('keydown', esc, true);
      view.append(dlg);
      if (input) { input.focus(); input.select(); } else dlg.querySelector('.btns button:last-child').focus();
    });
  }
  // New folder's and Rename's name, in the view (main.js's name sheet centred on the whole window, over the places).
  const askName = (title, value, yes) => ask(title, null, [['Cancel', null], [yes, true]], value);
  const clashAsk = names => ask('Replace or skip?', 'The destination already has: ' + nameList(names), [['Replace', 'replace'], ['Skip', 'skip'], ['Keep both', 'both']]);
  const sure = (lead, paths) => ask('Delete for good?', `${lead}Delete ${itemsText(paths)} for good? This can't be undone.`, [['Cancel', null], ['Delete', true, 'danger']]);
  const post = (path, body) => api.post(path, body);

  // An action's requests: its toast when it says one, a refusal (400, 409) said plainly, anything else failed(); then the folder again.
  async function attempt(run) {
    try { const said = await run(); if (said) toast(said); } catch (err) { if (err.status === 400 || err.status === 409) toast(errText(err)); else failed(err); }
    if (state.dir !== null) refresh(); // null: failed() put Full access's message up
  }
  const only = () => { const c = chosen(); return c.length === 1 ? c[0] : null; };
  const chose = name => Object.assign(state, { sel: new Set([name]), anchor: name, focus: name });
  // Cut or Copy: the chosen items into the clip (cut ones dim till pasted).
  function take(cut) {
    const dir = state.dir, names = chosen().map(i => i.name);
    if (!dir || !names.length) return;
    state.clip = { cut, dir, names: new Set(names), paths: names.map(n => joinPath(dir, n)) };
    paint();
    toast(`${itemsText(state.clip.paths)} ${cut ? 'cut' : 'copied'}`);
  }
  // Paste into `dest`: a cut clip moves (and is used up), a copied one copies.
  function paste(dest) {
    const clip = state.clip;
    if (!state.dir || !clip) return;
    attempt(async () => {
      const said = await placePaths(clip.cut, clip.paths, dest, post, clashAsk);
      if (said && clip.cut) state.clip = null;
      return said;
    });
  }
  // Delete to the Recycle Bin, or for good (Shift+Del, asked first).
  function remove(permanent) {
    const dir = state.dir, paths = chosen().map(i => joinPath(dir, i.name));
    if (!dir || !paths.length) return;
    attempt(async () => permanent && !await sure('', paths) ? null
      : deletePaths(paths, b => post('/api/files/delete', b), rest => sure('The PC\'s Recycle Bin can\'t take them. ', rest), permanent));
  }

  // The toolbar's, the menu's and the keys' actions by their data-act name. Each needs a folder (This PC lists the drives); Open
  // opens a drive there too.
  const ACTS = {
    back: () => state.at > 0 && openDir(state.hist[state.at - 1], -1),
    fwd: () => state.at < state.hist.length - 1 && openDir(state.hist[state.at + 1], 1),
    up: () => { if (state.dir) { const parts = crumbs(state.dir); openDir(crumbPath(parts, parts.length - 2)); } },
    refresh,
    places: () => side.classList.toggle('open'),
    open: () => { if (state.dir !== null) openItem(only()); },
    download: () => { const items = chosen(); if (state.dir && items.length) download(state.dir, items); },
    upload: () => { if (state.dir) picker.click(); },
    cut: () => take(true),
    copy: () => take(false),
    copypath: () => {
      const items = chosen();
      if (state.dir && items.length) navigator.clipboard.writeText(pathsText(state.dir, items.map(i => i.name)))
        .then(() => toast(items.length === 1 ? 'Path copied' : `${items.length} paths copied`), () => toast('Could not copy'));
    },
    paste: () => paste(state.dir),
    pasteinto: () => { const f = only(); if (f?.dir) paste(joinPath(state.dir, f.name)); },
    rename: async () => {
      const dir = state.dir, item = only();
      if (!dir || !item) return;
      const name = await askName('Rename', item.name, 'Rename');
      if (name && name !== item.name) attempt(async () => {
        await post('/api/files/rename', { path: joinPath(dir, item.name), name });
        chose(name);
      });
    },
    newfolder: async () => {
      const dir = state.dir;
      if (!dir) return;
      const name = await askName('New folder', newFolderName(state.items.map(i => i.name)), 'Create');
      if (name) attempt(async () => {
        await post('/api/files/mkdir', { path: joinPath(dir, name) });
        chose(name);
      });
    },
    sort: () => { const r = $('[data-act="sort"]').getBoundingClientRect(); showMenu(sortRows(state.sort, state.showHidden), r.left, r.bottom + 4); },
    delete: () => remove(false),
    purge: () => remove(true),
  };
  // A sort from the Sort menu or a column heading (one state.sort, kept on this device).
  const toggleHidden = () => { state.showHidden = !state.showHidden; save(); refresh(); };
  const sortBy = sort => { state.sort = sort; save(); render(); };
  view.addEventListener('click', e => {
    const act = e.target.closest('[data-act]')?.dataset.act;
    if (Object.hasOwn(ACTS, act)) ACTS[act]();
    else if (act === 'hidden') toggleHidden();
    else if (act?.startsWith('sort:')) sortBy(sortPick(state.sort, act.slice(5)));
  });

  // The context menu: a right-click, or a 500 ms press on a phone. On an item it picks it first (a selection it is in stays), in the
  // empty space it clears the selection; its rows are [data-act] buttons, so the click above runs them. Escape, a press outside or a
  // scroll closes it.
  let menu = null;
  const closeMenu = () => { menu?.remove(); menu = null; };
  function openMenu(target, x, y) {
    closeMenu();
    const name = target.closest('[data-name]')?.dataset.name;
    if (name == null) state.sel = new Set();
    else if (!state.sel.has(name)) Object.assign(state, pick(shown().map(i => i.name), state, name));
    paint();
    showMenu(menuItems(chosen(), { clip: state.clip, upload: Object.hasOwn(ACTS, 'upload') }), x, y);
  }
  // A menu of `rows` (menuItems' shape; no icon leaves its space) at x, y.
  function showMenu(rows, x, y) {
    closeMenu();
    menu = h('div', { class: 'menu', role: 'menu', onclick: e => { if (e.target.closest('button')) closeMenu(); } },
      rows.map(row => row
        ? h('button', { role: 'menuitem', class: row[0] === 'delete' ? 'danger' : null, dataset: { act: row[0] }, disabled: row[4] },
          row[2] ? icon(row[2], 'ic sm') : h('i', { class: 'ic sm' }), h('span', null, row[1]), row[3] && h('kbd', null, row[3]))
        : h('hr')));
    view.append(menu);
    const v = view.getBoundingClientRect(); // kept 8px inside the view
    menu.style.left = Math.max(8, Math.min(x - v.left, v.width - menu.offsetWidth - 8)) + 'px';
    menu.style.top = Math.max(8, Math.min(y - v.top, v.height - menu.offsetHeight - 8)) + 'px';
  }
  main.addEventListener('contextmenu', e => { e.preventDefault(); if (pointer !== 'touch') openMenu(e.target, e.clientX, e.clientY); });
  main.addEventListener('pointerdown', e => {
    if (e.pointerType !== 'touch') return;
    const { clientX: x, clientY: y, target } = e, evs = ['pointerup', 'pointercancel', 'pointermove'];
    const timer = setTimeout(() => { held = true; openMenu(target, x, y); }, 500);
    const stop = m => { if (m.type !== 'pointermove' || Math.hypot(m.clientX - x, m.clientY - y) > 10) { clearTimeout(timer); evs.forEach(n => document.removeEventListener(n, stop)); } };
    evs.forEach(n => document.addEventListener(n, stop));
  });
  document.addEventListener('pointerdown', e => { if (menu && !menu.contains(e.target)) closeMenu(); }, true);
  document.addEventListener('keydown', e => { if (menu && e.key === 'Escape') { e.stopPropagation(); closeMenu(); } }, true);
  main.addEventListener('scroll', closeMenu);

  // A mouse drag of the chosen items onto a folder moves them there; Ctrl copies. External file drops are 4b-2c's upload.
  let dragging = false, lit = null;
  const light = el => { if (lit !== el) { lit?.classList.remove('drop'); el?.classList.add('drop'); lit = el; } };
  const dropOn = e => { const el = dragging && e.target.closest?.('[data-name]'); return el && byName(el.dataset.name)?.dir && !state.sel.has(el.dataset.name) ? el : null; };
  main.addEventListener('pointerdown', e => { const el = e.target.closest('[data-name]'); if (el) el.draggable = e.pointerType === 'mouse' && !!state.dir; });
  main.addEventListener('dragstart', e => {
    const name = e.target.closest?.('[data-name]')?.dataset.name;
    if (name == null) return;
    if (!state.sel.has(name)) { Object.assign(state, pick(shown().map(i => i.name), state, name)); paint(); }
    dragging = true;
    e.dataTransfer.effectAllowed = 'copyMove';
    e.dataTransfer.setData('text/plain', name);
  });
  main.addEventListener('dragend', () => { dragging = false; light(null); });
  // Files dragged in from the desktop upload into the folder ("Drop to upload" while over the list).
  const fromDesktop = e => !dragging && !!state.dir && e.dataTransfer.types.includes('Files');
  main.addEventListener('dragover', e => {
    const el = dropOn(e), up = fromDesktop(e);
    light(el);
    main.classList.toggle('dropping', up);
    if (el || up) { e.preventDefault(); e.dataTransfer.dropEffect = up ? 'copy' : e.ctrlKey ? 'copy' : 'move'; }
  });
  main.addEventListener('dragleave', e => { if (!main.contains(e.relatedTarget)) { light(null); main.classList.remove('dropping'); } });
  main.addEventListener('drop', e => {
    const el = dropOn(e), dir = state.dir;
    light(null);
    main.classList.remove('dropping');
    if (fromDesktop(e)) {
      e.preventDefault();
      const { files, folders } = droppedFiles([...e.dataTransfer.items]); // taken now: the items are gone once this handler returns
      if (folders) toast("Folders can't be uploaded yet; drop the files inside");
      return upload(files);
    }
    if (!el) return;
    e.preventDefault();
    attempt(() => placePaths(!e.ctrlKey, chosen().map(i => joinPath(dir, i.name)), joinPath(dir, el.dataset.name), post, clashAsk));
  });
  // Uploads: one file at a time into the folder they were dropped or picked in, 8 MB a request, each a row in the transfers panel
  // with its progress and Cancel. A name already there asks Replace / Skip / Keep both before the first byte.
  // ponytail: progress moves per 8 MB chunk (fetch has no upload progress); XHR's upload.onprogress if small files need a smooth bar.
  const picker = h('input', { type: 'file', multiple: true, onchange: () => { upload([...picker.files]); picker.value = ''; } });
  let tx = null, queue = Promise.resolve(); // the transfers panel; the uploads waiting their turn
  function upload(files) {
    const dir = state.dir;
    if (!dir || !files.length) return;
    tx ||= view.appendChild(h('div', { class: 'transfers' }, h('h5', null, h('span', null, 'Uploading to the PC'))));
    for (const file of files) {
      const ctl = new AbortController(), bar = h('i', { style: 'width:0%' }), note = h('span', null, '0%');
      let started = false;
      const stop = btn('iconbtn', 'Cancel', 'x', () => {
        ctl.abort();
        if (started) post('/api/files/upload/cancel', { dir, name: file.name }).catch(() => {}).then(() => state.dir === dir && refresh()); // the PC drops the part file
        end('Cancelled');
      });
      const row = tx.appendChild(h('div', { class: 'tx' }, h('div', { class: 'l' }, h('span', null, file.name), h('span', null, note, stop)), h('div', { class: 'bar2' }, bar)));
      const end = said => {
        stop.remove(); note.textContent = said;
        setTimeout(() => { row.remove(); if (tx && !tx.querySelector('.tx')) { tx.remove(); tx = null; } }, 2000);
      };
      const mine = pcGen; // the PC this upload was started for
      queue = queue.then(async () => {
        if (ctl.signal.aborted || mine !== pcGen) return;
        started = true;
        try {
          const r = await sendFile({ file, dir, ctl, transfers: state.transfers, call, alive: () => mine === pcGen, clashAsk,
            onChunk: done => { bar.style.width = (note.textContent = percent(done, file.size) + '%'); } });
          if (r === 'stopped') return;
          end(r === 'skipped' ? 'Skipped' : 'Done');
          if (r === 'done' && state.dir === dir) refresh();
        } catch (err) { if (err.name !== 'AbortError' && mine === pcGen) end(errText(err)); }
      });
    }
  }

  q.addEventListener('input', () => { state.q = q.value; Object.assign(state, prune(state, shown().map(i => i.name))); render(); });
  // A phone folds the search to its icon: a tap opens it, leaving it empty folds it again.
  $('.search').addEventListener('click', () => { $('.search').classList.add('open'); q.focus(); });
  q.addEventListener('blur', () => { if (!q.value) $('.search').classList.remove('open'); });
  $('.seg').addEventListener('change', e => { state.view = e.currentTarget.querySelector('.on').dataset.v; save(); render(); });

  registerScreen('files', {
    // From a code chat its folder (with This chat in the sidebar), else Home; back here (or a reconnect) the same folder again.
    async show(params) {
      const chat = params?.folder || '';
      if (state.dir !== null && chat === state.chat) return refresh();
      Object.assign(state, { chat, hist: [], at: -1 });
      if (await loadPlaces()) openDir(chat || state.places.home);
    },
  });
}
