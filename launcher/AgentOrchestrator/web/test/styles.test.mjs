import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const css = readFileSync(new URL('../styles.css', import.meta.url), 'utf8').replace(/\r\n/g, '\n');
const rule = sel => { const at = css.indexOf('\n' + sel + ' {'); return at < 0 ? '' : css.slice(at + 1, css.indexOf('}', at)); };

test('Geist and Geist Mono are the fonts, from the woff2 files', () => {
  assert.match(css, /font-family: Geist; src: url\(assets\/fonts\/Geist-Variable\.woff2\)/);
  assert.match(css, /font-family: 'Geist Mono'; src: url\(assets\/fonts\/GeistMono-Variable\.woff2\)/);
  assert.match(css, /--font: Geist,/);
  assert.match(css, /--mono: "Geist Mono",/);
  assert.doesNotMatch(css, /Inter|JetBrains/);
});

test('scroll bars are shown, themed and arrowless; Chromium gets no standard scrollbar-width/color (those draw arrows)', () => {
  assert.match(css, /^::-webkit-scrollbar \{ width: 8px; height: 8px; \}/m);
  assert.match(css, /^::-webkit-scrollbar-thumb \{ background: #4a4a4a;/m);
  assert.match(css, /^::-webkit-scrollbar-button \{ display: none; \}/m);
  assert.doesNotMatch(css, /::-webkit-scrollbar[^{]*\{ width: 0/);
  // scrollbar-width other than none, and scrollbar-color, only inside the non-webkit fallback
  const outside = css.replace(/\/\*[\s\S]*?\*\//g, '').replace(/@supports not selector\(::-webkit-scrollbar\) \{[^\n]*\n/, '');
  assert.doesNotMatch(outside, /scrollbar-color|scrollbar-width: (?!none)/);
});

test('no line above the message box', () => {
  assert.ok(rule('.composer'), 'the .composer rule');
  assert.doesNotMatch(css, /\.composer[^{]*\{[^}]*border-top/);
});

test('View thinking is the icon on a phone and a labelled switch on large screens, driven by aria-pressed', () => {
  assert.match(css, /\.thinktoggle > :is\(\.tt-cap, \.tt-sw, \.tt-txt\) \{ display: none; \}/);
  const big = css.slice(css.indexOf('/* View thinking'));
  assert.match(big, /@media \(min-width: 768px\) and \(min-height: 561px\)/);
  assert.match(big, /\.thinktoggle\[aria-pressed="true"\] > \.tt-sw \{ background: var\(--accent\); \}/);
});

test('switches are the iOS switch with the liquid flip on .moved', () => {
  assert.match(rule('.switch'), /width: 51px; height: 31px;/);
  assert.match(css, /\.switch\.moved\.on::after \{ animation: dropOn \.26s linear/);
  assert.match(css, /\.switch\.moved:not\(\.on\)::after \{ animation: dropOff \.26s linear/);
  assert.match(css, /@keyframes dropOn \{/);
  assert.match(css, /@keyframes dropOff \{/);
});

test('the pinned sidebar is 216 px, slides away on body.navhidden, and its header ends on the screens\' header line', () => {
  assert.match(css, /body\.pinned \.drawer \{ width: 216px;/);
  assert.match(css, /body\.pinned \.shell > [^{]+\{ margin-left: 216px; \}/);
  assert.match(css, /body\.pinned\.navhidden \.drawer \{ transform: translateX\(-101%\); \}/);
  assert.match(css, /body\.pinned\.navslide \.drawer \{ transition: transform \.4s var\(--ios\); \}/);
  assert.match(css, /body\.pinned \{ --head: 61px;/);
  assert.match(css, /body\.pinned \.drawer-top \{ height: calc\(var\(--top\) \+ var\(--head\)\);/);
  assert.match(css, /body\.pinned \.vhead \{ height: var\(--head\); min-height: var\(--head\); max-height: var\(--head\);/);
  assert.match(css, /body\.pinned #view-code \.vhead \{ flex-wrap: nowrap; \}/);
});

test('a new chat on a large screen centres the heading and the box; phones keep the box at the bottom', () => {
  assert.match(css, /^#view-chat > \.hero \{ display: none; \}/m);
  // only in landscape: an iPad or a tall window in portrait keeps the box at the bottom
  assert.match(css, /^@media \(orientation: landscape\) \{\n  body\.pinned #view-chat\.fresh\.on \{ grid-template-rows: auto minmax\(0, 1fr\) auto minmax\(0, 1fr\); \}\n  body\.pinned #view-chat\.fresh > \.msgs \{ display: none; \}\n  body\.pinned #view-chat\.fresh > \.hero \{ display: block;/m);
  assert.doesNotMatch(css, /^body\.pinned #view-chat\.fresh/m);
  // a new chat only: an opened chat never flashes the heading while its messages load, nor hides "not on this PC"
  assert.match(readFileSync(new URL('../js/chat.js', import.meta.url), 'utf8'), /view\.classList\.toggle\('fresh', !id && !msgs\.childElementCount\)/);
  assert.match(readFileSync(new URL('../index.html', import.meta.url), 'utf8'), /<h1>Start a conversation<\/h1>/);
});

test('every dropdown is themed: dark native lists, and a base look for a select no other rule styles', () => {
  assert.match(rule(':root'), /color-scheme: dark;/);
  assert.match(rule('select'), /background: var\(--field\); border: 1px solid var\(--border\); border-radius: var\(--r-ctl\);/);
  assert.match(rule('select'), /color: var\(--text\);/);
  assert.match(rule('option'), /background: var\(--card\); color: var\(--text\);/);
});

test('an attached picture shows as a thumbnail, and the row lines up with the box on a large screen', () => {
  const js = readFileSync(new URL('../js/composer.js', import.meta.url), 'utf8');
  assert.match(js, /url: f\.type\?\.startsWith\('image\/'\) \? URL\.createObjectURL\(f\) : null/);
  assert.match(js, /h\('span', \{ class: 'thumb' \+ \(p\.path \? '' : ' busy'\), title: p\.name \}, h\('img', \{ src: p\.url, alt: p\.name \}\)/);
  assert.match(js, /const drop = list => list\.forEach\(p => p\.url && URL\.revokeObjectURL\(p\.url\)\);/);
  assert.match(rule('.attachrow .thumb'), /width: 56px; height: 56px;/);
  assert.match(css, /#view-chat \.composer :is\(\.inputwrap, \.todo, \.attachrow, \.queue\) \{ max-width: 780px;/);
  assert.match(css, /body\.landscape #view-chat \.composer :is\(\.attachrow, \.queue\) \{ max-width: 720px; margin-left: auto; margin-right: auto; \}/);
});

test('the box: one line of controls on a pinned screen; on a phone the camera, mic and send beside the text, Research in the sheet', () => {
  assert.match(css, /\.composer:not\(\.collapsed\) \.inputwrap \{ display: flex; flex-wrap: wrap;/);
  assert.match(css, /\.composer:not\(\.collapsed\) :is\(\.chips, \.sendrow\) \{ display: contents; \}/);
  assert.match(css, /\.composer:not\(\.collapsed\) \.inputwrap::after \{ content: ''; order: 2; flex-basis: 100%; \}/);
  assert.match(css, /body\.pinned \.composer:not\(\.collapsed\) \.inputwrap > textarea \{ flex-basis: 100%; \}/);
  assert.match(css, /body\.pinned \.composer:not\(\.collapsed\) \.sendrow > :not\(#effortchip\) \{ order: 4;/);
  assert.match(css, /body:not\(\.pinned\) #researchchip \{ display: none; \}/);
  assert.match(css, /body:not\(\.pinned\) \.composer:not\(\.collapsed\) \.inputwrap > textarea:placeholder-shown \{ max-height: 23px; padding-bottom: 0; \}/);
});

test('the PC switcher is the name with its chevron; each PC in the list has a pencil to rename it', () => {
  assert.match(rule('.pcrow'), /display: flex;/);
  assert.match(rule('.pc-rename'), /border: 1px solid var\(--accent\);/);
});

test('Model Settings: the settings grid gets its columns from 768 px (one column on a phone)', () => {
  // each "min-width: 768px" block, to its closing brace
  const blocks = [...css.matchAll(/@media \(min-width: 768px\)[^{]*\{/g)].map(m => {
    let i = m.index + m[0].length, depth = 1;
    while (depth && i < css.length) depth += css[i] === '{' ? 1 : css[i] === '}' ? -1 : 0, i++;
    return css.slice(m.index, i);
  });
  assert.ok(blocks.some(b => /\.ms-grid \{ grid-template-columns: repeat\(3,/.test(b)));
  assert.match(rule('.ms-grid'), /grid-template-columns: minmax\(0, 1fr\)/);
});
