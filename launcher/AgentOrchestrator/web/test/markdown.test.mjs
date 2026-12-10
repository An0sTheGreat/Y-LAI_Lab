import test from 'node:test';
import assert from 'node:assert/strict';
import { parseMarkdown, parseInline } from '../js/markdown.js';

const text = runs => runs.map(r => r.text).join('');

test('heading, paragraph with bold and code, list, fenced code', () => {
  const b = parseMarkdown('# T\n\nA **b** `c`\n\n- x\n- y\n\n```js\nlet a\n```');
  assert.deepEqual(b.map(x => x.type), ['heading', 'paragraph', 'list', 'code']);
  assert.equal(b[0].level, 1);
  assert.equal(text(b[0].runs), 'T');
  assert.deepEqual(b[1].runs, [{ t: 'text', text: 'A ' }, { t: 'bold', text: 'b' }, { t: 'text', text: ' ' }, { t: 'code', text: 'c' }]);
  assert.equal(b[2].ordered, false);
  assert.deepEqual(b[2].items.map(text), ['x', 'y']);
  assert.deepEqual([b[3].lang, b[3].text], ['js', 'let a']);
});

test('table with a header row and two rows', () => {
  const [t] = parseMarkdown('| a | b |\n|---|---|\n| 1 | 2 |\n| 3 | 4 |');
  assert.equal(t.type, 'table');
  assert.deepEqual(t.head.map(text), ['a', 'b']);
  assert.deepEqual(t.rows.map(r => r.map(text)), [['1', '2'], ['3', '4']]);
});

test('numbered list, quote, italic, http link', () => {
  const b = parseMarkdown('1. one\n2. two\n\n> said\n\n*i* [x](https://e.com)');
  assert.deepEqual([b[0].type, b[0].ordered, b[0].items.length], ['list', true, 2]);
  assert.deepEqual([b[1].type, text(b[1].runs)], ['quote', 'said']);
  assert.deepEqual(b[2].runs, [{ t: 'italic', text: 'i' }, { t: 'text', text: ' ' }, { t: 'link', text: 'x', href: 'https://e.com' }]);
});

test('a javascript: link stays plain text', () => {
  const [p] = parseMarkdown('[x](javascript:alert(1))');
  assert.ok(p.runs.every(r => r.t === 'text'));
  assert.equal(text(p.runs), '[x](javascript:alert(1))');
});

test('underscores inside a word are not emphasis; _word_ alone is', () => {
  assert.deepEqual(parseMarkdown('a_b_c')[0].runs, [{ t: 'text', text: 'a_b_c' }]);
  assert.deepEqual(parseMarkdown('my_file_name.py')[0].runs, [{ t: 'text', text: 'my_file_name.py' }]);
  assert.deepEqual(parseMarkdown('AGENT_ORCHESTRATOR_DATA and a__b__c')[0].runs, [{ t: 'text', text: 'AGENT_ORCHESTRATOR_DATA and a__b__c' }]);
  assert.deepEqual(parseMarkdown('_word_, __bold__ and a*b*c')[0].runs, [{ t: 'italic', text: 'word' }, { t: 'text', text: ', ' },
    { t: 'bold', text: 'bold' }, { t: 'text', text: ' and a' }, { t: 'italic', text: 'b' }, { t: 'text', text: 'c' }]);
});

test("a reply's ![alt](path) of a picture on the PC is an image run; web addresses and other files stay text", async () => {
  const { localPicture } = await import('../js/markdown.js');
  assert.deepEqual(parseInline('a ![shot](C:\\pics\\x.png) b')[1], { t: 'image', alt: 'shot', path: 'C:\\pics\\x.png' });
  assert.equal(localPicture('file:///C:/a%20b/x.jpg'), 'C:/a b/x.jpg');
  assert.equal(localPicture('https://example.com/x.png'), null);
  assert.equal(localPicture('C:\\notes.txt'), null);
  assert.deepEqual(parseInline('![w](https://example.com/x.png)'), [{ t: 'text', text: '![w](https://example.com/x.png)' }]);
});

test("a research report's Sources keep their numbers and links (2 and 5 stay 2 and 5, matching the report's [2] [5])", () => {
  const [, list] = parseMarkdown('## Sources\n2. [Marsh study](https://example.org/a)\n5. [NOAA](https://noaa.gov/b)');
  assert.deepEqual(list.numbers, [2, 5]);
  assert.deepEqual(list.items.map(runs => runs.find(r => r.t === 'link')?.href), ['https://example.org/a', 'https://noaa.gov/b']);
});

test('pictures on consecutive lines are one side-by-side block; one picture or a picture in text stays a paragraph', () => {
  assert.deepEqual(parseMarkdown('![a](C:/x.png)\n![b](C:/y.png)'),
    [{ type: 'pictures', items: [{ path: 'C:/x.png', alt: 'a' }, { path: 'C:/y.png', alt: 'b' }] }]);
  assert.equal(parseMarkdown('![a](C:/x.png)')[0].type, 'paragraph');
  assert.equal(parseMarkdown('see ![a](C:/x.png) ![b](C:/y.png)')[0].type, 'paragraph');
});

test('a link inside bold or italic stays a link; a bare address is a link', () => {
  const url = 'https://www.menards.com/main/rugs/p-1642874310632826-c-6514.htm';
  const [b] = parseMarkdown(`1. **[Santa Monica 4' x 6' Rug](${url}) — $139.99**`);
  assert.deepEqual(b.items[0], [{ t: 'bold', text: `[Santa Monica 4' x 6' Rug](${url}) — $139.99`,
    runs: [{ t: 'link', text: "Santa Monica 4' x 6' Rug", href: url }, { t: 'text', text: ' — $139.99' }] }]);
  assert.deepEqual(parseMarkdown(`See ${url}. Or *[x](${url})*`)[0].runs, [{ t: 'text', text: 'See ' }, { t: 'link', text: url, href: url },
    { t: 'text', text: '. Or ' }, { t: 'italic', text: `[x](${url})`, runs: [{ t: 'link', text: 'x', href: url }] }]);
  assert.deepEqual(parseMarkdown('(https://e.com/a), file://x and ftp://y')[0].runs, [{ t: 'text', text: '(' },
    { t: 'link', text: 'https://e.com/a', href: 'https://e.com/a' }, { t: 'text', text: '), file://x and ftp://y' }]);
});
