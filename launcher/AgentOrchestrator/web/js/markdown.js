// Markdown for replies. parseMarkdown is pure (Node tests it); renderMarkdown builds elements and text nodes only.
// Blocks: heading {level, runs}, paragraph {runs}, list {ordered, items: runs[]}, code {lang, text}, table {head, rows}, quote {runs}.
// Runs: {t: text|bold|italic|code|link|image, text, href?, alt?, path?, runs?}; links are http/https only, anything else stays plain
// text, and a bare http/https address is a link too; bold or italic holding a link keeps its inside as runs (**[name](url) — $9**);
// images only a picture file's path on the PC (localPicture).
import { h, icon } from './h.js';

// `_` emphasis only at word edges, as CommonMark (my_file_name.py stays text); `*` may sit inside a word.
const INLINE = /(?<img>!\[(?<alt>[^\]]*)\]\(<?(?<src>[^)<>]+?)>?\))|(?<code>`[^`]+`)|(?<bold>\*\*[^*]+\*\*|(?<![\p{L}\p{N}_])__[^_]+__(?![\p{L}\p{N}_]))|(?<italic>\*[^*\s][^*]*\*|(?<![\p{L}\p{N}_])_[^_\s][^_]*_(?![\p{L}\p{N}_]))|(?<link>\[[^\]]+\]\((?<href>https?:\/\/[^\s)]+)\))|(?<url>https?:\/\/[^\s<>()[\]]*[^\s<>()[\].,;:!?'"*_])/u;

// ![alt](src) of a picture file on the PC: file:///C:/a b/x.png or C:\a b\x.png (the desktop's LocalPicture); its path, else null.
// Web addresses never load: a reply shows nothing the PC did not make or keep. The PC serves only its own pictures folders.
export function localPicture(src) {
  let path = String(src || '').trim();
  if (/^file:/i.test(path)) { try { path = decodeURIComponent(path.replace(/^file:\/*/i, '')); } catch { return null; } }
  return /^[A-Za-z]:[\\/]/.test(path) && /\.(png|jpe?g|webp|gif|bmp)$/i.test(path) ? path : null;
}

export function parseInline(s) {
  const runs = [];
  const text = t => {
    if (!t) return;
    const last = runs[runs.length - 1];
    if (last && last.t === 'text') last.text += t; else runs.push({ t: 'text', text: t });
  };
  while (s) {
    const m = INLINE.exec(s);
    if (!m) { text(s); break; }
    text(s.slice(0, m.index));
    const all = m[0], { img, alt, src, code, bold, italic, link, href, url } = m.groups;
    const styled = (t, inner) => { const r = parseInline(inner); runs.push(r.some(x => x.t !== 'text') ? { t, text: inner, runs: r } : { t, text: inner }); };
    if (img) { const path = localPicture(src); if (path) runs.push({ t: 'image', alt, path }); else text(all); }
    else if (code) runs.push({ t: 'code', text: code.slice(1, -1) });
    else if (bold) styled('bold', bold.slice(2, -2));
    else if (italic) styled('italic', italic.slice(1, -1));
    else if (link) runs.push({ t: 'link', text: link.slice(1, link.indexOf('](')), href });
    else if (url) runs.push({ t: 'link', text: url, href: url });
    s = s.slice(m.index + all.length);
  }
  return runs;
}

const cells = line => line.trim().replace(/^\||\|$/g, '').split('|').map(c => parseInline(c.trim()));
const isRule = line => /^\s*\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?\s*$/.test(line);
const BULLET = /^\s*[-*+]\s+(.*)$/, NUMBER = /^\s*\d+[.)]\s+(.*)$/;
const STARTS_BLOCK = /^\s*(```|#{1,3}\s|>)/;

export function parseMarkdown(src) {
  const lines = String(src ?? '').replace(/\r\n?/g, '\n').split('\n');
  const blocks = [];
  let i = 0, m;
  while (i < lines.length) {
    const line = lines[i];
    if (!line.trim()) { i++; continue; }
    if ((m = /^\s*```\s*([\w+-]*)/.exec(line))) {
      const body = [];
      for (i++; i < lines.length && !/^\s*```/.test(lines[i]); i++) body.push(lines[i]);
      i++;
      blocks.push({ type: 'code', lang: m[1], text: body.join('\n') });
    } else if ((m = /^(#{1,3})\s+(.*)$/.exec(line))) {
      blocks.push({ type: 'heading', level: m[1].length, runs: parseInline(m[2].trim()) });
      i++;
    } else if (line.includes('|') && i + 1 < lines.length && isRule(lines[i + 1])) {
      const head = cells(line), rows = [];
      for (i += 2; i < lines.length && lines[i].includes('|') && lines[i].trim(); i++) rows.push(cells(lines[i]));
      blocks.push({ type: 'table', head, rows });
    } else if (/^\s*>/.test(line)) {
      const body = [];
      for (; i < lines.length && /^\s*>/.test(lines[i]); i++) body.push(lines[i].replace(/^\s*>\s?/, ''));
      blocks.push({ type: 'quote', runs: parseInline(body.join(' ')) });
    } else if (BULLET.test(line) || NUMBER.test(line)) {
      const re = BULLET.test(line) ? BULLET : NUMBER, items = [], numbers = [];
      for (; i < lines.length && (m = re.exec(lines[i])); i++) { items.push(parseInline(m[1])); numbers.push(parseInt(lines[i], 10)); }
      // an ordered list keeps its own numbers (a research report's Sources may skip some: 2, 5, 7 match its [2] [5] [7])
      blocks.push({ type: 'list', ordered: re === NUMBER, items, ...(re === NUMBER ? { numbers } : {}) });
    } else {
      const body = [];
      for (; i < lines.length && lines[i].trim() && !STARTS_BLOCK.test(lines[i]) && !BULLET.test(lines[i]) && !NUMBER.test(lines[i]); i++)
        body.push(lines[i].trim());
      const runs = parseInline(body.join(' ')), shown = runs.filter(r => r.t !== 'text' || r.text.trim());
      // two or more pictures and nothing else: side by side, each with its caption
      blocks.push(shown.length > 1 && shown.every(r => r.t === 'image')
        ? { type: 'pictures', items: shown.map(r => ({ path: r.path, alt: r.alt })) }
        : { type: 'paragraph', runs });
    }
  }
  return blocks;
}

const TAG = { bold: 'strong', italic: 'em', code: 'code' };
let picture = null; // renderMarkdown's option while it runs: a local picture's element
const runsTo = runs => runs.map(r =>
  r.t === 'text' ? r.text
  : r.t === 'image' ? (picture ? picture(r.path, r.alt) : r.alt)
  : r.t === 'link' ? h('a', { href: r.href, target: '_blank', rel: 'noopener noreferrer' }, r.text)
  : h(TAG[r.t], null, r.runs ? runsTo(r.runs) : r.text));

// A fenced block: wrapped to the screen's width, with a button that copies just its text.
const codeBlock = b => {
  const btn = h('button', { type: 'button', class: 'copybtn', 'aria-label': 'Copy code', onclick: () =>
    navigator.clipboard.writeText(b.text).then(() => {
      btn.replaceChildren(icon('check', 'ic sm'));
      setTimeout(() => btn.replaceChildren(icon('copy', 'ic sm')), 1400);
    }, () => {}) }, icon('copy', 'ic sm'));
  return h('div', { class: 'codeblock' }, h('pre', { 'data-lang': b.lang || null }, h('code', null, b.text)), btn);
};

// options.picture(path, alt): the element for a reply's local picture (chat.js: the PC's /api/file); without it, its alt text.
export function renderMarkdown(src, options = {}) {
  picture = options.picture || null;
  const frag = document.createDocumentFragment();
  for (const b of parseMarkdown(src)) {
    if (b.type === 'heading') frag.append(h('h' + b.level, null, runsTo(b.runs)));
    else if (b.type === 'paragraph') frag.append(h('p', null, runsTo(b.runs)));
    else if (b.type === 'pictures') frag.append(picture
      ? h('div', { class: 'picrow' }, b.items.map(p => h('figure', null, picture(p.path, p.alt), p.alt ? h('figcaption', null, p.alt) : null)))
      : h('p', null, b.items.map(p => p.alt).join(' ')));
    else if (b.type === 'quote') frag.append(h('blockquote', null, h('p', null, runsTo(b.runs))));
    else if (b.type === 'list') frag.append(h(b.ordered ? 'ol' : 'ul', null, b.items.map((it, k) => h('li', { value: b.numbers?.[k] || null }, runsTo(it)))));
    else if (b.type === 'code') frag.append(codeBlock(b));
    else if (b.type === 'table') frag.append(h('div', { class: 'tablewrap' }, h('table', null,
      h('thead', null, h('tr', null, b.head.map(c => h('th', null, runsTo(c))))),
      h('tbody', null, b.rows.map(r => h('tr', null, r.map(c => h('td', null, runsTo(c)))))))));
  }
  return frag;
}
