import test from 'node:test';
import assert from 'node:assert/strict';
import { sections } from '../js/chats.js';

const c = (id, kind) => ({ id, kind, title: id });

test("the panel's CHAT and CODE sections: each kind's groups (only that kind's chats) then its chats in no group", () => {
  const s = sections({
    projects: [
      { id: 'g1', name: 'Chats', kind: 'chat', items: [c('a', 'chat')] },
      { id: 'g2', name: 'Site', kind: 'code', items: [c('b', 'code')] },
      { id: 'g3', name: 'Mixed', kind: null, items: [c('m1', 'chat'), c('m2', 'code')] },
      { id: 'g4', name: 'Empty chat', kind: 'chat', items: [] },
      { id: 'g5', name: 'Empty any', kind: null, items: [] },
    ],
    recents: [c('r1', 'chat'), c('r2', 'code'), c('r3', 'chat')],
  });
  const ids = part => part.groups.map(g => `${g.id}:${g.items.map(i => i.id).join('+')}`).join(' ');
  assert.equal(ids(s.chat), 'g1:a g3:m1 g4: g5:');
  assert.equal(ids(s.code), 'g2:b g3:m2 g5:');
  assert.deepEqual(s.chat.loose.map(i => i.id), ['r1', 'r3']);
  assert.deepEqual(s.code.loose.map(i => i.id), ['r2']);
});

test('no list yet: both sections empty', () => {
  assert.deepEqual(sections({}), { chat: { groups: [], loose: [] }, code: { groups: [], loose: [] } });
});
