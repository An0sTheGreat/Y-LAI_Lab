// Settings > Agents' worker list (GET /api/workers, under settings.js's global rows) and a worker's page (#view-agent): its model
// (the local picker, the primary PC's models or the Remote API page), the options form from GET /api/worker/{role}, the GPU
// estimate, presets, Revert and Save. The form model, the fields sent, the Bool mapping, the GPU bar and the preset groups are
// pure (Node tests them); the DOM part loads only in a page.
import { api, latestOnly } from './api.js';
import { h, icon } from './h.js';
import { kvPick } from './util.js';

/* ---------- pure ---------- */
export const SOURCES = { local: 'Local', primary: 'Primary PC', api: 'Remote API' };

// A Bool option's seg: Default (the key removed) / On / Off; boolValue reads any stored form as one of them.
export const BOOL = [['', 'Default'], ['on', 'On'], ['off', 'Off']];
export const boolValue = v => v === true || v === 'on' || v === 'true' ? 'on' : v === false || v === 'off' || v === 'false' ? 'off' : '';

const text = v => v == null ? '' : String(v);
// The form's starting values (key -> string; a Bool as '' / 'on' / 'off').
export const initialValues = (options = []) =>
  Object.fromEntries(options.map(o => [o.key, o.kind === 'Bool' ? boolValue(o.value) : text(o.value)]));

// The options as the form draws them: max_seq_length apart (the Context card), the rest in groups in the server's order, a group
// advanced when all its options are; apiOnly options only for an API worker, load options (auto_load targets) never for one;
// gguf_variant is the model's quant (shown read-only), not a field.
export function formModel(options = [], isApi = false) {
  const groups = [];
  let context = null;
  for (const o of options) {
    if (o.apiOnly && !isApi) continue;
    if (o.key === 'gguf_variant' || (isApi && o.load)) continue;
    if (o.key === 'max_seq_length') { context = o; continue; }
    let g = groups.find(x => x.name === o.group);
    if (!g) groups.push(g = { name: o.group, options: [] });
    g.options.push(o);
  }
  for (const g of groups) g.advanced = g.options.every(o => o.advanced);
  return { context, groups };
}

// Save's fields: only those that differ from what the server sent ('' = back to the default: the key removed).
export const changedFields = (options = [], values = {}) => Object.fromEntries(Object.entries(initialValues(options))
  .filter(([k, v]) => k in values && text(values[k]).trim() !== v.trim()).map(([k]) => [k, text(values[k]).trim()]));
// The GPU estimate's and a preset's fields: the non-empty ones (empty = the default).
export const filledFields = (values = {}) =>
  Object.fromEntries(Object.entries(values).map(([k, v]) => [k, text(v).trim()]).filter(([, v]) => v !== ''));

// A preset saved from the form: the non-empty fields, and "" for one the worker had a value for and the form cleared.
export const presetFields = (options = [], values = {}) => ({ ...Object.fromEntries(Object.entries(initialValues(options))
  .filter(([k, v]) => v.trim() && k in values && !text(values[k]).trim()).map(([k]) => [k, ''])), ...filledFields(values) });
// The GPU estimate's fields: the non-empty ones, and the option's default for a cleared one.
export const estimateFields = (options = [], values = {}) => ({ ...Object.fromEntries(Object.entries(initialValues(options))
  .filter(([k, v]) => v.trim() && k in values && !text(values[k]).trim()).map(([k]) => [k, text(options.find(o => o.key === k)?.default)])
  .filter(([, v]) => v)), ...filledFields(values) });

export const gb = bytes => (bytes / 2 ** 30).toFixed(1) + ' GB';

// POST .../vram's answer as the bar: each known part's width in percent of the GPU (or of the total when it is bigger or the GPU
// is unknown, so the bar never overflows) and the fit text, null when the GPU size or the estimate is unknown.
export function vramView(r) {
  const g = r?.gpu || {}, cap = r?.gpuTotal || 0, total = g.total || 0, scale = Math.max(cap, total) || 1;
  const parts = [['weights', 'vw', 'Weights'], ['kv', 'vk', 'KV cache'], ['compute', 'vc', 'Compute'], ['vision', 'vv', 'Vision']]
    .filter(([k]) => g[k] > 0).map(([k, cls, label]) => ({ cls, label, bytes: g[k], pct: Math.round(g[k] / scale * 1000) / 10 }));
  const fits = cap && total ? Math.max(total, r.whole || 0) <= cap : null;
  const text = fits == null ? '' : fits ? 'fits' : 'spills to RAM';
  return { parts, total, gpuTotal: cap || null, fits, text,
    sub: !total ? (cap ? 'No estimate for this model' : 'GPU size unknown') : cap ? `of ${gb(cap)} · ${text}` : 'GPU size unknown' };
}

// The presets sheet's groups (empty ones left out), each item marked active when it is the worker's current preset.
export const presetGroups = (presets = {}) => (presets.groups || []).filter(g => g.items?.length)
  .map(g => ({ name: g.name, items: g.items.map(i => ({ ...i, active: i.name === presets.active })) }));
export const presetExists = (presets, name) => (presets?.groups || []).some(g => (g.items || []).some(i => i.name === name));

// The Start with card's rows: the two switches, and while one is on that server's presets, the agent's deleted one kept, then Custom.
export function startWithRows(s) {
  const basalt = s.kind === 'basalt', strata = s.kind === 'strata';
  if (!basalt && !strata) return { basalt, strata, options: [] };
  const names = (s.presets?.[s.kind] || []).map(n => [n, n]);
  if (s.deleted && s.preset) names.push([s.preset, `${s.preset} (deleted): its settings are kept`]);
  return { basalt, strata, options: [...names, ['', 'Custom']] };
}

// The engine an agent runs on: Start with Basalt / Strata first, then the Remote API source, else llama.cpp.
export const engineOf = w => ['basalt', 'strata'].includes(w?.startWith?.kind) ? w.startWith.kind : w?.source === 'api' ? 'api' : 'llama';

// The Drafter after a pack change: the current one while the pack holds it ('' = none, always kept), else the pack's first.
export const drafterFor = (pack, current) => !current || pack?.drafters?.includes(current) ? current || '' : pack?.drafters?.[0] ?? '';

// A pack change's POST body, as the desktop's: the family's defaults (only keys the basalt object has), then the pack, and the
// drafter and KV it can take (these win over the defaults).
export function packChange(pack, current = {}) {
  const defaults = Object.fromEntries(Object.entries(pack?.defaults || {}).filter(([k]) => k in current));
  return { ...defaults, pack: pack?.path, drafter: drafterFor(pack, current.drafter), kv: kvPick(pack?.kv || [], current.kv) };
}

// BASALT SETTINGS' rows for a pack, as the desktop's: Table I/O for a family that takes it, the Flash Next pair for Flash Next,
// Uncensored only on the primary PC (engine) with the pack's refusal file.
export const basaltRows = (pack, s) => ['pack', 'vision', 'context', 'kv', 'spec', pack?.takesDrafter !== false && 'drafter', pack?.takesTableIo && 'pleIo',
  ...(pack?.flashNext ? ['learnPlacement', 'relaxedDrafting'] : []), s?.engine && pack?.refusal && 'uncensored',
  'oneAtATime', 'vramReserve', 'ramReserve'].filter(Boolean);

// STRATA SETTINGS' Model choices (strata.js's modelChoices, copied: importing strata.js runs its drawer code).
export const strataModels = (models = [], selected = '') => [
  ['', 'Preset default'], ...models.map(m => [m.id, m.name]),
  ...(selected && !models.some(m => m.id === selected) ? [[selected, selected]] : []),
];
const STRATA_CONTEXTS = [32768, 65536, 98304, 131072, 163840, 196608, 262144]; // Strata.Contexts in Strata.cs

// SETTINGS' columns: Sampling, Output, Other (Request's timeout with it); Memory, Speed and Server with Advanced on llama.cpp only
// (Basalt's and Strata's settings own them; a Remote API service runs the model). Options as formModel shows them; empty ones left out.
export function settingsColumns(options = [], { advanced = false, engine = '' } = {}) {
  const { groups } = formModel(options, engine === 'api');
  const cols = [['Sampling'], ['Output'], ['Other', 'Request']];
  if (advanced && (engine === '' || engine === 'llama')) cols.push(['Memory'], ['Speed'], ['Server']);
  return cols.map(names => ({ group: names[0], options: groups.filter(g => names.includes(g.name)).flatMap(g => g.options) }))
    .filter(c => c.options.length);
}

/* ---------- the screens ---------- */
if (typeof document !== 'undefined') {
  const { registerScreen, go, replace, back, fail, toast, openSheet, closeOverlays, confirmSheet, askName, resetScroll } = await import('./main.js');
  const { longPress } = await import('./util.js');
  const $ = s => document.querySelector(s);
  const at = role => '/api/worker/' + encodeURIComponent(role);
  // A refusal the PC explains (a busy PC, unsaved desktop edits, a bad value) is shown as it is; the rest goes to the app's handler.
  const report = err => [400, 409].includes(err?.status) && err.message ? toast(err.message) : fail(err);
  const sizeText = s => typeof s === 'number' ? gb(s) : s || '';

  /* ----- Settings > Agents: the workers ----- */
  let purposes = [], workers = []; // GET /api/workers's: Add worker's sheet, the worker page's tab row
  async function loadWorkers() {
    let r;
    try { r = await api.get('/api/workers'); } catch (err) { fail(err); return; }
    purposes = r.purposes || [];
    workers = r.workers || [];
    $('#workerlist').replaceChildren(h('p', { class: 'secthead' }, 'Workers'), // caps by its style (the Settings window's headings are not)
      h('div', { class: 'list' }, (r.workers || []).map(w => h('div', { class: 'rowline skillrow' },
        h('button', { class: 'item-text', onclick: () => go('agent', { role: w.role }) }, h('b', {}, w.title),
          h('small', {}, [w.model || 'No model', SOURCES[w.source]].filter(Boolean).join(' · ')), w.problem && h('small', { class: 'danger' }, w.problem)),
        h('button', { class: 'switch' + (w.shown ? ' on' : ''), disabled: w.role === 'planner', title: w.role === 'planner' ? 'Always shown in Chat' : null, 'aria-label': 'Show ' + w.title + ' in Chat', onclick: async e => {
          const el = e.currentTarget, shown = !el.classList.contains('on');
          el.classList.toggle('on', shown);
          try { await api.post(at(w.role) + '/shown', { shown }); } catch (err) { el.classList.toggle('on', !shown); fail(err); }
        } })))),
      h('p', { class: 'hintline' }, 'The switch shows a worker in Chat.'),
      h('div', { class: 'pad' }, h('button', { class: 'btn ghost', onclick: addWorker }, 'Add worker')));
  }
  // Add worker: what it is for first (the PC's picker, as a sheet); a row adds it, Cancel (the sheet's) posts nothing.
  function addWorker() {
    $('#purposelist').replaceChildren(...purposes.map(p => h('div', { class: 'rowline' },
      h('button', { class: 'item-text', onclick: () => { closeOverlays(); add(p.id); } }, h('b', {}, p.name), p.description && h('small', {}, p.description)))));
    openSheet('sheet-purpose');
  }
  async function add(purpose) {
    let r;
    try { r = await api.post('/api/workers/add', { purpose }); } catch (err) { fail(err); return; }
    go('agent', { role: r.role });
  }
  document.addEventListener('ao:agents', loadWorkers); // settings.js shows the Agents page

  /* ----- a worker's page ----- */
  let role = null, w = null, values = {}, advanced = false, primary = null, models = null, errorEls = {}, custom = null, purpose = ''; // primary: true, 'offline' or false
  // The custom worker card's values: set when the worker loads or is saved, never on a redraw (typed text survives it).
  // chat: SYSTEM PROMPT (CHAT)'s text, null when the PC doesn't offer it. base: those edits as saved, for the dirty check.
  let chat = null, base = '', basaltInfo = null, engineOpen = true; // basaltInfo: GET /api/basalt, read once a page open
  const edits = () => JSON.stringify([purpose, chat, custom]);
  const setCustom = () => {
    purpose = w.purpose || '';
    custom = w.custom ? { title: w.title, kind: w.custom.kind || 'specialist', description: w.custom.description || '', systemPrompt: w.custom.systemPrompt || '' } : null;
    chat = w.chatSystemPrompt ?? null;
    base = edits();
  };
  const isApi = () => w?.source === 'api';
  const dirty = () => !!w && (Object.keys(changedFields(w.options, values)).length > 0 || edits() !== base);
  // Revert and Save (the band's and the phone's bottom bar) work only while something is unsaved.
  const mark = () => document.querySelectorAll('#view-agent [data-dirty]').forEach(b => { b.disabled = !dirty(); });
  const changed = () => { mark(); askVramSoon(); };
  const ENGINES = { llama: 'llama.cpp', basalt: 'Basalt', strata: 'Strata', api: 'Remote API' };

  async function loadWorker() {
    basaltInfo = null; // GET /api/basalt again on each open
    try { w = await api.get(at(role)); } catch (err) { fail(err); return; }
    values = initialValues(w.options);
    setCustom();
    draw();
  }

  function draw() {
    const view = $('#view-agent');
    view.querySelector('.vtitle').textContent = w.title;
    view.querySelector('.vsub').textContent = w.custom ? 'Custom worker · tap the name to rename' : 'Model Settings';
    $('#agentmore').hidden = !w.custom;
    errorEls = {};
    const eng = engineOf(w), { context } = formModel(w.options, isApi());
    const acts = cls => h('div', { class: cls },
      h('button', { class: 'btn ghost', 'data-dirty': '', onclick: () => { loadWorker(); toast('Reverted'); } }, 'Revert'),
      h('button', { class: 'btn', 'data-dirty': '', onclick: save }, 'Save'));
    // Basalt / Strata: #engine-section is filled by their own sections; llama.cpp has Model and Context; a Remote API worker its Model
    // card only (its source seg is the way back to Local).
    view.querySelector('.vbody').replaceChildren(tabRow(),
      h('div', { class: 'ms-panel' }, band(eng, acts('ms-acts')), startWithCard(),
        eng === 'basalt' || eng === 'strata' ? h('div', { id: 'engine-section' }) : modelCard(),
        eng === 'llama' && context ? contextCard(context) : null,
        chatCard(), settingsCard(eng), custom && customCard()),
      acts('ms-bar'));
    drawEngine();
    mark();
    askVram();
  }

  // The target-agent tabs (the Agents list's workers); with unsaved edits, switching asks first.
  function tabRow() {
    return h('div', { class: 'ms-tabs', role: 'tablist', 'aria-label': 'Target agent' }, workers.map(x => h('button', {
      class: 'ms-tab' + (x.role === role ? ' on' : ''), role: 'tab', 'aria-selected': String(x.role === role), onclick: () => {
        if (x.role === role) return;
        const to = () => replace('agent', { role: x.role });
        if (dirty()) confirmSheet('Discard changes?', `${w.title} has unsaved changes. Switching to ${x.title} drops them.`, to, 'Discard');
        else to();
      } }, x.title)));
  }

  // MODEL PRESETS: the engine, Purpose, the preset (the presets sheet), the GPU estimate, Revert and Save.
  function band(eng, acts) {
    return h('div', { class: 'card ms-band' }, h('p', { class: 'secthead inline' }, 'MODEL PRESETS'), h('span', { class: 'ms-engine' }, ENGINES[eng]),
      purposeField(),
      h('span', { class: 'ms-inl' }, 'Preset', h('button', { class: 'selectrow slim', 'data-sheet': 'sheet-mdlpresets', onclick: drawPresets },
        h('span', {}, w.presets?.active || 'None'), icon('down', 'ic sm'))),
      h('span', { class: 'ms-grow' }),
      h('span', { class: 'ms-vram', hidden: eng !== 'llama' || w.source !== 'local' }, '…'), acts);
  }

  function chatCard() {
    if (chat == null) return null;
    return h('div', { class: 'card' }, h('p', { class: 'secthead inline' }, 'SYSTEM PROMPT (CHAT)'),
      h('p', { class: 'muted' }, "Optional: added to this worker's instructions in the Chat view. Empty = none."),
      h('div', { class: 'field' }, h('textarea', { rows: 5, spellcheck: 'false', 'aria-label': 'System prompt (chat)', oninput: e => { chat = e.target.value; mark(); } }, chat)));
  }

  // SETTINGS: settingsColumns' groups side by side (one column on a phone); Advanced adds Memory, Speed and Server on llama.cpp.
  function settingsCard(eng) {
    const cols = settingsColumns(w.options, { advanced, engine: eng });
    const note = advanced && eng !== 'llama' && (eng === 'api' ? "Memory, speed and server don't apply: the service runs the model."
      : `Memory, speed and server are hidden: ${ENGINES[eng]}'s settings above own them.`);
    const card = h('div', { class: 'card' }, h('div', { class: 'ms-head' }, h('p', { class: 'secthead inline' }, 'SETTINGS'),
      h('span', { class: 'ms-adv' }, 'Advanced', h('button', { class: 'switch' + (advanced ? ' on' : ''), 'aria-label': 'Advanced settings',
        onclick: () => { advanced = !advanced; card.replaceWith(settingsCard(eng)); } }))),
      h('div', { class: 'ms-grid' + (advanced ? ' adv' : '') }, cols.map(c => h('div', { class: 'ms-col' },
        h('p', { class: 'secthead inline' }, c.group), h('div', { class: 'fields' }, c.options.map(field))))),
      note && h('p', { class: 'muted' }, note));
    return card;
  }

  function modelCard() {
    const src = w.source || 'local', name = src === 'local' ? w.model?.label || w.model?.name : w.remote?.model || w.model?.name;
    const seg = h('div', { class: 'seg', onchange: e => pickSource(e.currentTarget.dataset.value, e.currentTarget) },
      Object.entries(SOURCES).filter(([k]) => k !== 'primary' || primary || src === 'primary')
        .map(([k, label]) => h('button', { class: k === src ? 'on' : null, 'data-seg-on': k }, label)));
    return h('div', { class: 'card' }, h('p', { class: 'secthead inline' }, 'MODEL'),
      h('button', { class: 'selectrow', onclick: () => src === 'api' ? remoteApi() : src === 'primary' ? openPrimary() : openModels() },
        h('span', {}, name || 'Choose a model'), w.model?.missing && h('span', { class: 'warnchip' }, 'Not on this PC — pick another'), icon('down', 'ic sm')),
      src === 'local' && h('p', { class: 'muted' }, 'Quantization ', h('b', {}, w.options.find(o => o.key === 'gguf_variant')?.value || w.model?.quant || '—'), ' · comes with the model'),
      src === 'primary' && primary === 'offline' && h('p', { class: 'muted' }, 'The primary PC is offline'),
      src === 'api' && h('p', { class: 'muted' }, [w.remote?.service, w.remote?.hasKey === false && 'no key set on the PC'].filter(Boolean).join(' · ')),
      h('p', { class: 'secthead inline' }, 'MODEL SOURCE'), seg,
      h('p', { class: 'muted' }, src === 'api' ? "Remote API sends this worker's requests to an OpenAI-compatible endpoint."
        : src === 'primary' ? 'Runs on your primary PC.' : 'Runs on this PC.'));
  }

  // The seg is put back at once; the switch draws the new source when the PC has it.
  async function pickSource(to, seg) {
    [...seg.children].forEach(b => b.classList.toggle('on', b.dataset.segOn === w.source));
    if (to === 'api') return remoteApi();
    if (to === 'primary') return openPrimary();
    if (to === 'local' && w.source !== 'local') {
      try { await api.post(at(role) + '/local'); } catch (err) { report(err); return; }
      loadWorker();
    }
  }
  const remoteApi = async () => (await import('./remoteapi.js')).openRemoteApi(role);

  function contextCard(o) {
    const v = () => text(values[o.key]).trim() !== '' ? +values[o.key] || 0 : +o.default || 0, max = Math.max(131072, v());
    const fmt = n => n ? n.toLocaleString('en-US') : 'Auto';
    const pill = h('span', { class: 'pill' }, fmt(v()));
    const slider = h('input', { class: 'slider', type: 'range', min: 4096, max, step: 2048, value: v(), 'aria-label': 'Context length' });
    const box = h('input', { type: 'number', min: o.min, max: o.max, step: 1, value: values[o.key], placeholder: text(o.default), name: o.key });
    slider.addEventListener('input', () => { values[o.key] = box.value = slider.value; pill.textContent = fmt(+slider.value); changed(); });
    box.addEventListener('input', () => { values[o.key] = box.value; slider.value = v(); pill.textContent = fmt(v()); changed(); });
    return h('div', { class: 'card' }, h('div', { class: 'rowline' }, h('div', {}, h('b', {}, o.label || 'Context length')), pill), slider,
      h('p', { class: 'muted between' }, h('span', {}, '4,096'), h('span', {}, max.toLocaleString('en-US'))),
      h('div', { class: 'fields' }, h('label', { class: 'span' }, 'Tokens', box, errorEl(o.key))));
  }

  function errorEl(key) { return errorEls[key] = h('small', { class: 'danger', hidden: true }); }

  // One option's input by kind; empty = the default (its placeholder).
  function field(o) {
    const set = v => { values[o.key] = v; changed(); };
    const tip = o.help || null;
    if (o.kind === 'Bool') return h('div', { class: 'rowline span', title: tip }, h('div', {}, h('b', {}, o.label)),
      h('div', { class: 'seg small', onchange: e => set(e.currentTarget.dataset.value) },
        BOOL.map(([v, label]) => h('button', { class: v === values[o.key] ? 'on' : null, 'data-seg-on': v }, label))), errorEl(o.key));
    let input;
    if (o.kind === 'Multiline') input = h('textarea', { rows: 5, spellcheck: 'false', placeholder: text(o.default) }, values[o.key]);
    else if (o.kind === 'Choice') {
      input = h('select', {}, h('option', { value: '' }, o.default ? `Default (${o.default})` : 'Default'),
        (o.choices || []).map(c => h('option', { value: c }, c)));
      input.value = values[o.key];
    } else {
      const num = o.kind === 'Int' || o.kind === 'Number';
      input = h('input', { type: num ? 'number' : 'text', min: num ? o.min : null, max: num ? o.max : null,
        step: num ? (o.kind === 'Int' ? 1 : 'any') : null, value: values[o.key], placeholder: text(o.default), spellcheck: 'false' });
    }
    input.addEventListener(o.kind === 'Choice' ? 'change' : 'input', () => set(input.value));
    const wide = o.kind === 'Multiline' || /List$/.test(o.kind) || o.kind === 'Text';
    return h('label', { class: wide ? 'span field' : null, title: tip }, o.label, input, errorEl(o.key));
  }

  // The Purpose select (the desktop header's items): Save sends it; a custom worker's kind follows the purpose chosen.
  function purposeField() {
    const pick = h('select', { 'aria-label': 'Purpose', onchange: e => { purpose = e.target.value; pick.title = desc(); if (custom) { custom.kind = purpose === 'review' ? 'reviewer' : 'specialist'; draw(); } else mark(); } },
      (w.purposes || []).map(p => h('option', { value: p.id, title: p.description || null }, p.name)));
    const desc = () => (w.purposes || []).find(p => p.id === purpose)?.description || '';
    pick.value = purpose;
    pick.title = desc();
    return h('label', { class: 'ms-inl' }, 'Purpose', pick);
  }

  // Start with Basalt / Strata (as the desktop's): a switch on runs the agent on that server; the preset (or Custom, whose settings
  // are changed on the PC); each change saved at once.
  function startWithCard() {
    const s = w.startWith;
    if (!s) return null;
    const rows = startWithRows(s);
    const sw = (kind, label, hint) => h('div', { class: 'rowline' }, h('div', {}, h('b', {}, label), h('small', {}, hint)),
      h('button', { class: 'switch' + (rows[kind] ? ' on' : ''), 'aria-label': label, onclick: () => saveStartWith(rows[kind] ? { kind: '' } : { kind }) }));
    let pick = null;
    if (rows.options.length) {
      const sel = h('select', { 'aria-label': 'Preset', onchange: e => saveStartWith({ kind: s.kind, preset: e.target.value }) },
        rows.options.map(([v, l]) => h('option', { value: v }, l)));
      sel.value = s.preset;
      pick = h('label', { class: 'field' }, h('span', {}, 'Preset'), sel);
    }
    return h('div', { class: 'card startwithcard' }, h('p', { class: 'secthead inline' }, 'START WITH'),
      sw('basalt', 'Start with Basalt', 'This agent runs on Basalt, started with these settings'),
      sw('strata', 'Start with Strata', 'This agent runs on Strata, started with these settings'),
      pick, pick && s.preset === '' ? h('small', { class: 'muted' }, "Custom: its settings are changed on the PC (this agent's Model settings)") : null);
  }
  async function saveStartWith(body) {
    try { const r = await api.post(at(role) + '/startwith', body); if (r?.startWith) w.startWith = r.startWith; } catch (err) { report(err); }
    draw(); // the engine may have changed: its sections follow
  }

  // BASALT / STRATA SETTINGS (the desktop's StartWithPanel): each row saved at once as Custom. GET /api/basalt's contexts and
  // lists are read once a page open; a connected PC's engine rows are the primary's (read-only).
  async function drawEngine() {
    const kind = w.startWith?.kind;
    if (kind !== 'basalt' && kind !== 'strata' || !w.startWith[kind]) return;
    if (kind === 'basalt' && !basaltInfo) { try { basaltInfo = await api.get('/api/basalt'); } catch (err) { fail(err); return; } }
    fillEngine();
  }
  // err: [row key, text] shown under that row (a 400), the rows as last saved.
  function fillEngine(err = null) {
    const el = $('#engine-section'), s = w.startWith, kind = s?.kind;
    if (!el || !s?.[kind]) return;
    const errFor = key => err?.[0] === key ? h('small', { class: 'danger' }, err[1]) : null;
    // a select of [value, label] pairs; the change sends the pair's value as it is (numbers stay numbers)
    const pick = (key, label, pairs, value, { hint, off, extra } = {}) => {
      const sel = h('select', { 'aria-label': label, disabled: off, onchange: e => {
        const v = pairs[e.target.selectedIndex][0];
        putEngine(kind, key, v, extra?.(v));
      } }, pairs.map(([v, l]) => h('option', { value: String(v) }, l)));
      sel.value = String(value);
      return h('label', { class: 'field' }, h('span', {}, label), sel, hint && h('small', { class: 'muted' }, hint), errFor(key));
    };
    const sw = (key, label, on, { hint, off } = {}) => h('div', { class: 'rowline' }, h('div', {}, h('b', {}, label), hint && h('small', {}, hint), errFor(key)),
      h('button', { class: 'switch' + (on ? ' on' : ''), 'aria-label': label, disabled: off, onclick: () => putEngine(kind, key, !on) }));
    const title = kind === 'basalt' ? 'BASALT SETTINGS' : 'STRATA SETTINGS';
    const head = h('button', { class: 'secthead inline ms-fold', 'aria-expanded': String(engineOpen), onclick: () => { engineOpen = !engineOpen; fillEngine(); } },
      (engineOpen ? '▾ ' : '▸ ') + title);
    el.className = 'card'; // a card of the panel, as its siblings
    el.replaceChildren(...[head, engineOpen && (kind === 'basalt' ? basaltBody(s, pick, sw) : strataBody(s.strata, pick, sw, errFor))].flat().filter(Boolean));
  }
  function basaltBody(s, pick, sw) {
    const b = s.basalt, l = basaltInfo?.lists || {}, packs = s.packs || [], off = !s.engine;
    const pack = packs.find(p => p.path.toLowerCase() === (b.pack || '').toLowerCase());
    const rows = new Set(basaltRows(pack, s)), gb = m => `${m / 1024} GB`;
    const offOr = (list = [], zero, fmt) => list.map(v => [v, v === 0 ? zero : fmt(v)]);
    return [
      h('div', { class: 'ms-eng' },
        pick('pack', 'Model', packs.map(p => [p.path, p.missing ? `${p.name} (not on this PC)` : p.name]), pack?.path ?? '', {
          hint: 'A .basalt model', extra: path => packChange(packs.find(p => p.path === path), b) }),
        pack?.vision === false ? sw('vision', 'Vision', false, { hint: 'This model has no vision', off: true })
          : sw('vision', 'Vision', b.vision, { hint: b.vision ? 'On: pictures are read when sent' : 'Off: pictures are not read' }),
        pick('context', 'Context', (basaltInfo?.contexts || []).map(n => [n, `${n / 1024}K`]), b.context,
          { hint: 'How much text it remembers. More leaves less graphics memory for experts, so answers can be slower' })),
      h('p', { class: 'secthead inline' }, 'ENGINE'),
      off && h('p', { class: 'muted' }, 'Engine settings come from the primary PC'),
      h('div', { class: 'ms-eng' },
        pick('kv', 'KV cache', (pack?.kv || []).map(k => [k, k]), b.kv, { off }),
        pick('spec', 'Speculative tokens', offOr(l.spec, 'Off', String), b.spec, { off }),
        rows.has('drafter') && pick('drafter', 'Drafter', [['', 'None'], ...(pack?.drafters || []).map(d => [d, d])], b.drafter || '', { off }),
        rows.has('pleIo') && pick('pleIo', 'Table I/O', [['direct', 'Direct'], ['ram', 'RAM']], b.pleIo, { off }),
        pick('vramReserve', 'VRAM reserve', offOr(l.vramReserve, 'Default', gb), b.vramReserve, { off }),
        pick('ramReserve', 'RAM reserve', offOr(l.ramReserve, 'Off', gb), b.ramReserve, { off })),
      h('div', { class: 'ms-eng' },
        rows.has('learnPlacement') && sw('learnPlacement', 'Learn expert placement', b.learnPlacement, { hint: 'Keeps the experts it uses most in VRAM', off }),
        rows.has('relaxedDrafting') && sw('relaxedDrafting', 'Relaxed drafting', b.relaxedDrafting, { hint: 'Accepts close drafts: faster, a little looser', off }),
        rows.has('uncensored') && sw('uncensored', 'Uncensored', b.uncensored, { off }),
        sw('oneAtATime', 'One at a time', b.oneAtATime, { hint: 'Answers one request before the next', off })),
    ];
  }
  function strataBody(t, pick, sw, errFor) {
    const opts = t.engineOptions || [], eng = t.engine || {};
    // an Engine row changed: { engine: { key: value } } as text (the PC keeps them as strings), "" removes it
    const put = (key, v) => putEngine('strata', 'engine', { [key]: v }, {}, key);
    const row = o => {
      const v = eng[o.key];
      if (o.kind === 'Choice') {
        const sel = h('select', { 'aria-label': o.label, onchange: e => put(o.key, e.target.value) },
          [['', 'Default'], ...(o.choices || []).map(c => [c, c])].map(([c, l]) => h('option', { value: c }, l)));
        sel.value = v ?? '';
        return h('label', { class: 'field' }, h('span', {}, o.label), sel, o.help && h('small', { class: 'muted' }, o.help), errFor(o.key));
      }
      if (o.kind === 'Bool') {
        const on = String(v ?? o.default) === 'true';
        return h('div', { class: 'rowline' }, h('div', {}, h('b', {}, o.label), o.help && h('small', {}, o.help), errFor(o.key)),
          h('button', { class: 'switch' + (on ? ' on' : ''), 'aria-label': o.label, onclick: () => put(o.key, String(!on)) }));
      }
      const inp = h('input', { type: 'number', 'aria-label': o.label, placeholder: o.default ?? '', value: v ?? '',
        onchange: e => put(o.key, e.target.value.trim()) });
      return h('label', { class: 'field' }, h('span', {}, o.label), inp, o.help && h('small', { class: 'muted' }, o.help), errFor(o.key));
    };
    return [h('div', { class: 'ms-eng' },
      pick('model', 'Model', strataModels(t.models, t.model), t.model || '', { hint: 'Preset default uses the model the Strata preset names' }),
      pick('context', 'Context', STRATA_CONTEXTS.map(n => [n, `${n / 1024}K`]), t.context),
      sw('vision', 'Vision', t.vision, { hint: 'Pictures are read when sent' }),
      sw('projection', 'Projection', t.projection, { hint: 'Loads the vision projector so pictures can be read' })),
      opts.length && h('p', { class: 'secthead inline' }, 'ENGINE'),
      opts.length && h('div', { class: 'ms-eng' }, ...opts.map(row))];
  }
  // One row changed: saved as Custom; the page redrawn from the answer (START WITH's preset shows Custom). A 400: its text under the
  // row, the rows put back as saved.
  // errKey: the row a 400 shows under (a Strata Engine row's own key; else key).
  async function putEngine(kind, key, value, extra = {}, errKey = key) {
    let r;
    try { r = await api.post(at(role) + '/startwith', { kind, [kind]: { [key]: value, ...extra } }); }
    catch (err) { if (err.status === 400 && err.message) fillEngine([errKey, err.message]); else { report(err); fillEngine(); } return; }
    if (r?.startWith) w.startWith = r.startWith;
    draw();
  }

  function customCard() {
    const desc = h('input', { value: custom.description, oninput: e => { custom.description = e.target.value; mark(); } });
    const prompt = h('textarea', { rows: 8, spellcheck: 'false', oninput: e => { custom.systemPrompt = e.target.value; mark(); } }, custom.systemPrompt);
    return h('div', { class: 'card' }, h('p', { class: 'secthead inline' }, 'CUSTOM WORKER'),
      h('div', { class: 'list', 'data-radio-group': true }, [['specialist', 'Specialist', 'Does the work it is sent'], ['reviewer', 'Reviewer', 'Checks finished work']]
        .map(([k, label, hint]) => h('button', { class: 'radiorow' + (k === custom.kind ? ' on' : ''), 'data-radio': true, onclick: () => { custom.kind = k; mark(); } },
          h('span', { class: 'item-text' }, h('b', {}, label), h('small', {}, hint)), h('span', { class: 'tick' })))),
      h('label', { class: 'field' }, h('span', {}, 'Description'), desc),
      h('label', { class: 'field' }, h('span', {}, 'System prompt'), prompt));
  }

  async function save() {
    Object.values(errorEls).forEach(el => { el.hidden = true; });
    let r;
    try { r = await api.post(at(role) + '/save', { fields: changedFields(w.options, values), purpose,
      ...(chat != null ? { chatSystemPrompt: chat } : {}), ...(w.custom && custom ? { custom } : {}) }); }
    catch (err) {
      const errors = err.status === 400 && err.body?.errors;
      if (!errors) { fail(err); return; }
      if (!advanced && Object.keys(errors).some(k => k && !errorEls[k])) { advanced = true; draw(); } // an error in an Advanced field: show them
      for (const [k, msg] of Object.entries(errors)) if (errorEls[k]) Object.assign(errorEls[k], { hidden: false, textContent: msg });
      const first = Object.values(errorEls).find(el => !el.hidden);
      first?.scrollIntoView({ block: 'center' });
      toast(errors[''] || 'Check the highlighted fields');
      return;
    }
    toast(r.note || 'Saved');
    if (r.worker) { w = r.worker; values = initialValues(w.options); setCustom(); draw(); } else loadWorker();
  }

  /* ----- the GPU estimate, re-asked 400 ms after the last edit ----- */
  let vramTimer = 0;
  const vram = latestOnly(fields => api.post(at(role) + '/vram', { fields }));
  function askVramSoon() { clearTimeout(vramTimer); vramTimer = setTimeout(askVram, 400); }
  async function askVram() {
    clearTimeout(vramTimer);
    const chip = $('#view-agent .ms-vram');
    if (!chip || chip.hidden) return;
    let r;
    try { r = await vram(estimateFields(w.options, values)); } catch { Object.assign(chip, { textContent: 'GPU —', title: 'No estimate for this model' }); return; }
    const v = vramView(r); // the chip: the total and the fit; its tooltip: the parts
    chip.textContent = 'GPU ' + (v.total ? [gb(v.total), v.text].filter(Boolean).join(' · ') : '—');
    chip.title = [v.sub, ...v.parts.map(p => `${p.label} ${gb(p.bytes)}`)].join('\n');
    chip.classList.toggle('over', v.fits === false);
  }

  /* ----- the local picker and favorites ----- */
  const GROUPS = [['text', 'TEXT ONLY'], ['vision', 'VISION CAPABLE'], ['image', 'IMAGE GENERATION']];
  async function openModels() {
    openSheet('sheet-models');
    if (!models) {
      $('#mdlList').replaceChildren(h('p', { class: 'hintline' }, 'Loading…'));
      try { models = (await api.get('/api/models/local')).models || []; } catch (err) { fail(err); return; }
    }
    drawModels();
  }
  function mdlRow(m) {
    const star = h('button', { class: 'star' + (m.favorite ? ' on' : ''), 'aria-label': 'Favorite', onclick: async () => {
      const on = !m.favorite;
      try { await api.post('/api/favorites', { kind: 'local', id: m.label, on }); } catch (err) { fail(err); return; }
      m.favorite = on;
      drawModels();
    } }, '★');
    return h('div', { class: 'mdlrow' + (m.label === w.model?.label ? ' on' : '') },
      h('button', { class: 'mdlmain', disabled: !m.pickable, onclick: () => pickModel(m) },
        h('b', {}, m.display || m.label), h('small', {}, [sizeText(m.size), m.quant, !m.pickable && 'not pickable'].filter(Boolean).join(' · '))), star);
  }
  function drawModels() {
    const list = models || [];
    $('#mdlList').replaceChildren(...(list.length ? GROUPS.flatMap(([g, title]) => {
      const rows = list.filter(m => m.group === g);
      return rows.length ? [h('p', { class: 'secthead' }, title), ...rows.map(mdlRow)] : [];
    }) : [h('p', { class: 'hintline' }, 'No models in the models folder on the PC.')]));
    const favs = list.filter(m => m.favorite);
    $('#mdlFavList').replaceChildren(...(favs.length ? favs.map(mdlRow) : [h('p', { class: 'hintline' }, 'No favorites yet. Star a model.')]));
  }
  async function pickModel(m) {
    try { await api.post(at(role) + '/model', { label: m.label }); } catch (err) { fail(err); return; }
    closeOverlays();
    toast('Takes effect from the next load');
    loadWorker();
  }

  /* ----- the primary PC's models ----- */
  async function openPrimary() {
    let r;
    try { r = await api.get('/api/primary/models'); } catch (err) { fail(err); return; }
    $('#sheet-primary .secthead').textContent = 'MODELS ON ' + (r.host || 'THE PRIMARY PC').toUpperCase();
    $('#primList').replaceChildren(...(r.models || []).map(m => h('div', { class: 'mdlrow' + (w.source === 'primary' && m.id === w.remote?.model ? ' on' : '') },
      h('button', { class: 'mdlmain', onclick: async () => {
        try { await api.post(at(role) + '/primary', { model: m.id }); } catch (err) { report(err); return; }
        closeOverlays();
        loadWorker();
      } }, h('b', {}, m.id)))));
    openSheet('sheet-primary');
  }

  /* ----- presets ----- */
  function drawPresets() {
    const groups = presetGroups(w.presets);
    $('#presetList').replaceChildren(...(groups.length ? groups.flatMap(g => [h('p', { class: 'secthead' }, g.name), ...g.items.map(i => {
      const row = h('button', { class: 'drawer-item', onclick: () => applyPreset(i.name) }, icon('orb', 'ic sm'), i.name,
        i.active && h('small', { class: 'count' }, 'current'));
      longPress(row, () => confirmSheet('Delete preset', `Delete "${i.name}"?`, () => presetCall('delete', { name: i.name }, 'Preset deleted')));
      return row;
    })]) : [h('p', { class: 'hintline' }, 'No presets yet.')]));
  }
  async function applyPreset(name) {
    let r;
    try { r = await api.post(at(role) + '/preset/apply', { name }); } catch (err) { fail(err); return; }
    closeOverlays();
    Object.assign(values, Object.fromEntries(Object.entries(r.fields || {}).filter(([k]) => k !== 'gguf_variant').map(([k, v]) => [k, w.options.find(o => o.key === k)?.kind === 'Bool' ? boolValue(v) : text(v)])));
    w.presets = { ...w.presets, active: name };
    if (r.systemPrompt && custom) custom.systemPrompt = r.systemPrompt;
    draw();
    toast(r.model ? `This preset is for ${r.model} · Save to keep it` : `"${name}" applied · Save to keep it`);
  }
  async function presetCall(what, body, done) {
    let r;
    try { r = await api.post(at(role) + '/preset/' + what, body); } catch (err) { fail(err); return; }
    if (r.presets) w.presets = r.presets;
    toast(done);
  }
  function savePreset() {
    askName('SAVE PRESET AS', w.presets?.active || '', name => {
      if (!name) return;
      const store = () => presetCall('save', { name, fields: presetFields(w.options, values) }, 'Preset saved');
      if (presetExists(w.presets, name)) confirmSheet('Replace preset', `Replace "${name}" with these settings?`, store, 'Replace');
      else store();
    });
  }

  registerScreen('agent', {
    mount() {
      $('#agentpresets').addEventListener('click', drawPresets);
      $('#presetsave').addEventListener('click', savePreset);
      $('#view-agent .vtitle').addEventListener('click', () => {
        if (w?.custom) askName('RENAME WORKER', w.title, async title => {
          try { await api.post(at(role) + '/rename', { title }); } catch (err) { fail(err); return; }
          loadWorker();
        });
      });
      $('#workerremove').addEventListener('click', () => confirmSheet('Remove worker', `Remove "${w.title}"? Its settings go with it.`, async () => {
        try { await api.post(at(role) + '/remove'); } catch (err) { fail(err); return; }
        back();
      }, 'Remove'));
    },
    show(params) {
      if (params.role) role = params.role;
      api.get('/api/workers').then(r => { workers = r.workers || []; if (w) $('#view-agent .ms-tabs')?.replaceWith(tabRow()); }, () => {});
      models = null;
      resetScroll($('#view-agent'));
      // Only a 404 means no primary PC; a 502 (it is offline) keeps the option with a note; anything else changes nothing.
      api.get('/api/primary/models').then(() => true, e => e?.status === 404 ? false : e?.status === 502 ? 'offline' : primary)
        .then(ok => { if (primary !== ok) { primary = ok; if (w) draw(); } });
      loadWorker();
    },
  });
}
