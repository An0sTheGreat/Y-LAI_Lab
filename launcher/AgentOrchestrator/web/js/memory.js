// The drawer's Memory: the memory of the PC the phone talks to, as its Memory & Knowledge > Memory (GET/POST /api/memory, the
// PC's memory.py): the Use memory in chats switch (this PC's own, so it works read-only too), Add with a kind, the items newest
// first with Turn off/on, Edit and Delete (an off item stays listed, dimmed, and is hidden from the model). A connected PC whose main PC doesn't answer
// shows its last synced copy, read-only. Changes show on the PC's page too.

const MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
const day = s => { const d = new Date(s * 1000); return `${d.getDate()} ${MONTHS[d.getMonth()]} ${d.getFullYear()}`; };
// An item's top line, as the PC's: "KIND · OFF · Added d MMM yyyy" (OFF when turned off; " · edited …" once changed).
export function memoryHead(m) {
  const [made, changed] = [day(m.created), day(m.updated ?? m.created)];
  return `${(m.kind || '').toUpperCase()}${m.off ? ' · OFF' : ''} · Added ${made}` + (changed !== made ? ` · edited ${changed}` : '');
}
// the heading: every item, and how many are off when any
export const memoryCount = (n, off = 0) => (n === 1 ? '1 ITEM' : `${n} ITEMS`) + (off ? ` · ${off} OFF` : '');

if (typeof document !== 'undefined') {
  const { api } = await import('./api.js');
  const { h } = await import('./h.js');
  const { registerScreen, fail, confirmSheet } = await import('./main.js');
  const $ = s => document.getElementById(s);
  let readOnly = false, why = '';

  function draw(r) {
    readOnly = !!r.readOnly;
    why = r.why || '';
    $('merror').hidden = !r.error;
    $('merror').textContent = r.error || '';
    $('mnote').hidden = !r.note;
    $('mnote').textContent = r.note || '';
    const kinds = r.kinds || ['fact'];
    if ($('mkind').options.length !== kinds.length) $('mkind').replaceChildren(...kinds.map(k => h('option', { value: k }, k)));
    for (const el of [$('mkind'), $('mtext'), $('madd')]) { el.disabled = readOnly; el.title = why; }
    const enabled = r.enabled !== false;
    $('menabled').classList.toggle('on', enabled);
    $('menabled').setAttribute('aria-pressed', String(enabled));
    $('moff').hidden = enabled;
    $('mcount').textContent = memoryCount(r.items.length, r.items.filter(m => m.off).length);
    $('mitems').replaceChildren(...(r.items.length ? r.items.map(row)
      : [h('p', { class: 'muted' }, 'Nothing remembered yet. Add something above, or tell a local model about yourself in chat.')]));
  }

  async function change(body) {
    try { draw(await api.post('/api/memory', body)); return true; } catch (err) { fail(err); return false; }
  }

  function row(m) {
    const text = h('p', {}, m.text), body = h('div', { class: 'item-text' }, h('small', { class: 'kmeta' }, memoryHead(m)), text,
      m.reason && h('small', { class: 'muted' }, 'Reason: ' + m.reason));
    const edit = h('button', { class: 'btn ghost', disabled: readOnly, onclick: () => {
      const box = h('input', { value: m.text, enterkeyhint: 'done', 'aria-label': "The item's text" });
      const save = () => { const t = box.value.trim(); if (t) change({ action: 'edit', id: m.id, text: t }); };
      box.addEventListener('keydown', e => { if (e.key === 'Enter') save(); });
      text.replaceWith(h('div', { class: 'keyrow' }, box, h('button', { class: 'btn ghost tight', onclick: save }, 'Save')));
      edit.hidden = true;
      box.focus();
    } }, 'Edit');
    const toggle = h('button', { class: 'btn ghost', disabled: readOnly, onclick: () => change({ action: m.off ? 'on' : 'off', id: m.id }) },
      m.off ? 'Turn on' : 'Turn off');
    const del = h('button', { class: 'btn ghost', disabled: readOnly, onclick: () =>
      confirmSheet('Delete memory', `Forget "${m.text}"? This can't be undone.`, () => change({ action: 'delete', id: m.id })) }, 'Delete');
    return h('div', { class: 'rowline krow kclaim' + (m.off ? ' off' : '') }, body, h('div', { class: 'mbtns' }, toggle, edit, del));
  }

  async function load() {
    try { draw(await api.get('/api/memory')); } catch (err) { fail(err); }
  }
  const add = async () => {
    const text = $('mtext').value.trim();
    if (text && await change({ action: 'add', kind: $('mkind').value, text })) $('mtext').value = '';
  };
  $('madd').addEventListener('click', add);
  $('menabled').addEventListener('click', async e => { // flips at once; back if the PC refuses
    const el = e.currentTarget, on = !el.classList.contains('on');
    el.classList.toggle('on', on);
    if (!await change({ action: 'enabled', value: on })) el.classList.toggle('on', !on);
  });
  $('mtext').addEventListener('keydown', e => { if (e.key === 'Enter') add(); });
  registerScreen('memory', { show: () => load() });
}
