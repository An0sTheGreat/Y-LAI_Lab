import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import * as files from '../js/files.js';

const { sortItems, keepBothName, chunks, crumbs } = files;
const read = p => readFileSync(new URL(p, import.meta.url), 'utf8');
const html = read('../index.html'), css = read('../styles.css'), js = read('../js/files.js');
const view = () => { const s = html.indexOf('id="view-files"'), e = html.indexOf('</section>', s); return s < 0 ? '' : html.slice(s, e); };

test('keepBothName: the next free "name (n).ext"', () => {
  assert.equal(keepBothName(['a.txt', 'a (2).txt'], 'a.txt'), 'a (3).txt');
  assert.equal(keepBothName([], 'noext'), 'noext (2)');
});

test('chunks: 8 MB pieces that cover the file; an empty file is one empty chunk', () => {
  const c = chunks(20e6);
  assert.equal(c.length, 3);
  assert.equal(c.reduce((s, x) => s + x.length, 0), 20e6);
  assert.deepEqual(chunks(0), [{ offset: 0, length: 0 }]);
});

test('sortItems: folders first, names in numeric order', () => {
  const items = [{ name: 'file10', dir: false }, { name: 'zdir', dir: true }, { name: 'file2', dir: false }];
  assert.deepEqual(sortItems(items, 'name', 1).map(i => i.name), ['zdir', 'file2', 'file10']);
});

test('crumbs: the drive and the parts', () => {
  assert.deepEqual(crumbs('C:\\Users\\x'), ['C:', 'Users', 'x']);
});

test('crumbPath: a crumb back to its path, the drive as its root; joinPath: a name in a folder, a drive alone at This PC', () => {
  const { crumbPath, joinPath } = files;
  const parts = crumbs('C:\\Users\\x');
  assert.equal(crumbPath(parts, 0), 'C:\\');
  assert.equal(crumbPath(parts, 1), 'C:\\Users');
  assert.equal(crumbPath(parts, -1), ''); // the parent of a drive: This PC (the drives)
  assert.equal(joinPath('C:\\', 'Users'), 'C:\\Users');
  assert.equal(joinPath('C:\\Users', 'x'), 'C:\\Users\\x');
  assert.equal(joinPath('', 'D:\\'), 'D:\\');
});

test('fileKind: the icon and colour for a folder, code, a picture and anything else', () => {
  const { fileKind } = files;
  assert.deepEqual(fileKind({ name: 'a', dir: true }), ['folder', 'fi-dir']);
  assert.deepEqual(fileKind({ name: 'x.JS' }), ['codefile', 'fi-code']);
  assert.deepEqual(fileKind({ name: 'p.png' }), ['image', 'fi-img']);
  assert.deepEqual(fileKind({ name: 'noext' }), ['file', 'fi-other']);
  assert.deepEqual([0, 1536, 12 << 20].map(files.fmtSize), ['0 B', '1.5 KB', '12 MB']);
});

test('pick: a click picks one, Ctrl toggles, Shift takes the run from the anchor (Ctrl+Shift adds it); stepTo: the arrow keys', () => {
  const { pick, stepTo } = files, names = ['a', 'b', 'c', 'd', 'e'], none = { sel: new Set(), anchor: null, focus: null };
  const one = pick(names, none, 'b');
  assert.deepEqual([[...one.sel], one.anchor, one.focus], [['b'], 'b', 'b']);
  const run = pick(names, one, 'd', { shift: true });
  assert.deepEqual([[...run.sel], run.anchor, run.focus], [['b', 'c', 'd'], 'b', 'd']);
  assert.deepEqual([...pick(names, run, 'a', { shift: true }).sel], ['a', 'b']); // the run from the anchor again, not from the focus
  const tog = pick(names, run, 'c', { ctrl: true });
  assert.deepEqual([[...tog.sel], tog.anchor], [['b', 'd'], 'c']);
  assert.deepEqual([...pick(names, { ...tog, anchor: 'd' }, 'e', { ctrl: true, shift: true }).sel], ['b', 'd', 'e']);
  assert.deepEqual([...pick(names, none, 'c', { shift: true }).sel], ['c']); // no anchor yet: a plain pick
  assert.equal(stepTo(names, 'b', 1), 'c');
  assert.equal(stepTo(names, 'a', -1), 'a');
  assert.equal(stepTo(names, 'e', 1), 'e');
  assert.equal(stepTo(names, null, 1), 'a');
});

test('retryClash: asks once on a 409 Clash, sends again with the choice; no choice sends nothing; other errors pass through', async () => {
  const { retryClash } = files;
  const clash = Object.assign(new Error('Clash'), { status: 409, body: { error: 'Clash', names: ['a.txt'] } });
  const sent = [], asked = [];
  const run = c => { sent.push(c); if (c === 'ask') throw clash; return { done: 1 }; };
  assert.deepEqual(await retryClash(run, async names => { asked.push(names); return 'both'; }), { done: 1 });
  assert.deepEqual([sent, asked], [['ask', 'both'], [['a.txt']]]);
  sent.length = 0;
  assert.equal(await retryClash(run, async () => null), null);
  assert.deepEqual(sent, ['ask']);
  const other = Object.assign(new Error('Exists'), { status: 409 });
  await assert.rejects(retryClash(() => { throw other; }, async () => 'skip'), other);
  assert.deepEqual(await retryClash(c => ({ c }), async () => 'skip'), { c: 'ask' }); // no clash: no question
});

test('percent: an upload\'s progress, whole percents, an empty file done', () => {
  assert.deepEqual([files.percent(0, 200), files.percent(8 << 20, 20e6), files.percent(20e6, 20e6), files.percent(0, 0)], [0, 41, 100, 100]);
});

test('arrowStep: Details down a line, List down its columns, Thumbnails across its rows', () => {
  const { arrowStep } = files;
  assert.deepEqual(['ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight'].map(k => arrowStep(k, 'details', 4)), [-1, 1, 0, 0]);
  assert.deepEqual(['ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight'].map(k => arrowStep(k, 'list', 4)), [-1, 1, -4, 4]);
  assert.deepEqual(['ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight'].map(k => arrowStep(k, 'thumbs', 4)), [-4, 4, -1, 1]);
});

test('keyAct: Ctrl+A, Enter, the arrows, Backspace and Alt+Up up, Alt+Left/Right the history; other keys nothing', () => {
  const k = (key, mods = {}) => files.keyAct({ key, ...mods });
  assert.deepEqual([k('a', { ctrlKey: true }), k('A', { metaKey: true }), k('Enter'), k('ArrowDown'), k('Backspace')], ['all', 'all', 'open', 'arrow', 'up']);
  assert.deepEqual([k('ArrowUp', { altKey: true }), k('ArrowLeft', { altKey: true }), k('ArrowRight', { altKey: true })], ['up', 'back', 'fwd']);
  assert.deepEqual([k('a'), k('q', { ctrlKey: true }), k('ArrowDown', { altKey: true }), k('Escape')], [null, null, null, null]);
});

test('keyAct: Del, Shift+Del, F2, F5, Ctrl+X/C/V and Ctrl+Shift+N are the actions\' names', () => {
  const k = (key, mods = {}) => files.keyAct({ key, ...mods });
  assert.deepEqual([k('Delete'), k('Delete', { shiftKey: true }), k('F2'), k('F5')], ['delete', 'purge', 'rename', 'refresh']);
  assert.deepEqual([k('x', { ctrlKey: true }), k('C', { metaKey: true }), k('v', { ctrlKey: true }), k('N', { ctrlKey: true, shiftKey: true })],
    ['cut', 'copy', 'paste', 'newfolder']);
  assert.deepEqual([k('C', { ctrlKey: true, shiftKey: true }), k('c', { metaKey: true, shiftKey: true })], ['copypath', 'copypath']);
});

test('pathsText: each chosen item\'s full path in quotes, one a line, as Explorer\'s Copy as path', () => {
  assert.equal(files.pathsText('C:\\Users\\me', ['a b.txt']), '"C:\\Users\\me\\a b.txt"');
  assert.equal(files.pathsText('D:\\', ['x', 'y']), '"D:\\x"\n"D:\\y"');
});

test('typeTo: the letters typed go to the next name starting with them, as Explorer', () => {
  const names = ['Apple', 'apricot', 'Banana', 'berry', 'Cherry'];
  assert.equal(files.typeTo(names, null, 'b'), 'Banana', 'no focus: the first from the top, any case');
  assert.equal(files.typeTo(names, 'Banana', 'b'), 'berry', 'one letter again: the next with it');
  assert.equal(files.typeTo(names, 'berry', 'b'), 'Banana', 'wraps round');
  assert.equal(files.typeTo(names, 'Apple', 'apr'), 'apricot', 'more letters: the first name starting with them');
  assert.equal(files.typeTo(names, 'apricot', 'ap'), 'apricot', 'the focus itself still matches more letters');
  assert.equal(files.typeTo(names, 'Apple', 'aa'), 'apricot', 'one letter twice with no "aa" name: steps on like "a" again');
  assert.equal(files.typeTo(names, 'Apple', 'z'), null);
  assert.equal(files.typeTo(names, 'Apple', 'bx'), null);
  assert.equal(files.typeTo([], null, 'a'), null);
});

test('menuItems: an item\'s menu or the empty space\'s, with what can\'t run now disabled', () => {
  const acts = m => m.filter(Boolean).map(([act, , , , off]) => act + (off ? '-' : ''));
  const file = { name: 'a.txt' }, dir = { name: 'p', dir: true };
  assert.deepEqual(acts(files.menuItems([file], {})), ['open', 'download', 'cut', 'copy', 'copypath', 'pasteinto-', 'rename', 'delete']);
  assert.deepEqual(acts(files.menuItems([dir], { clip: true })), ['open', 'download', 'cut', 'copy', 'copypath', 'pasteinto', 'rename', 'delete']);
  assert.deepEqual(acts(files.menuItems([file, dir], { clip: true })), ['open-', 'download', 'cut', 'copy', 'copypath', 'pasteinto-', 'rename-', 'delete']);
  assert.deepEqual(acts(files.menuItems([], {})), ['paste-', 'newfolder', 'upload-', 'refresh']);
  assert.deepEqual(acts(files.menuItems([], { clip: true, upload: true })), ['paste', 'newfolder', 'upload', 'refresh']);
  assert.equal(files.menuItems([], {}).filter(x => !x).length, 1, 'one line before Refresh');
});

test('deletePaths: to the Recycle Bin; when it fails, asks and deletes what is left for good; Shift+Del for good at once', async () => {
  const sent = [], post = fail => async body => { sent.push(body); if (fail && !body.permanent) throw Object.assign(new Error('RecycleFailed'), { status: 500, body: { done: 1 } }); return { done: body.paths.length }; };
  const paths = ['C:\\x\\a.txt', 'C:\\x\\b', 'C:\\x\\c'];
  assert.equal(await files.deletePaths(paths, post(false), null), "Moved 3 items to the PC's Recycle Bin");
  assert.deepEqual(sent.splice(0), [{ paths, permanent: false }]);
  let asked;
  assert.equal(await files.deletePaths(paths, post(true), async rest => { asked = rest; return true; }), 'Deleted 2 items for good');
  assert.deepEqual(asked, paths.slice(1));
  assert.deepEqual(sent.splice(0), [{ paths, permanent: false }, { paths: paths.slice(1), permanent: true }]); // the recycled first one isn't sent again
  assert.equal(await files.deletePaths(paths, post(true), async () => false), null);
  assert.equal(sent.splice(0).length, 1, 'declined: nothing more sent');
  assert.equal(await files.deletePaths(paths.slice(0, 1), post(false), null, true), 'Deleted "a.txt" for good');
  assert.deepEqual(sent.splice(0), [{ paths: paths.slice(0, 1), permanent: true }]);
  await assert.rejects(files.deletePaths(paths, async () => { throw Object.assign(new Error('FullAccessOff'), { status: 403 }); }, null), /FullAccessOff/);
});

test('placePaths: move or copy through the clash question; a part done is told; other errors pass through', async () => {
  const sent = [], paths = ['C:\\x\\a.txt', 'C:\\x\\b'];
  const post = async (route, body) => {
    sent.push([route, body]);
    if (body.clash === 'ask') throw Object.assign(new Error('Clash'), { status: 409, body: { names: ['a.txt'] } });
    return { done: body.clash === 'skip' ? 1 : 2 };
  };
  assert.equal(await files.placePaths(true, paths, 'C:\\y', post, async names => (assert.deepEqual(names, ['a.txt']), 'both')), 'Moved 2 items');
  assert.deepEqual(sent.splice(0), [['/api/files/move', { paths, dest: 'C:\\y', clash: 'ask' }], ['/api/files/move', { paths, dest: 'C:\\y', clash: 'both' }]]);
  assert.equal(await files.placePaths(false, paths, 'C:\\y', post, async () => 'skip'), 'Copied 1 of 2 items');
  assert.equal(sent.splice(0)[1][0], '/api/files/copy');
  assert.equal(await files.placePaths(false, paths, 'C:\\y', post, async () => null), null);
  const partial = async () => { throw Object.assign(new Error('IntoItself'), { status: 400, body: { error: 'IntoItself', done: 1 } }); };
  assert.equal(await files.placePaths(true, paths, 'C:\\y', partial, null), 'Moved 1 of 2 items: A folder can\'t go into itself');
  await assert.rejects(files.placePaths(true, paths, 'C:\\y', async () => { throw Object.assign(new Error('BadPath'), { status: 400, body: { error: 'BadPath' } }); }, null), /BadPath/);
});

test('itemsText, errText, nameList, newFolderName: the actions\' words', () => {
  assert.deepEqual([files.itemsText(['C:\\x\\a.txt']), files.itemsText(['a', 'b'])], ['"a.txt"', '2 items']);
  assert.equal(files.errText({ message: 'Exists' }), 'There is already an item with that name');
  assert.equal(files.errText({ message: 'Access to the path is denied.' }), 'Access to the path is denied.');
  assert.equal(files.nameList(['a', 'b']), 'a, b');
  assert.equal(files.nameList(['1', '2', '3', '4', '5', '6', '7']), '1, 2, 3, 4, 5 and 2 more');
  assert.deepEqual([files.newFolderName(['a']), files.newFolderName(['new folder', 'New folder (2)'])], ['New folder', 'New folder (3)']);
});

test('selNote: how many are chosen and their files\' size; folders add no size; none is empty', () => {
  const { selNote } = files;
  assert.equal(selNote([]), '');
  assert.equal(selNote([{ name: 'a', size: 1024 }, { name: 'b', size: 512 }, { name: 'd', dir: true }]), '3 selected · 1.5 KB');
  assert.equal(selNote([{ name: 'd', dir: true }]), '1 selected');
});

test('fill: arrays of children are spread like h() does, never printed (the sidebar showed "[object HTMLButtonElement],...")', () => {
  const el = { replaceChildren(...kids) { this.kids = kids; } };
  files.fill(el, 'a', ['b', ['c', null]], false, null);
  assert.deepEqual(el.kids, ['a', 'b', 'c']);
  // the DOM's replaceChildren prints arrays, so files.js fills every element through fill()
  assert.equal(js.match(/\.replaceChildren\(/g).length, 1, 'only fill() calls replaceChildren');
});

test('downloadPath: one file is a download; a folder or several items one zip, named for the folder', () => {
  const { downloadPath } = files, dir = 'C:\\Users\\x';
  assert.equal(downloadPath(dir, [{ name: 'a b.txt' }]), '/api/files/download?path=' + encodeURIComponent('C:\\Users\\x\\a b.txt'));
  assert.equal(downloadPath(dir, [{ name: 'p', dir: true }]),
    '/api/files/zip?paths=' + encodeURIComponent('C:\\Users\\x\\p') + '&name=p');
  assert.equal(downloadPath(dir, [{ name: 'a.txt' }, { name: 'p', dir: true }]),
    '/api/files/zip?paths=' + encodeURIComponent('C:\\Users\\x\\a.txt|C:\\Users\\x\\p') + '&name=x');
  assert.match(downloadPath('C:\\', [{ name: 'a' }, { name: 'b' }]), /&name=C$/); // a drive's root: its letter
});

test('#view-files has the strip, the toolbar, the sidebar, the main area and the status bar, and loads files.js', () => {
  const v = view();
  assert.match(html, /<section class="view immersive" id="view-files">/);
  for (const a of ['data-back', 'data-act="places"', 'data-act="back"', 'data-act="fwd"', 'data-act="up"', 'data-act="refresh"',
    'class="crumbs"', 'class="search"', 'data-v="details"', 'data-v="list"', 'data-v="thumbs"', 'class="side"', 'class="main"', 'class="status"'])
    assert.ok(v.includes(a), a);
  assert.match(html, /<script type="module" src="js\/files\.js"><\/script>/);
});

test('the List and Thumbnails buttons are on, each with its view; menus and dialogs stay inside #view-files', () => {
  for (const v of ['details', 'list', 'thumbs']) assert.match(view(), new RegExp(`<button data-v="${v}"(?![^>]*disabled)[^>]*>`), v);
  assert.match(js, /const VIEWS = \{ details: drawDetails, list: drawList, thumbs: drawThumbs \}/);
  assert.doesNotMatch(js, /document\.body\.append/);
});

test('the menu is placed in #view-files, not the viewport', () => {
  const rule = sel => css.match(new RegExp(sel.replace(/[.*]/g, '\\$&') + ' \\{([^}]*)\\}'))?.[1] || '';
  assert.match(rule('#view-files .menu'), /position: absolute/); // the view slides in with a transform: fixed would be off
  assert.match(js, /view\.append\(menu\)/);
});

test('the clash question is a dialog inside #view-files', () => {
  const rule = sel => css.match(new RegExp(sel.replace(/[.*]/g, '\\$&') + ' \\{([^}]*)\\}'))?.[1] || '';
  assert.match(rule('#view-files .ask'), /position: absolute/);
});

test('the toolbar shows New folder and Upload; Upload is an action', () => {
  assert.match(view(), /<button [^>]*data-act="newfolder"(?![^>]*hidden)[^>]*>/);
  assert.match(view(), /<button [^>]*data-act="upload"(?![^>]*hidden)[^>]*>/);
  assert.match(js, /\n {4}upload: /); // an ACTS entry: the button, the menu's "Upload files…" (menuItems' upload) and keys reach it
});

test('opener: pictures preview, text and code (and no extension) edit, folders open, anything else downloads', () => {
  const { opener } = files;
  assert.equal(opener({ name: 'a', dir: true }), 'folder');
  for (const n of ['a.PNG', 'b.jpg', 'c.webp', 'd.svg']) assert.equal(opener({ name: n }), 'image', n);
  for (const n of ['a.txt', 'b.MD', 'c.js', 'd.json', 'e.log', 'f.csv', 'README', '.gitignore']) assert.equal(opener({ name: n }), 'text', n);
  for (const n of ['a.pdf', 'b.zip', 'c.exe', 'd.docx', 'e.mp4']) assert.equal(opener({ name: n }), 'download', n);
});

test('uploadPath: the chunk route with every field encoded', () => {
  const { uploadPath } = files;
  assert.equal(uploadPath('C:\\My files', 'a & b#1.txt', 8388608, 9000000, 'both'),
    '/api/files/upload?dir=C%3A%5CMy%20files&name=a%20%26%20b%231.txt&offset=8388608&total=9000000&clash=both');
  assert.match(uploadPath('C:\\', 'x', 0, 0), /&offset=0&total=0&clash=ask$/);
});

test('saveText: saves; on 409 Stale Overwrite resends with the mtime on disk, Reload says reload, dismissed sends nothing', async () => {
  const { saveText } = files;
  const stale = Object.assign(new Error('Stale'), { status: 409, body: { error: 'Stale', mtime: 7 } });
  let sent = [];
  const post = b => { sent.push(b); if (b.mtime === 5) throw stale; return { mtime: 9 }; };
  assert.deepEqual(await saveText('C:\\a.txt', 'hi', 3, post, async () => 'overwrite'), { mtime: 9 }); // not stale: no question
  assert.deepEqual(sent, [{ path: 'C:\\a.txt', text: 'hi', mtime: 3 }]);
  sent = [];
  assert.deepEqual(await saveText('C:\\a.txt', 'hi', 5, post, async () => 'overwrite'), { mtime: 9 });
  assert.deepEqual(sent.map(b => b.mtime), [5, 7]);
  sent = [];
  assert.equal(await saveText('C:\\a.txt', 'hi', 5, post, async () => 'reload'), 'reload');
  assert.equal(await saveText('C:\\a.txt', 'hi', 5, post, async () => null), null);
  assert.deepEqual(sent.map(b => b.mtime), [5, 5]);
  const other = Object.assign(new Error('BadPath'), { status: 400 });
  await assert.rejects(saveText('x', '', 1, () => { throw other; }, async () => 'overwrite'), other);
});

test('api.js exports call: a raw body with an AbortSignal and the lock token, its errors as the other requests\'', () => {
  assert.match(read('../js/api.js'), /\nexport async function call\(path, init\)/);
});

test('the breadcrumb keeps its end in view when it is too narrow (it clipped the current folder)', () => {
  const rule = sel => css.match(new RegExp(sel.replace(/[.*]/g, '\\$&') + ' \\{([^}]*)\\}'))?.[1] || '';
  assert.match(rule('#view-files .crumbs'), /justify-content: flex-end/); // too long: the start overflows, the end shows
  assert.match(rule('#view-files .crumbs::after'), /flex: 1/); // short: the crumbs still sit at the start
});

test('the drawer and the Files tab open the explorer', () => {
  const drawer = html.slice(html.indexOf('id="drawer"'), html.indexOf('id="viewer"'));
  assert.match(drawer, /<button class="drawer-item" data-files>/);
  assert.match(read('../js/main.js'), /const IMMERSIVE = \[[^\]]*'files'/);
  assert.match(read('../js/tools.js'), /name === 'files'/);
});

test('every icon the explorer uses is in the sprite', () => {
  const sprite = new Set([...html.matchAll(/<symbol id="i-([\w-]+)"/g)].map(m => m[1]));
  const used = [...view().matchAll(/href="#i-([\w-]+)"/g), ...js.matchAll(/icon\('([\w-]+)'/g), ...js.matchAll(/\['([\w-]+)', 'fi-/g)].map(m => m[1]);
  assert.ok(used.length > 10, String(used.length));
  for (const name of used) assert.ok(sprite.has(name), name);
});

test("the explorer's CSS is all under #view-files (its class names are the shell's too: .seg, .btn, .list, .crumbs, .menu, .row)", () => {
  const s = css.indexOf('/* ===== explorer (files.js)'), e = css.indexOf('/* ===== /explorer');
  assert.ok(s > 0 && e > s, 'the explorer block');
  const block = css.slice(s, e).replace(/\/\*[\s\S]*?\*\//g, '');
  let rules = 0;
  for (const m of block.matchAll(/([^{};]+)\{/g)) {
    const prelude = m[1].trim();
    if (prelude.startsWith('@')) continue;
    for (const sel of prelude.split(',')) { rules++; assert.match(sel.trim(), /^#view-files\b/, sel.trim()); }
  }
  assert.ok(rules > 40, String(rules));
});

test('onPcSwitch: another PC aborts every upload and drops the folder, the selection and the clip', () => {
  const ctls = [new AbortController(), new AbortController()];
  const state = { dir: 'C:\\x', transfers: new Set(ctls), sel: new Set(['a']), anchor: 'a', focus: 'a', clip: { cut: true, paths: ['C:\\x\\a'] }, sort: { key: 'size', dir: -1 } };
  files.onPcSwitch(state);
  assert.ok(ctls.every(c => c.signal.aborted));
  assert.equal(state.transfers.size, 0);
  assert.deepEqual([state.dir, state.sel.size, state.anchor, state.focus, state.clip], [null, 0, null, null, null]);
  assert.deepEqual(state.sort, { key: 'size', dir: -1 }); // this device's choice stays
  assert.match(js, /addEventListener\('ao:pc', \(\) => \{\s*onPcSwitch\(state\)/);
});

test('single: a save while one runs is dropped (a double Ctrl+S met its own save as Stale); busy around each run', async () => {
  let release, runs = 0;
  const busy = [];
  const save = files.single(() => { runs++; return new Promise(r => { release = r; }); }, b => busy.push(b));
  const first = save(), second = save();
  assert.equal(runs, 1);
  assert.equal(await second, undefined);
  release('done');
  assert.equal(await first, 'done');
  save(); release();
  assert.equal(runs, 2);
  assert.deepEqual(busy, [true, false, true]);
  assert.match(js, /const save = single\(/); // the editor's Save and Ctrl+S both go through it
});

test('prune: a search keeps only the shown items chosen; a hidden focus goes, so Enter opens nothing', () => {
  const s = files.prune({ sel: new Set(['a', 'b', 'c']), anchor: 'b', focus: 'c' }, ['a', 'd']);
  assert.deepEqual([[...s.sel], s.anchor, s.focus], [['a'], null, null]);
  assert.deepEqual(files.prune({ sel: new Set(['a']), anchor: 'a', focus: 'a' }, ['a']), { sel: new Set(['a']), anchor: 'a', focus: 'a' });
});

test('sortRows, sortPick: the Sort menu ticks the key and the direction; a pick changes one of them', () => {
  const rows = files.sortRows({ key: 'date', dir: -1 }, false);
  assert.deepEqual(rows.filter(r => r && r[2] === 'check').map(r => r[0]), ['sort:date', 'sort:-1']);
  assert.deepEqual(rows.filter(r => r).map(r => r[1]), ['Name', 'Date modified', 'Type', 'Size', 'Ascending', 'Descending', 'Hidden items']);
  assert.equal(rows.at(-2), 0);
  assert.deepEqual(files.sortRows({ key: 'date', dir: -1 }, true).at(-1), ['hidden', 'Hidden items', 'check', '', false]);
  assert.deepEqual(files.sortPick({ key: 'date', dir: -1 }, 'size'), { key: 'size', dir: -1 });
  assert.deepEqual(files.sortPick({ key: 'date', dir: -1 }, '1'), { key: 'date', dir: 1 });
  assert.match(view(), /<button [^>]*data-act="sort"[^>]*><svg class="ic"><use href="#i-sort"\/>/);
});

test('errText: the upload\'s and the editor\'s codes said plainly', () => {
  for (const code of ['Offset', 'BadName', 'FullAccessOff', 'Stale']) assert.notEqual(files.errText({ message: code }), code, code);
  assert.equal(files.errText({ message: 'HTTP 413', status: 413 }), 'That piece was too big');
});

test('droppedFiles: files only; a folder is skipped and counted (getAsFile is called per file, in the drop)', () => {
  const file = name => ({ kind: 'file', webkitGetAsEntry: () => ({ isDirectory: false }), getAsFile: () => ({ name }) });
  const folder = { kind: 'file', webkitGetAsEntry: () => ({ isDirectory: true }), getAsFile: () => ({ name: 'dir' }) };
  const text = { kind: 'string', getAsFile: () => null };
  assert.deepEqual(files.droppedFiles([file('a'), folder, text, file('b')]), { files: [{ name: 'a' }, { name: 'b' }], folders: 1 });
  assert.deepEqual(files.droppedFiles([{ kind: 'file', getAsFile: () => ({ name: 'c' }) }]), { files: [{ name: 'c' }], folders: 0 }); // no entry API
});

test('Task 5: the Files pane has one Open explorer button and no PC list; #codefiles stays', () => {
  const pane = html.slice(html.indexOf('id="pane-files"'), html.indexOf('id="pane-browser"'));
  assert.equal((pane.match(/data-files/g) || []).length, 1);
  assert.match(pane, /Open explorer/);
  assert.match(pane, /id="codefiles"/);
  for (const id of ['pcfiles', 'pcroots', 'pccrumbs', 'pclist']) assert.ok(!html.includes(`id="${id}"`), id);
  assert.ok(!read('../js/code.js').includes('pcfiles'));
});

test('the drop overlay sits on the body, not the scrolling list', () => {
  assert.match(css, /#view-files \.body:has\(> \.main\.dropping\)::after \{[^}]*pointer-events: none/);
  assert.ok(!css.includes('.main.dropping::after'));
});

test('sendFile: registers its controller while running (so onPcSwitch aborts it) and stops when the PC changed', async () => {
  const state = { transfers: new Set() }, ctl = new AbortController(), calls = [];
  let release, gen = 0;
  const gate = new Promise(r => { release = r; });
  const call = async (path, init) => { calls.push(path); if (calls.length === 1) { assert.ok(state.transfers.has(ctl)); await gate; } return {}; };
  const file = { size: 20 << 20, slice: () => 'x', name: 'a.bin' };
  const run = files.sendFile({ file, dir: 'D', ctl, transfers: state.transfers, call, alive: () => gen === 0, clashAsk: async () => 'ask', onChunk: () => {} });
  await Promise.resolve();
  assert.ok(state.transfers.has(ctl)); // mid-flight
  files.onPcSwitch(state); gen++;
  assert.ok(ctl.signal.aborted);
  release();
  assert.equal(await run, 'stopped'); // the second chunk never went out
  assert.equal(calls.length, 1);
  assert.equal(state.transfers.size, 0);
  const t2 = new Set(), again = await files.sendFile({ file, dir: 'D', ctl: new AbortController(), transfers: t2, call, alive: () => false, clashAsk: async () => 'ask', onChunk: () => {} });
  assert.equal(again, 'stopped'); assert.equal(t2.size, 0);
});

test('css: a plain chat\'s Files pane still shows its Open explorer button', () => {
  const rule = css.split('\n').find(l => l.includes('#ws[data-kind="chat"] #pane-files .vbody >'));
  assert.match(rule, /:not\(\[data-files\]\)/);
  assert.doesNotMatch(rule, /#wsnofolder|#pcfiles/);
});

test('files.js: edit() and the image preview bail when the PC changed meanwhile', () => {
  assert.match(js, /async function edit\(item\) \{\s*const g = pcGen;/);
  assert.match(js, /if \(g !== pcGen\) return;/);
});

test('listUrl: the folder, plus &hidden=1 only while Hidden items is on', () => {
  assert.equal(files.listUrl('C:\\a b', false), '/api/files/list?dir=C%3A%5Ca%20b');
  assert.equal(files.listUrl('C:\\a b', true), '/api/files/list?dir=C%3A%5Ca%20b&hidden=1');
});

test('showHidden is saved with the view preferences and restored', () => {
  const store = new Map(), st = { getItem: k => store.get(k) ?? null, setItem: (k, v) => store.set(k, String(v)) };
  assert.equal(files.readShowHidden(st), false);
  files.saveShowHidden(st, true);
  assert.equal(files.readShowHidden(st), true);
  files.saveShowHidden(st, false);
  assert.equal(files.readShowHidden(st), false);
  assert.match(js, /saveShowHidden\(localStorage, state\.showHidden\)/);
  assert.match(js, /readShowHidden\(localStorage\)/);
  assert.match(css, /#view-files \.ghost \{[^}]*opacity: \.5/);
});

test('opener: the text types the owner listed open in the editor, pictures in the preview', () => {
  for (const ext of 'md txt ini html json log csv xml yml cfg conf toml ps1 bat css js'.split(' ')) assert.equal(files.opener({ name: 'x.' + ext }), 'text', ext);
  assert.equal(files.opener({ name: 'x.PNG' }), 'image');
  assert.equal(files.opener({ name: 'x.zip' }), 'download');
});

test('doubleTap: a second tap on the same item within 350 ms opens it; a slow or other one only starts a new pair', () => {
  const a = files.doubleTap(null, 'a', 1000);
  assert.equal(a.open, false);
  assert.equal(files.doubleTap(a.next, 'a', 1300).open, true);
  assert.equal(files.doubleTap(a.next, 'a', 1400).open, false);
  assert.equal(files.doubleTap(a.next, 'b', 1100).open, false);
  assert.equal(files.doubleTap(files.doubleTap(a.next, 'a', 1100).next, 'a', 1150).open, false, 'a pair used up starts afresh');
});

test('thumbSize: clamped to 80..260, kept with the view preferences', () => {
  assert.equal(files.clampThumb(10), 80);
  assert.equal(files.clampThumb(999), 260);
  assert.equal(files.clampThumb('150'), 150);
  assert.equal(files.clampThumb('junk'), 132);
  const store = new Map(), st = { getItem: k => store.get(k) ?? null, setItem: (k, v) => store.set(k, String(v)) };
  assert.equal(files.readThumb(st), 132);
  files.saveThumb(st, 500);
  assert.equal(files.readThumb(st), 260);
});

test('the explorer toolbar has the thumbnail size slider and its own Hidden items button', () => {
  assert.match(view(), /type="range"[^>]*data-thumb/);
  assert.match(view(), /data-act="hidden"/);
});
