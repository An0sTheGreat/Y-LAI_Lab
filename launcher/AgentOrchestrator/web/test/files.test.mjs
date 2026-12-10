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

test('#view-files has the strip, the toolbar, the sidebar, the main area and the status bar, and loads files.js', () => {
  const v = view();
  assert.match(html, /<section class="view immersive" id="view-files">/);
  for (const a of ['data-back', 'data-act="places"', 'data-act="back"', 'data-act="fwd"', 'data-act="up"', 'data-act="refresh"',
    'class="crumbs"', 'class="search"', 'data-v="details"', 'data-v="list"', 'data-v="thumbs"', 'class="side"', 'class="main"', 'class="status"'])
    assert.ok(v.includes(a), a);
  assert.match(html, /<script type="module" src="js\/files\.js"><\/script>/);
});

test('the drawer and the Files tab open the explorer', () => {
  const drawer = html.slice(html.indexOf('id="drawer"'), html.indexOf('id="viewer"'));
  assert.match(drawer, /<button class="drawer-item" data-files>/);
  const pane = html.slice(html.indexOf('id="pane-files"'), html.indexOf('id="pcfiles"'));
  assert.match(pane, /data-files/);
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
