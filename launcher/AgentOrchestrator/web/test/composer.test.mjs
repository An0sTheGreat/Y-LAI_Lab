import test from 'node:test';
import assert from 'node:assert/strict';
import { sizeBody, sizeBoxes, slashMatches, slashPop, sendPayload, swapBody, drawGranted, pickerModel, engineClass, cycleIndex, tableMarkdown } from '../js/composer.js';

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

const commands = [{ name: 'compact', help: 'Summarize this conversation now', args: [] }];
const match = (text, list, favoritesOnly = false) => slashMatches(text, list, favoritesOnly, commands);
const skills = [{ name: 'review', on: true }, { name: 'debug', on: false }, { name: 'Ponytail', on: false }];

test("a lone / lists /compact first, then the skills by name, as the PC's list", () => {
  assert.deepEqual(match('/', skills).map(r => r.name), ['compact', 'debug', 'Ponytail', 'review']);
  assert.deepEqual(match('/', skills).map(r => r.kind), ['command', 'skill', 'skill', 'skill']);
});

test("the / list's commands are the PC's (GET /api/commands), none without it", () => {
  assert.deepEqual(slashMatches('/p', [], false, [{ name: 'ponytail', help: 'Ponytail', args: [{ name: 'ultra', help: '' }] }]).map(r => [r.name, r.insert, r.kind]), [['ponytail', '/ponytail ', 'command']]);
  assert.deepEqual(slashMatches('/', skills).map(r => r.kind), ['skill', 'skill', 'skill']);
});

test('a skill picked from the / list inserts $name; /compact inserts itself', () => {
  assert.deepEqual(match('/', skills).map(r => r.insert), ['/compact ', '$debug ', '$Ponytail ', '$review ']);
});

test('Show Favorites keeps only starred skills; commands always show', () => {
  const starred = [{ name: 'review', favorite: true }, { name: 'debug' }];
  assert.deepEqual(match('/', starred, true).map(r => r.name), ['compact', 'review']);
  assert.deepEqual(match('/d', starred, true), []);
});

test('a skill row shows its description when it has one', () => {
  assert.deepEqual(match('/b', [{ name: 'blender', on: true, description: 'Drive Blender' }, { name: 'bare', on: false, description: '' }]).map(r => r.help),
    ['Skill', 'Drive Blender']);
});

test('the / list filters by prefix, ignoring case', () => {
  assert.deepEqual(match('/p', skills).map(r => r.name), ['Ponytail']);
  assert.deepEqual(match('/co', skills).map(r => r.name), ['compact']);
  assert.deepEqual(match('/zz', skills), []);
});

test('the / list is only for a / word at the start of the box', () => {
  assert.equal(match('hi /re', skills), null);
  assert.equal(match('/review now', skills), null);
  assert.equal(match('', skills), null);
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

const workers = [{ role: 'planner', name: 'Lead', detail: 'Qwen4 32B', engine: 'llama.cpp', purpose: 'general' },
  { role: 'partner', name: 'Partner', detail: 'Flash Next', engine: 'API', purpose: 'coding' }, { role: 'cw', name: 'Basalt', engine: 'Basalt' }];
const base = { worker: 'planner', workers, projects: true,
  workflows: [{ id: 'solo', name: 'Lead' }, { id: 'tandem', name: 'Tandem' }, { id: 'dual', name: 'Lead + Review' }, { id: 'tri', name: 'Tri-Model' }] };

test('the picker: a column per role of each workflow, every agent in each, the pick ticked', () => {
  const cols = wf => pickerModel({ ...base, ...wf }).columns.map(c => [c.title, c.key]);
  assert.deepEqual(cols({ workflow: 'solo', roles: { lead: 'planner' } }), [['Lead', 'worker']]);
  assert.deepEqual(cols({ workflow: 'tandem', roles: { lead: 'planner', partner: 'cw' } }), [['Lead', 'worker'], ['Partner', 'partner']]);
  assert.deepEqual(cols({ workflow: 'dual', roles: { lead: 'planner', reviewer: 'cw' } }), [['Lead', 'worker'], ['Reviewer', 'reviewer']]);
  assert.deepEqual(cols({ workflow: 'tri', roles: { lead: 'planner', implementer: 'cw', reviewer: 'partner' } }), [['Lead', 'worker'], ['Implementer', 'implementer'], ['Reviewer', 'reviewer']]);
  const m = pickerModel({ ...base, workflow: 'tri', roles: { lead: 'planner', implementer: 'cw', reviewer: 'partner' } });
  assert.deepEqual(m.columns.map(c => c.rows.filter(r => r.on).map(r => r.role)), [['planner'], ['cw'], ['partner']]);
  assert.deepEqual(m.columns[0].rows.map(r => [r.detail, r.engine]), [['Qwen4 32B', 'llama.cpp'], ['Flash Next', 'API'], ['', 'Basalt']]);
  assert.equal(m.notes[0].text, 'Projects: the lead plans, the implementer builds each step, the reviewer checks it.');
});

test('Tri-Model is left out of the workflows when projects are off', () => {
  assert.deepEqual(pickerModel({ ...base, projects: false }).workflows.map(w => w.id), ['solo', 'tandem', 'dual']);
});

test('Tandem: the same agent on both sides is Solo (no Next message switch); two agents get the hint and the switch', () => {
  const solo = pickerModel({ ...base, workflow: 'tandem', roles: { lead: 'planner', partner: 'planner' } });
  assert.deepEqual(solo.notes, [{ text: 'Same agent on both sides: Lead works alone.', accent: true }]);
  assert.equal(solo.partner, null);
  assert.equal(solo.chip, 'Lead');
  assert.equal(solo.purposeLabel, 'Purpose · lead and partner');
  const pair = pickerModel({ ...base, workflow: 'tandem', roles: { lead: 'planner', partner: 'partner' } });
  assert.deepEqual(pair.notes, [{ text: 'Pick the same agent on both sides and the lead works alone.' }]);
  assert.equal(pair.partner, 'partner');
  assert.equal(pair.chip, 'Lead ⇄ Partner');
  assert.deepEqual(pair.purposeFor, ['planner', 'partner']);
});

test('one agent in two roles gets the plays-each-in-turn note; the purpose label names the lead', () => {
  const m = pickerModel({ ...base, workflow: 'dual', roles: { lead: 'cw', reviewer: 'cw' } });
  assert.deepEqual(m.notes.map(n => n.text), ['Projects: the lead does the work, then the reviewer checks it.', 'Basalt fills more than one role: it plays each in turn.']);
  assert.equal(m.purposeLabel, "Basalt's purpose");
  assert.deepEqual(m.purposeFor, ['cw']);
});

test('the Lead column lists the workers; the other columns list agents, with a role of its own', () => {
  const agents = [...workers, { role: 'reviewer', name: 'Reviewer', detail: 'Own settings', engine: 'API' }];
  const m = pickerModel({ ...base, agents, workflow: 'dual', roles: { lead: 'planner', reviewer: 'reviewer' } });
  assert.deepEqual(m.columns.map(c => c.rows.map(r => r.role)), [['planner', 'partner', 'cw'], ['planner', 'partner', 'cw', 'reviewer']]);
  assert.deepEqual(m.columns[1].rows.filter(r => r.on).map(r => r.name), ['Reviewer']);
});

test('Load: only the Lead column, and never on an API agent (as the PC)', () => {
  const m = pickerModel({ ...base, workflow: 'tandem', roles: { lead: 'planner', partner: 'partner' } });
  assert.deepEqual(m.columns.map(c => c.rows.map(r => [r.role, r.load])),
    [[['planner', true], ['partner', false], ['cw', true]], [['planner', false], ['partner', false], ['cw', false]]]);
});

test("an engine's badge class", () => {
  assert.deepEqual(['Basalt', 'Strata', 'llama.cpp', 'API'].map(engineClass), ['eng basalt', 'eng strata', 'eng llamacpp', 'eng api']);
});

test("the / pop-up's sections: the PC's commands, then skills; closed until the options load", () => {
  const p = slashPop('/', { skills, favoritesOnly: false }, commands);
  assert.deepEqual([p.commands.map(r => r.name), p.skills.map(r => r.name), p.on, p.hidden], [['compact'], ['debug', 'Ponytail', 'review'], false, 0]);
  assert.equal(slashPop('/', null, commands), null);
  assert.deepEqual(slashPop('/', { skills: [{ name: 'review', favorite: true }, { name: 'debug' }], favoritesOnly: true }, commands).hidden, 1);
});

test('Tab cycles the / list: first row, then on, wrapping; Shift+Tab goes back', () => {
  assert.equal(cycleIndex(-1, 3, false), 0);
  assert.equal(cycleIndex(0, 3, false), 1);
  assert.equal(cycleIndex(2, 3, false), 0);
  assert.equal(cycleIndex(-1, 3, true), 2);
  assert.equal(cycleIndex(0, 3, true), 2);
  assert.equal(cycleIndex(-1, 1, false), 0);
});

test('tableMarkdown: cells copied from a spreadsheet (tab between cells) as a Markdown table, the first row its heading', () => {
  assert.equal(tableMarkdown('Name\tAge\r\nAnn\t31\r\nBo\t4\r\n'), '| Name | Age |\n| --- | --- |\n| Ann | 31 |\n| Bo | 4 |');
  assert.equal(tableMarkdown('a\tb\tc\n1\n'), '| a | b | c |\n| --- | --- | --- |\n| 1 |  |  |', 'short rows are padded');
  assert.equal(tableMarkdown('"two\nlines"\tx|y\n"say ""hi"""\t\n'), '| two<br>lines | x\\|y |\n| --- | --- |\n| say "hi" |  |', 'quoted cells, pipes');
  assert.equal(tableMarkdown('one cell'), null);
  assert.equal(tableMarkdown('a\nb\nc'), null, 'one column stays plain lines');
  assert.equal(tableMarkdown(''), null);
});
