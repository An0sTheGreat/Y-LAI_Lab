import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { updateSections } from '../js/settings.js';

// GET /api/updates, as the PC sends it: notes newest first.
const items = [
  { id: 'strata', name: 'Strata', installed: '0.2.26', latest: '0.2.28', page: 'https://github.com/Niko1221/Strata/releases',
    notes: [{ version: '0.2.28', date: '2026-12-05', body: 'Newest' }, { version: '0.2.27', date: '2026-12-04', body: 'Older' }] },
  { id: 'pi', name: 'Pi', installed: '1.4.0', latest: '1.5.0', page: 'https://www.npmjs.com/package/@earendil-works/pi-coding-agent',
    notes: [{ version: '1.5.0', date: '2026-11-20', body: '' }] },
];

test('updates: one section per item, installed -> latest, newest note first, no Update button on the phone', () => {
  const s = updateSections(items);
  assert.deepEqual(s.map(x => [x.name, x.line]), [['Strata', '0.2.26 → 0.2.28'], ['Pi', '1.4.0 → 1.5.0']]);
  assert.deepEqual(s[0].notes.map(n => [n.head, n.body]), [['0.2.28 · 2026-12-05', 'Newest'], ['0.2.27 · 2026-12-04', 'Older']]);
  assert.ok(s.every(x => !('action' in x) && !('button' in x)));
});

test("updates: a release without notes (npm carries none) says so and links the package page", () => {
  const [pi] = updateSections(items).slice(1);
  assert.deepEqual(pi.notes[0], { head: '1.5.0 · 2026-11-20', body: '', empty: 'No release notes published', link: items[1].page });
  assert.deepEqual(updateSections(undefined), []);
});

test('updates: the phone draws the list with no button and no action', () => {
  const src = readFileSync(new URL('../js/settings.js', import.meta.url), 'utf8');
  const draw = src.slice(src.indexOf('const drawUpdates'), src.indexOf("const $ = s =>"));
  assert.match(draw, /updateSections\(items\)/);
  assert.doesNotMatch(draw, /button|onclick|addEventListener|api\.|data-action/i);
});
