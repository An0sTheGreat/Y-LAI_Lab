import test from 'node:test';
import assert from 'node:assert/strict';
import { sizeBody, sizeBoxes, slashMatches, sendPayload, swapBody, drawGranted, tandemColumns, TANDEM_NOTE } from '../js/composer.js';

test('a size edit posts only the field that changed', () => {
  assert.deepEqual(sizeBody('height', '720'), { imageGen: { height: 720 } });
  assert.deepEqual(sizeBody('width', '1000'), { imageGen: { width: 1000 } });
});

test('an emptied size box posts 0 (empty), not a size', () => {
  assert.deepEqual(sizeBody('width', ''), { imageGen: { width: 0 } });
  assert.deepEqual(sizeBody('height', 'abc'), { imageGen: { height: 0 } });
});

test('the size boxes show the box values (0 = empty), the effective size only as the hint', () => {
  assert.deepEqual(sizeBoxes({ width: 0, height: 720, size: '1280×720' }), { width: '', height: '720', hintWidth: '1280', hintHeight: '720' });
  assert.deepEqual(sizeBoxes({ width: 0, height: 0, size: '' }), { width: '', height: '', hintWidth: '', hintHeight: '' });
});

const skills = [{ name: 'review', on: true }, { name: 'debug', on: false }, { name: 'Ponytail', on: false }];

test("a lone / lists /compact first, then the skills by name, as the PC's list", () => {
  assert.deepEqual(slashMatches('/', skills).map(r => r.name), ['compact', 'debug', 'Ponytail', 'review']);
  assert.deepEqual(slashMatches('/', skills).map(r => r.kind), ['command', 'skill', 'skill', 'skill']);
});

test('a skill picked from the / list inserts $name; /compact inserts itself', () => {
  assert.deepEqual(slashMatches('/', skills).map(r => r.insert), ['/compact ', '$debug ', '$Ponytail ', '$review ']);
});

test('Show Favorites keeps only starred skills; commands always show', () => {
  const starred = [{ name: 'review', favorite: true }, { name: 'debug' }];
  assert.deepEqual(slashMatches('/', starred, true).map(r => r.name), ['compact', 'review']);
  assert.deepEqual(slashMatches('/d', starred, true), []);
});

test('a skill row shows its description when it has one', () => {
  assert.deepEqual(slashMatches('/b', [{ name: 'blender', on: true, description: 'Drive Blender' }, { name: 'bare', on: false, description: '' }]).map(r => r.help),
    ['Skill', 'Drive Blender']);
});

test('the / list filters by prefix, ignoring case', () => {
  assert.deepEqual(slashMatches('/p', skills).map(r => r.name), ['Ponytail']);
  assert.deepEqual(slashMatches('/co', skills).map(r => r.name), ['compact']);
  assert.deepEqual(slashMatches('/zz', skills), []);
});

test('the / list is only for a / word at the start of the box', () => {
  assert.equal(slashMatches('hi /re', skills), null);
  assert.equal(slashMatches('/review now', skills), null);
  assert.equal(slashMatches('', skills), null);
});

test('the send payload: a new chat sends id "", the text trimmed, the uploaded paths', () => {
  assert.deepEqual(sendPayload(null, '  hello \n', ['C:\\p\\a.png']), { id: '', text: 'hello', attachments: ['C:\\p\\a.png'] });
  assert.deepEqual(sendPayload('abc', 'hi', []), { id: 'abc', text: 'hi', attachments: [] });
});

test('nothing to send: no payload', () => {
  assert.equal(sendPayload('abc', '   ', []), null);
  assert.deepEqual(sendPayload('abc', '', ['C:\\p\\a.png']), { id: 'abc', text: '', attachments: ['C:\\p\\a.png'] });
});

test('the swap flips the ratio and swaps the typed boxes (empty stays empty)', () => {
  assert.deepEqual(swapBody({ aspect: '3:2', width: 1024, height: 0 }), { imageGen: { aspect: '2:3', width: 0, height: 1024 } });
  assert.deepEqual(swapBody({ aspect: '9:16', width: 576, height: 1024 }), { imageGen: { aspect: '16:9', width: 1024, height: 576 } });
});

test('granted chips: one per granted tool with its plain name, and an × that posts {ungrant: tool}', () => {
  const el = (tag, props, ...kids) => ({ tag, props: props || {}, kids: kids.flat() }), posted = [];
  const chips = drawGranted([{ tool: 'generate_image', name: 'making pictures' }, { tool: 'browser', name: 'the browser' }], b => posted.push(b), el);
  assert.deepEqual(chips.map(c => c.kids[0]), ['making pictures', 'the browser']);
  chips[1].kids[1].props.onclick();
  assert.deepEqual(posted, [{ ungrant: 'browser' }]);
  assert.deepEqual(drawGranted([], () => {}, el), []);
});

test('a send empties the box and the photos when it is sent, not when the PC answers: what is typed or attached meanwhile stays', async () => {
  const src = (await import('node:fs')).readFileSync(new URL('../js/composer.js', import.meta.url), 'utf8').replace(/\r\n/g, '\n');
  const fn = src.slice(src.indexOf('async function send('), src.indexOf('\n  }\n', src.indexOf('async function send(')));
  // emptied before the request, never after it succeeds
  assert.ok(fn.indexOf("box.value = '';") < fn.indexOf("await api.post('/api/send', body)"));
  assert.doesNotMatch(fn.slice(fn.indexOf("await api.post('/api/send', body)")), /box\.value = '';|photos = \[\];/);
  // a failed send puts the message back (into an empty box) and its photos before any added since
  assert.match(fn, /if \(!box\.value\.trim\(\)\) \{ box\.value = sentText;/);
  assert.match(fn, /photos = \[\.\.\.sentPhotos, \.\.\.photos\];/);
});

test('the Tandem picker: Lead and Partner columns of every agent, the other side disabled, the note verbatim', () => {
  const o = { workers: [{ role: 'planner', name: 'Lead' }, { role: 'partner', name: 'Partner' }, { role: 'cw', name: 'Basalt' }],
    tandem: { lead: 'planner', partnerRole: 'partner' } };
  const cols = tandemColumns(o);
  assert.deepEqual(cols.map(c => c.title), ['Lead', 'Partner']);
  assert.deepEqual(cols[0].rows.map(r => [r.role, r.on, r.disabled]), [['planner', true, false], ['partner', false, true], ['cw', false, false]]);
  assert.deepEqual(cols[1].rows.map(r => [r.role, r.on, r.disabled]), [['planner', false, true], ['partner', true, false], ['cw', false, false]]);
  assert.deepEqual([cols[0].key, cols[1].key], ['worker', 'partner']);
  assert.equal(TANDEM_NOTE, 'In Tandem mode, only agents are shown here. Set them up in Model settings.');
  assert.equal(tandemColumns({ workers: o.workers }), null);
});
