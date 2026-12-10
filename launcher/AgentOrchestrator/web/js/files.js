// The explorer: the PC's files in Details, List and Thumbnails (the /api/files/* routes, behind Full access and the web app lock).
// The pure helpers below are Node-tested; the explorer's DOM part loads only in a page. Details view, navigation and the
// sidebar here; 4b-2 adds List and Thumbnails, selection, the menu, keys, the actions, transfers, the editor and the preview.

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
const KINDS = [['codefile', 'fi-code', 'js mjs cjs ts tsx jsx cs py json html css xml ps1 sh bat cmd c cpp h java go rs yml yaml toml ini sql'],
  ['image', 'fi-img', 'png jpg jpeg gif webp bmp svg ico'], ['doc', 'fi-doc', 'txt md pdf doc docx rtf log csv xlsx'], ['zip', 'fi-zip', 'zip 7z rar tar gz']];
export function fileKind(item) {
  if (item.dir) return ['folder', 'fi-dir'];
  const ext = /\.([^.]+)$/.exec(item.name)?.[1].toLowerCase();
  const k = KINDS.find(([, , exts]) => exts.split(' ').includes(ext));
  return k ? [k[0], k[1]] : ['file', 'fi-other'];
}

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

// The download of `items` in `dir`: one file as it is, a folder or several items one zip named for the folder (a root by its letter).
export function downloadPath(dir, items) {
  if (items.length === 1 && !items[0].dir) return '/api/files/download?path=' + encodeURIComponent(joinPath(dir, items[0].name));
  const name = items.length === 1 ? items[0].name : (crumbs(dir).pop() || 'files').replace(/:$/, '');
  return '/api/files/zip?paths=' + encodeURIComponent(items.map(i => joinPath(dir, i.name)).join('|')) + '&name=' + encodeURIComponent(name);
}

/* ---------- the DOM part (a page only: Node imports the helpers above) ---------- */
if (typeof document !== 'undefined') {
  const { api } = await import('./api.js');
  const { registerScreen, go, current, fail, toast } = await import('./main.js');
  const { h, icon } = await import('./h.js');
  const view = document.getElementById('view-files'), $ = s => view.querySelector(s);
  const main = $('.main'), side = $('.side'), bar = $('.crumbs'), q = $('.search input');

  // The explorer's state. dir: the folder shown ('' This PC, null nothing yet); hist/at: Back and Forward; chat: the code chat's
  // folder it opened from ('' none). 4b-2's selection, clipboard and transfers go here too.
  const state = { dir: null, items: [], hist: [], at: -1, sort: { key: 'name', dir: 1 }, view: 'details', q: '', chat: '', places: null };
  let gen = 0; // bumped per listing: a late answer for a folder left since is dropped

  // Opens the explorer: at the open code chat's folder (code.js mirrors it on #ws), else at Home.
  function openExplorer() {
    if (current().name === 'files') return;
    go('files', { folder: current().name === 'code' ? document.getElementById('ws').dataset.folder || '' : '' });
  }
  document.addEventListener('click', e => { if (e.target.closest('[data-files]')) openExplorer(); }); // the drawer, the Files tab
  document.addEventListener('ao:files', openExplorer); // tools.js aoOpenWorkspace('files'): the desktop's title bar in Remote
  document.addEventListener('ao:pc', () => { state.dir = null; }); // another PC: its own places and folders

  // An error: Full access off shows its message in place of the folder; a bad or missing path is a toast, the explorer stays put.
  function failed(err) {
    if (err.status === 403 && err.message === 'FullAccessOff') {
      state.dir = null;
      for (const el of [side, bar, $('.status')]) el.replaceChildren();
      main.replaceChildren(h('p', { class: 'empty' }, 'Full access is off on the PC (Settings > Security)'));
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
    try { r = await api.get('/api/files/list?dir=' + encodeURIComponent(dir)); } catch (err) { if (mine === gen) failed(err); return false; }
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
    render();
  }
  const refresh = async () => { if (await loadPlaces() && await load(state.dir)) render(); };

  // The items on screen: the search's matches, sorted (folders first).
  const shown = () => sortItems(state.items.filter(i => i.name.toLowerCase().includes(state.q.toLowerCase())), state.sort.key, state.sort.dir);

  // Draws the folder: the crumbs, the buttons, the lit place, the items in the current view and the status bar.
  // 4b-2: VIEWS gets list and thumbs (and their seg buttons lose `disabled`).
  const VIEWS = { details: drawDetails };
  function render() {
    drawCrumbs();
    $('[data-act="back"]').disabled = state.at <= 0;
    $('[data-act="fwd"]').disabled = state.at >= state.hist.length - 1;
    $('[data-act="up"]').disabled = !state.dir;
    lightSide();
    const items = shown();
    main.replaceChildren(items.length ? VIEWS[state.view](items) : h('p', { class: 'empty' }, state.q ? 'Nothing here matches.' : 'This folder is empty.'));
    $('.status').replaceChildren(h('span', { class: 'count' }, `${items.length} item${items.length === 1 ? '' : 's'}`));
  }

  const COLS = [['name', 'Name', null], ['date', 'Date modified', 'c-date'], ['type', 'Type', 'c-type'], ['size', 'Size', 'c-size num']];
  function drawDetails(items) {
    const when = ms => ms ? new Date(ms).toLocaleString([], { dateStyle: 'short', timeStyle: 'short' }) : '';
    return h('table', { class: 'details' },
      h('thead', null, h('tr', null, COLS.map(([key, label, cls]) => h('th', { class: cls, dataset: { sort: key } }, label,
        state.sort.key === key && h('span', { class: 'arrow' }, state.sort.dir > 0 ? '\u25B2' : '\u25BC'))))),
      h('tbody', null, items.map(i => {
        const [ic, cls] = fileKind(i);
        return h('tr', { class: 'row', dataset: { name: i.name } },
          h('td', null, h('div', { class: 'name' }, icon(ic, 'ic sm ' + cls), h('span', null, i.name))),
          h('td', { class: 'dim c-date' }, when(i.mtime)), h('td', { class: 'dim c-type' }, i.type || ''),
          h('td', { class: 'dim num c-size' }, i.dir ? '' : fmtSize(i.size)));
      })));
  }
  main.addEventListener('click', e => {
    const key = e.target.closest('th[data-sort]')?.dataset.sort;
    if (!key) return;
    state.sort = { key, dir: state.sort.key === key ? -state.sort.dir : 1 };
    render();
  });
  main.addEventListener('dblclick', e => {
    const name = e.target.closest('[data-name]')?.dataset.name, item = state.items.find(i => i.name === name);
    if (item?.dir) openDir(joinPath(state.dir, item.name));
  });

  // The breadcrumb: This PC, then the drive and each folder (all but the last two fold away on a phone); its empty space types a path.
  function drawCrumbs() {
    const parts = crumbs(state.dir), far = i => i < parts.length - 2 ? 'far' : null;
    bar.replaceChildren(h('button', { class: parts.length > 1 ? 'far' : null, dataset: { path: '' } }, 'This PC'), ...parts.flatMap((p, i) => [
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
    bar.replaceChildren(input);
    input.focus(); input.select();
  });

  // The sidebar: This chat (from a code chat), Quick access and the drives with their free space.
  function drawSide() {
    const p = state.places, place = (ic, label, path) => h('button', { dataset: { path } }, icon(ic, 'ic sm'), h('span', null, label));
    side.replaceChildren(
      state.chat ? place('chat', 'This chat', state.chat) : '',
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

  view.addEventListener('click', e => {
    const act = e.target.closest('[data-act]')?.dataset.act;
    if (act === 'back' || act === 'fwd') { const step = act === 'back' ? -1 : 1; openDir(state.hist[state.at + step], step); }
    else if (act === 'up') { const parts = crumbs(state.dir); openDir(crumbPath(parts, parts.length - 2)); }
    else if (act === 'refresh') refresh();
    else if (act === 'places') side.classList.toggle('open');
  });
  q.addEventListener('input', () => { state.q = q.value; render(); });
  // A phone folds the search to its icon: a tap opens it, leaving it empty folds it again.
  $('.search').addEventListener('click', () => { $('.search').classList.add('open'); q.focus(); });
  q.addEventListener('blur', () => { if (!q.value) $('.search').classList.remove('open'); });
  $('.seg').addEventListener('change', e => { state.view = e.currentTarget.querySelector('.on').dataset.v; render(); });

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
