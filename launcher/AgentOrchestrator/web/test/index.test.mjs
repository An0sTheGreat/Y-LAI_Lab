import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const html = readFileSync(new URL('../index.html', import.meta.url), 'utf8');
const section = id => { const s = html.indexOf(`id="${id}"`), e = html.indexOf('<section', s); return html.slice(s, e < 0 ? undefined : e); };

// chat.js looks these up inside the open view (drawState, drawContext): both screens need them.
for (const id of ['view-chat', 'view-code'])
  test(`#${id} has the stop button, the context ring and the queue chip chat.js looks up`, () => {
    const v = section(id);
    assert.match(v, /<button[^>]*\bdata-stop\b/);
    assert.match(v, /class="[^"]*\bctxring\b/);
    assert.match(v, /class="[^"]*\bqueue\b/);
  });

test('#view-chat has the suggestion chip chat.js draws, hidden until a suggestion comes', () => {
  assert.match(section('view-chat'), /<button class="suggest hidden" data-suggest>/);
});

test('#sheet-strata has the Vision and Projection switches and the Start button strata.js wires', () => {
  const s = html.slice(html.indexOf('id="sheet-strata"'), html.indexOf('id="sheet-confirm"'));
  for (const id of ['stratavision', 'strataprojection', 'stratacontext', 'stratago', 'stratapreset', 'stratadel', 'strataengine', 'stratasave']) assert.match(s, new RegExp(`id="${id}"`));
});

test('#sheet-basalt has the Model picker and the Start button basalt.js wires', () => {
  const s = html.slice(html.indexOf('id="sheet-basalt"'), html.indexOf('id="sheet-confirm"'));
  for (const id of ['sheet-basalt', 'basaltmodel', 'basaltgo', 'basaltpreset', 'basaltdel', 'basaltengine', 'basaltsave']) assert.match(s, new RegExp(`id="${id}"`));
});

test("the panel, top to bottom, as the desktop sidebar: PC switcher, New, Search, the folding sections, Archived, then the foot", () => {
  const drawer = html.slice(html.indexOf('id="drawer"'), html.indexOf('id="viewer"'));
  const order = ['data-disclose="pcList"', 'data-nav', 'id="pcList"', 'data-newchat', 'data-sheet="sheet-search"',
    'data-sec="model"', 'data-open="view-models"', 'data-open="view-remoteapi"', 'id="unloadall"', 'id="strata"', 'id="basalt"',
    'data-sec="creator"', 'data-open="view-images"',
    'data-sec="lab"', 'data-open="view-skills"', 'data-open="view-memory"', 'data-open="view-knowledge"', 'data-open="view-system"',
    'data-sec="chat"', 'id="chatlist"', 'data-sec="code"', 'data-newcode', 'id="codelist"', 'data-sec="projects"', 'id="projectchats"',
    'data-disclose="archived"', 'id="archived"', 'class="drawer-foot"', 'id="meAvatar"', 'id="meName"', 'id="meTokens"', 'data-open="view-settings"'];
  const at = order.map(s => drawer.indexOf(s));
  order.forEach((s, i) => assert.ok(at[i] > (at[i - 1] ?? -1), s));
  assert.doesNotMatch(html, /data-seg="kind"|<span>Chats<\/span>/); // the Chats page (19 screens now), its tab and its filter are gone
  assert.match(html, /<section class="view immersive on fresh" id="view-chat">/); // the app opens to a new chat
});

test("the drawer's Memory comes right above Knowledge, and opens #view-memory", () => {
  const drawer = html.slice(html.indexOf('id="drawer"'), html.indexOf('class="drawer-foot"'));
  const m = drawer.indexOf('data-open="view-memory"'), k = drawer.indexOf('data-open="view-knowledge"');
  assert.ok(m > 0 && m < k && !drawer.slice(m + 1, k).includes('data-open='));
  assert.match(html, /<section class="view spage" id="view-memory">/);
});

test("a regular chat's header has the Browser button just left of the thinking toggle, and the Browser screen hosts the pane", () => {
  const head = section('view-chat'), b = head.indexOf('data-go="browser"'), t = head.indexOf('data-thinking');
  assert.ok(b > 0 && b < t && (head.slice(b, t).match(/<button/g) || []).length === 1);
  assert.match(html, /<section class="view immersive" id="view-browser">[\s\S]*id="browserhost"/);
  assert.match(section('view-code'), /id="pane-browser">\s*<div class="vbody nopad" id="browserbody">/);
});

test("every screen's header starts with the Show the sidebar button, and the sidebar's header has the one that collapses it", () => {
  const views = html.match(/<section class="view[^"]*" id="view-[^"]+"/g);
  assert.equal(views.length, 19);
  for (const v of views) {
    const id = v.match(/id="([^"]+)"/)[1], s = section(id);
    assert.match(s, /<header class="vhead">\s*<button class="iconbtn navshow" data-nav aria-label="Show the sidebar"><svg class="ic"><use href="#i-sidebar"\/>/, id);
  }
  const top = html.slice(html.indexOf('class="drawer-top"'), html.indexOf('class="drawer-body"'));
  assert.match(top, /<button class="iconbtn sm navhide" data-nav aria-label="Collapse the sidebar">/);
  assert.match(html, /<symbol id="i-sidebar" viewBox="0 0 24 24">/);
});

test('Chat and Code have no segment bar; their menus open Files, Browser and Terminal (Run only in Code) in the workspace', () => {
  for (const id of ['view-chat', 'view-code']) {
    assert.doesNotMatch(section(id), /class="segbar"/, id);
    assert.match(section(id), /<button class="iconbtn wsbtn" data-ws /, id);
  }
  const menu = id => html.slice(html.indexOf(`id="${id}"`), html.indexOf('class="sheet"', html.indexOf(`id="${id}"`)));
  const tabs = id => [...menu(id).matchAll(/data-wsopen="(\w+)"/g)].map(m => m[1]);
  assert.deepEqual(tabs('sheet-chatmenu'), ['files', 'browser', 'terminal']);
  assert.deepEqual(tabs('sheet-project'), ['files', 'browser', 'terminal', 'run']);
  const ws = section('view-code').slice(section('view-code').indexOf('id="ws"'));
  for (const p of ['pane-files', 'pane-browser', 'pane-terminal', 'pane-run']) assert.match(ws, new RegExp(`id="${p}"`));
  assert.match(ws.slice(ws.indexOf('id="pane-terminal"')), /^[^]*?id="termcard"/);
  assert.match(html, /<div class="sheet" id="sheet-ws"/);
});

test('the attach sheet has Camera beside Photos: a file input that opens the camera (falls back to a file picker on a computer)', () => {
  assert.match(html, /<button class="chip" data-camera>/);
  // a phone: a camera button left of the mic and send, and none in the sheet; a pinned screen: the sheet's only
  assert.match(html, /<button class="cam" data-camera aria-label="Take a picture"><svg class="ic"><use href="#i-camera"\/><\/svg><\/button>\s*<button class="mic" data-mic/);
  const css = readFileSync(new URL('../styles.css', import.meta.url), 'utf8');
  assert.match(css, /body\.pinned \.sendrow \.cam, body:not\(\.pinned\) #sheet-tools \[data-camera\] \{ display: none; \}/);
  assert.match(html, /<input type="file" id="camerainput" accept="image\/\*" capture="environment" hidden>/);
  assert.match(html, /<symbol id="i-camera"/);
  const composer = readFileSync(new URL('../js/composer.js', import.meta.url), 'utf8');
  assert.match(composer, /document\.querySelectorAll\('\[data-camera\]'\)\.forEach\(b => b\.addEventListener\('click'/);
  assert.match(composer, /camera\.addEventListener\('change', \(\) => \{ upload\(\[\.\.\.camera\.files\]\)/);
});

test('the PC switcher redraws on every hello: after a switch the new PC is ticked and the first one can be picked again', () => {
  assert.match(readFileSync(new URL('../js/pcs.js', import.meta.url), 'utf8'), /document\.addEventListener\('ao:hello', draw\);/);
});
