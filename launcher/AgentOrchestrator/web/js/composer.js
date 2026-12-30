// The Chat screen's composer: send (photos from the phone are uploaded as they are picked), the + sheet bound to
// GET/POST /api/composer, and / completion of the composer's skills. main.js keeps the pill's expand and fold.
// sizeBody, sizeBoxes, slashMatches and sendPayload are pure (Node tests them); the DOM part loads only in a page.
import { api } from './api.js';
import { h, icon } from './h.js';
import { aspectOptions, flipRatio } from './util.js';

/* ---------- pure ---------- */
// The / pop-up's rows for the box's text: a "/" word alone at the start (a space closes it), prefix-matched; null = closed.
// As the PC's list: its commands (GET /api/commands) first, then SKILLS by name (kind says which); favoritesOnly (Show
// Favorites) keeps only starred skills. A skill is listed as /name but inserts $name (the desktop's other skill syntax).
export function slashMatches(text, skills, favoritesOnly = false, commands = []) {
  const m = /^\/([\w.-]*)$/.exec(text);
  if (!m) return null;
  const q = m[1].toLowerCase(), fits = r => r.name.toLowerCase().startsWith(q);
  const listed = skills.filter(s => !favoritesOnly || s.favorite).slice().sort((a, b) => a.name.localeCompare(b.name, undefined, { sensitivity: 'base' }));
  return [...commands.map(c => ({ name: c.name, help: c.help, insert: '/' + c.name + ' ', kind: 'command' })).filter(fits),
    ...listed.map(s => ({ name: s.name, help: s.description || (s.on ? 'Skill, on for this turn' : 'Skill'), insert: '$' + s.name + ' ', kind: 'skill' })).filter(fits)];
}

// The / pop-up's sections for the box's text, the composer's options (null: not loaded) and the PC's commands; null = closed.
// hidden: the matching skills Show Favorites (on) leaves out.
export function slashPop(text, opts, commands) {
  const rows = opts && slashMatches(text, opts.skills, opts.favoritesOnly, commands);
  if (!rows) return null;
  const on = !!opts.favoritesOnly, skills = rows.filter(r => r.kind === 'skill');
  return { on, commands: rows.filter(r => r.kind === 'command'), skills,
    hidden: on ? slashMatches(text, opts.skills).filter(r => r.kind === 'skill').length - skills.length : 0 };
}

// Tab's next row in the / list (n rows): the first press takes the first row (Shift: the last), then each moves on, wrapping.
export const cycleIndex = (i, n, back) => i < 0 ? (back ? n - 1 : 0) : (i + (back ? -1 : 1) + n) % n;
// The picker's Repeat guard switch, on hover (the desktop's tooltip, MainWindow.TandemPicker.cs RepeatGuardTip).
const REPEAT_GUARD_TIP = 'On: when a model makes the same tool call and gets the same result more than 3 times in one reply, it is warned, '
  + 'and after 3 warnings the reply stops, so a looping model cannot run on. Off: repeated calls run freely, for work that retries the same '
  + 'step (a page still loading, a list read again). The reply\'s tool-call limit still applies.';
// Cells copied from a spreadsheet (a tab between cells, a line a row, a cell holding a line break or a quote in quotes) as a Markdown
// table, the first row its heading; null for a single column, which pastes as plain lines.
export function tableMarkdown(text) {
  const rows = [[]];
  let cell = '', quoted = false;
  for (let i = 0; i < text.length; i++) {
    const c = text[i];
    if (quoted) { if (c !== '"') cell += c; else if (text[i + 1] === '"') { cell += '"'; i++; } else quoted = false; }
    else if (c === '"' && cell === '') quoted = true;
    else if (c === '\t') { rows.at(-1).push(cell); cell = ''; }
    else if (c === '\n' || c === '\r') { if (c === '\r' && text[i + 1] === '\n') i++; rows.at(-1).push(cell); cell = ''; rows.push([]); }
    else cell += c;
  }
  rows.at(-1).push(cell);
  if (rows.length > 1 && rows.at(-1).length === 1 && !rows.at(-1)[0]) rows.pop(); // the line break after the last row
  const n = Math.max(...rows.map(r => r.length));
  if (n < 2) return null;
  const line = r => '| ' + Array.from({ length: n }, (_, i) => (r[i] ?? '').replace(/\|/g, '\\|').replace(/\r?\n/g, '<br>')).join(' | ') + ' |';
  return [line(rows[0]), '|' + ' --- |'.repeat(n), ...rows.slice(1).map(line)].join('\n');
}

// The ↑↓ swap: the ratio flipped (portrait ⇄ landscape) and the typed boxes swapped.
export const swapBody = g => ({ imageGen: { aspect: flipRatio(g.aspect), width: g.height > 0 ? g.height : 0, height: g.width > 0 ? g.width : 0 } });

// An edited size box posts that field alone (empty = 0): the server keeps the other box, so a height edit is never lost
// to an echoed effective width.
export function sizeBody(field, value) {
  const n = parseInt(value, 10);
  return { imageGen: { [field]: n > 0 ? n : 0 } };
}

// The boxes show the stored box values (0 = empty); the effective size ("1280×720") is only their placeholder.
export function sizeBoxes(g) {
  const [hintWidth = '', hintHeight = ''] = g.size ? g.size.split('×') : [];
  return { width: g.width > 0 ? String(g.width) : '', height: g.height > 0 ? String(g.height) : '', hintWidth, hintHeight };
}

// POST /api/send's body: a new chat (id null) sends id ""; null when there is nothing to send.
export function sendPayload(id, text, attachments) {
  const t = text.trim();
  return t || attachments.length ? { id: id || '', text: t, attachments } : null;
}

// The options sheet's granted tools (the open conversation's GrantedTools): a chip each, its plain name and an × that turns it
// off from the next turn. el: h (a stand-in in Node).
// The chat box picker (the PC's): a column per role of the workflow, each listing every agent; any agent can fill any role.
// key: the POST /api/composer field a pick in that column sets (worker is the Lead).
export const ROLES = { lead: ['Lead', 'worker'], partner: ['Partner', 'partner'], reviewer: ['Reviewer', 'reviewer'], implementer: ['Implementer', 'implementer'] };
export const WORKFLOW_ROLES = { solo: ['lead'], tandem: ['lead', 'partner'], dual: ['lead', 'reviewer'], tri: ['lead', 'implementer', 'reviewer'] };
const PROJECT_NOTE = {
  dual: 'Projects: the lead does the work, then the reviewer checks it.',
  tri: 'Projects: the lead plans, the implementer builds each step, the reviewer checks it.',
};

// The picker's state from GET /api/composer: the workflow, its columns, the notes under them and the purpose label.
export function pickerModel(o) {
  const workflow = o.workflow || 'solo', roles = { lead: o.worker, ...o.roles };
  // The Lead column lists the workers; the others list `agents` (the workers, plus a Reviewer's or Implementer's own worker).
  const listFor = id => id === 'lead' ? o.workers : o.agents || o.workers;
  const nameOf = r => [...o.workers, ...o.agents || []].find(w => w.role === r)?.name || r;
  const columns = WORKFLOW_ROLES[workflow].map(id => ({ id, title: ROLES[id][0], key: ROLES[id][1],
    rows: listFor(id).map(w => ({ role: w.role, name: w.name, detail: w.detail || '', engine: w.engine || '', on: w.role === roles[id], load: id === 'lead' && w.engine !== 'API' })) })); // Load: the Lead's local agents, as the PC
  const notes = [];
  const solo = workflow === 'tandem' && roles.partner === roles.lead;
  if (workflow === 'tandem') notes.push(solo ? { text: `Same agent on both sides: ${nameOf(roles.lead)} works alone.`, accent: true }
    : { text: 'Pick the same agent on both sides and the lead works alone.' });
  if (PROJECT_NOTE[workflow]) notes.push({ text: PROJECT_NOTE[workflow] });
  if (!solo) {
    const picked = WORKFLOW_ROLES[workflow].map(id => roles[id]).filter(Boolean);
    for (const r of new Set(picked.filter((r, i) => picked.indexOf(r) !== i))) notes.push({ text: `${nameOf(r)} fills more than one role: it plays each in turn.` });
  }
  return {
    workflow, columns, notes, solo,
    workflows: (o.workflows || []).filter(w => w.id !== 'tri' || o.projects),
    lead: roles.lead, partner: workflow === 'tandem' && !solo ? roles.partner : null, // the Next message switch's partner
    purposeFor: workflow === 'tandem' && !solo ? [roles.lead, roles.partner] : [roles.lead],
    purposeLabel: workflow === 'tandem' ? 'Purpose · lead and partner' : `${nameOf(roles.lead)}'s purpose`,
    chip: workflow === 'tandem' && !solo ? `${nameOf(roles.lead)} ⇄ ${nameOf(roles.partner)}` : nameOf(roles.lead) || 'Lead',
  };
}
// An engine badge's tint class: Basalt, Strata, llama.cpp or API.
export const engineClass = e => 'eng ' + (e || '').toLowerCase().replace(/[^a-z]/g, '');

export const drawGranted = (granted, set, el = h) => granted.map(g =>
  el('span', { class: 'chip' }, g.name, el('button', { class: 'x', 'aria-label': 'Turn off ' + g.name, onclick: () => set({ ungrant: g.tool }) }, '×')));

const EFFORT = { off: 'Off', minimal: 'Minimal', low: 'Low', medium: 'Medium', high: 'High', xhigh: 'Extra high', max: 'Max' };

/* ---------- the composer ---------- */
if (typeof document !== 'undefined') {
  const { fail, toast, closeOverlays, go } = await import('./main.js');
  const chat = await import('./chat.js');
  const $ = s => document.querySelector(s);
  const box = $('#chatbox'), pop = $('#skillpop'), picker = $('#photoinput'), strip = $('#attachrow'), sendBtn = $('#sendbtn');
  let opts = null, commands = [], photos = [], sending = false; // photos: {name, path, url} (path null while uploading; url: a picture's local preview)
  const drop = list => list.forEach(p => p.url && URL.revokeObjectURL(p.url)); // frees the previews

  // id: the open conversation, for its granted tools (none for a new one)
  const loadCommands = () => api.get('/api/commands').then(c => { commands = c.commands; }, () => {}); // the / list's commands: the PC's own
  loadCommands(); // once a page load, and again for another PC (ao:pc)
  const refresh = () => api.get('/api/composer' + (chat.chatId ? '?id=' + encodeURIComponent(chat.chatId) : '')).then(draw, () => {}); // quiet: the screens show the PC's own errors
  const set = body => api.post('/api/composer', { ...body, id: chat.chatId || '' }).then(draw, err => { fail(err); if (opts) draw(opts); });

  function options(sel, list, value, empty) {
    if (!list.some(([v]) => v === value)) list = [[value, value || empty], ...list];
    sel.replaceChildren(...list.map(([v, label]) => h('option', { value: v }, label)));
    sel.value = value;
  }

  function draw(o) {
    opts = o;
    document.querySelectorAll('[data-opt]').forEach(sw => sw.classList.toggle('on', !!o[sw.dataset.opt]));
    $('#visionchip').classList.toggle('on', o.vision);
    $('#researchchip').classList.toggle('on', !!o.research);
    const m = pickerModel(o), nameOf = r => o.workers.find(w => w.role === r)?.name || r;
    $('#workerchip span').textContent = m.chip;
    drawPurpose(o);
    $('#tandemrow').hidden = !m.partner; // Tandem's hand-over: only with a partner other than the lead
    if (m.partner) $('[data-tandem-next]').textContent = 'Next message: ' + nameOf(m.partner);
    $('#grantedrow').hidden = !o.granted?.length;
    $('#grantedchips').replaceChildren(...drawGranted(o.granted || [], set));
    if (!workerPop.classList.contains('hidden')) { drawWorkers(); fitPicker(); }
    $('#effortchip span').textContent = 'Effort: ' + (EFFORT[o.effort] || 'Default');
    $('#effortseg').replaceChildren(...['', ...o.efforts].map(v =>
      h('button', { class: v === o.effort ? 'on' : null, dataset: { segOn: v } }, EFFORT[v] || 'Default')));
    $('#workerchips').replaceChildren(roleColumns(m, () => {}), ...pickerNotes(m)); // the options sheet's SEND TO
    $('#skillchips').replaceChildren(...o.skills.map(s =>
      h('button', { class: s.on ? 'chip on' : 'chip', onclick: () => set({ skills: [{ name: s.name, on: !s.on }] }) }, icon('layers', 'ic sm'), ' ' + s.name)));
    const g = o.imageGen, b = sizeBoxes(g);
    drawImageModels($('#imgmodel'), g);
    drawVideo(o.videoGen);
    options($('#imgaspect'), aspectOptions(g.aspects, g.aspect), g.aspect, 'Square 1:1');
    for (const k of ['width', 'height']) {
      const el = $('#img' + k);
      el.placeholder = k === 'width' ? b.hintWidth : b.hintHeight;
      if (document.activeElement !== el) el.value = b[k];
    }
    if (document.activeElement !== $('#imgsteps')) $('#imgsteps').value = g.steps > 0 ? g.steps : '';
    $('#cimglock').classList.toggle('on', !g.unlocked);
    // Auto Aspect: the aspect and size controls give way to the Resolution menu (the chat model picks the shape)
    $('#cimgauto').classList.toggle('on', !!g.autoAspect);
    $('#imgresrow').hidden = !g.autoAspect;
    document.querySelectorAll('#sheet-tools [data-manual]').forEach(el => { el.hidden = !!g.autoAspect; });
    options($('#imgres'), (g.resolutions || []).map(r => [String(r.shortSide), r.label]), String(g.autoShortSide ?? ''), '1080p');
    $('#imgsize').textContent = g.size ? 'Makes ' + g.size : 'No image model ready';
  }

  // IMAGE GEN's Model: grouped This PC / Primary PC, as the desktop chip's dropdown
  function drawImageModels(sel, g) {
    const opt = m => h('option', { value: m.id }, m.note ? `${m.name} · ${m.note}` : m.name);
    const mine = g.models.filter(m => !m.primary), theirs = g.models.filter(m => m.primary);
    const kids = theirs.length ? [h('optgroup', { label: 'This PC' }, ...mine.map(opt)), h('optgroup', { label: 'Primary PC' }, ...theirs.map(opt))] : mine.map(opt);
    if (!g.models.some(m => m.id === g.model)) kids.unshift(h('option', { value: g.model }, g.model || 'Pick a model'));
    sel.replaceChildren(...kids);
    sel.value = g.model;
  }

  // VIDEO GEN: the desktop chip's Video column (the PC's Video Generation settings)
  function drawVideo(v) {
    $('#cvidrow').hidden = !v;
    if (!v) return;
    $('#cvidchats').classList.toggle('on', !!v.chats);
    options($('#cvidmodel'), v.models.map(m => [m.id, m.name]), v.model, 'LTX 2.5');
    for (const [el, min, max, val] of [[$('#cvidmp'), v.minMegapixels, v.maxMegapixels, v.megapixels], [$('#cvidsec'), v.minSeconds, v.maxSeconds, v.seconds]]) {
      Object.assign(el, { min, max });
      if (document.activeElement !== el) el.value = val;
    }
    $('#cvidqtext').textContent = `${Number(v.megapixels).toFixed(2)} MP · about ${v.size}`;
    $('#cvidstext').textContent = `${v.seconds} s`;
    $('#cvidsplit').classList.toggle('on', !!v.split);
    $('#cvidtwos').classList.toggle('on', !!v.onTwos);
    $('#cvidmode').querySelectorAll('button').forEach(b => b.classList.toggle('on', b.dataset.mode === v.mode));
    const fps = $('#cvidfps');
    fps.disabled = !!v.fpsLocked; // MiniMax H3: always 24 fps
    if (document.activeElement !== fps) fps.value = v.fps;
    $('#cvidftext').textContent = v.fpsLocked ? '24 fps (MiniMax H3\'s own)' : `${v.fps} fps`;
    $('#cvidvram').textContent = v.vram?.text || '';
    $('#cviddot').className = 'vramdot ' + (v.vram?.band || '');
    $('#cviddot').hidden = !v.vram?.band;
  }

  // The options sheet's Purpose: what the Chat worker is for (its tools, prompt and sampling, as Settings > Agents sets it).
  // A pick saves it for that worker on the PC. Code's sheet hides it: Code's lead is another worker.
  function drawPurpose(o) {
    const w = o.workers.find(x => x.role === o.worker), pick = $('#purposepick');
    $('#purposerow').hidden = !w || !o.purposes?.length;
    if (!w || !o.purposes?.length) return;
    $('[data-purpose-for]').textContent = w.name;
    pick.replaceChildren(...o.purposes.map(p => h('option', { value: p.id }, p.name)));
    pick.value = w.purpose || '';
    $('[data-purpose-desc]').textContent = o.purposes.find(p => p.id === pick.value)?.description || '';
  }
  $('#purposepick').addEventListener('change', async e => {
    const w = opts?.workers.find(x => x.role === opts.worker);
    if (!w) return;
    try { await api.post('/api/worker/' + encodeURIComponent(w.role) + '/save', { fields: {}, purpose: e.target.value }); }
    catch (err) { fail(err); }
    refresh();
  });

  // The agent chip's menu: the composer's workers, the current one ticked; a pick sets it for the next send.
  const workerPop = $('#workerpop');
  // A column per role (Tri-Model's three stack on a phone: styles.css), each agent a row: check, name, model, engine badge.
  // A pick keeps the menu open (another column may want one too).
  const roleColumns = m => h('div', { class: 'rolecols', dataset: { n: String(m.columns.length) } }, ...m.columns.map(c => h('div', { class: 'rolecol' },
    h('p', { class: 'rolehead' }, c.title), ...c.rows.map(r =>
      h('div', { class: 'rolerow' + (r.on ? ' on' : '') },
        h('button', { class: 'rolepick', role: 'menuitemradio', 'aria-checked': String(r.on), onclick: () => { if (!r.on) set({ [c.key]: r.role }); } },
          h('span', { class: 'rolecheck' }, r.on ? icon('check', 'ic sm') : null),
          h('span', { class: 'roletext' }, h('b', null, r.name), r.detail ? h('small', null, r.detail) : null),
          r.engine ? h('span', { class: engineClass(r.engine) }, r.engine) : null),
        r.load ? h('button', { class: 'roleload', 'aria-label': 'Load ' + r.name, title: 'Load', onclick: () => loadAgent(r) }, icon('download', 'ic sm')) : null)))));
  // Load: the PC starts loading the agent's model (202); a busy PC (a reply, a run or another load) answers 409, shown as it says.
  const loadAgent = r => api.post('/api/worker/' + encodeURIComponent(r.role) + '/load', {}).then(() => toast('Loading ' + r.name + '…'), fail);
  const pickerNotes = m => m.notes.map(n => h('p', { class: 'rolenote' + (n.accent ? ' accent' : '') }, n.text));
  const toggle = (on, label, onclick) => h('button', { class: 'switch sm' + (on ? ' on' : ''), 'aria-label': label, onclick });
  const pickSection = (label, ...kids) => h('div', { class: 'picksect' }, label ? h('p', { class: 'rolehead' }, label) : null, ...kids);

  function drawWorkers() {
    const o = opts, m = pickerModel(o), nameOf = r => [...o.workers, ...o.agents || []].find(w => w.role === r)?.name || r;
    const lead = o.workers.find(w => w.role === m.lead);
    const seg = h('div', { class: 'wfseg', role: 'radiogroup', 'aria-label': 'Workflow' }, ...m.workflows.map(w =>
      h('span', { class: w.id === m.workflow ? 'on' : null, role: 'radio', tabindex: '0', title: w.hint || null, 'aria-checked': String(w.id === m.workflow),
        onclick: () => { if (w.id !== m.workflow) set({ workflow: w.id }); },
        onkeydown: e => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); e.currentTarget.click(); } } }, w.name)));
    workerPop.replaceChildren(
      m.workflows.length ? pickSection('Workflow', seg, m.workflow === 'tandem' ? h('div', { class: 'pickline' },
        h('span', null, h('b', null, 'Automatic swaps'), ' · the partner takes over when the lead is stuck'),
        toggle(o.tandemAuto, 'Automatic swaps', () => set({ tandemAuto: !o.tandemAuto }))) : null) : null,
      pickSection(null, roleColumns(m), ...pickerNotes(m), m.partner ? h('div', { class: 'pickline' },
        h('span', null, 'Next message goes to ', h('b', null, nameOf(m.partner))),
        toggle(o.tandemNext, 'Next message on the partner', () => set({ tandemNext: !o.tandemNext }))) : null),
      lead && o.purposes?.length ? pickSection(m.purposeLabel, h('div', { class: 'purposechips' }, ...o.purposes.map(p =>
        h('button', { class: 'pchip' + (p.id === (lead.purpose || '') ? ' on' : ''), title: p.description || null, onclick: () => pickPurpose(m, p.id) }, p.name)))) : null,
      pickSection(null, h('div', { class: 'pickline', title: REPEAT_GUARD_TIP },
        h('span', null, h('b', null, 'Repeat guard'), ' · stops a model repeating the same call'),
        toggle(o.repeatGuard !== false, 'Repeat guard', () => set({ repeatGuard: o.repeatGuard === false })))),
      h('button', { class: 'pickfoot', onclick: () => { workerPop.classList.add('hidden'); go('agent', { role: m.lead }); } }, 'Model settings…'));
  }
  // The menu's height: all of it when the screen has room, else the room there is (it scrolls). A new chat on a large screen
  // (the box centred) moves the box down by that height so the menu and the box are centred together (styles.css .picking).
  function fitPicker() {
    const view = workerPop.closest('.view'), footer = workerPop.parentElement, open = !workerPop.classList.contains('hidden');
    const centre = open && view.classList.contains('fresh') && document.body.classList.contains('pinned') && matchMedia('(orientation: landscape)').matches;
    view.classList.toggle('picking', centre);
    if (!open) return;
    const wrap = footer.querySelector('.inputwrap'); // the box's own edges (a new chat's box is narrower than the screen)
    Object.assign(workerPop.style, { left: wrap.offsetLeft + 'px', right: footer.clientWidth - wrap.offsetLeft - wrap.offsetWidth + 'px', maxHeight: 'none' });
    const full = workerPop.offsetHeight, head = view.querySelector('.vhead').getBoundingClientRect().bottom;
    const room = centre ? view.getBoundingClientRect().bottom - head - footer.offsetHeight - 16 : footer.getBoundingClientRect().top - head - 4;
    const fit = Math.max(160, Math.min(full, room));
    workerPop.style.maxHeight = fit + 'px';
    view.style.setProperty('--pickh', fit + 'px');
  }
  new MutationObserver(fitPicker).observe(workerPop, { attributes: true, attributeFilter: ['class'] }); // opened or closed, from wherever
  addEventListener('resize', () => { if (!workerPop.classList.contains('hidden')) fitPicker(); });

  // A purpose chip: saved for the lead (and in Tandem the partner too), as Settings > Agents saves it.
  async function pickPurpose(m, purpose) {
    try { for (const role of new Set(m.purposeFor)) await api.post('/api/worker/' + encodeURIComponent(role) + '/save', { fields: {}, purpose }); }
    catch (err) { fail(err); }
    refresh();
  }
  $('#workerchip').addEventListener('click', async e => {
    e.stopPropagation();
    $('#effortpop').classList.add('hidden');
    if (!workerPop.classList.contains('hidden')) { workerPop.classList.add('hidden'); return; }
    if (!opts) await refresh();
    if (!opts) return;
    drawWorkers(); // at once (the box stays open while the menu is: main.js collapse), then as the PC has it now
    workerPop.classList.remove('hidden');
    if (workerPop.closest('.view').classList.contains('fresh')) document.activeElement?.blur(); // a new chat: the keyboard goes, the menu gets the room
    refresh(); // the desktop may have changed the target meanwhile: draw redraws the open menu
  });
  // The effort chip's menu, as the agent chip's: Default and the levels the target takes, the current one ticked.
  const effortPop = $('#effortpop');
  $('#effortchip').addEventListener('click', async e => {
    e.stopPropagation();
    workerPop.classList.add('hidden');
    if (!effortPop.classList.contains('hidden')) { effortPop.classList.add('hidden'); return; }
    await refresh();
    if (!opts) return;
    effortPop.replaceChildren(h('p', { class: 'skillpop-head' }, 'Effort'), ...['', ...opts.efforts].map(v =>
      h('button', { class: v === opts.effort ? 'on' : null, role: 'menuitem', onclick: () => { effortPop.classList.add('hidden'); if (v !== opts.effort) set({ effort: v }); } },
        h('b', null, EFFORT[v] || 'Default'), ...(v === opts.effort ? [icon('check', 'ic sm')] : []))));
    effortPop.classList.remove('hidden');
  });
  document.addEventListener('click', e => {
    if (!workerPop.contains(e.target)) workerPop.classList.add('hidden');
    if (!effortPop.contains(e.target)) effortPop.classList.add('hidden');
  });

  function drawStrip() {
    strip.classList.toggle('hidden', !photos.length);
    const x = p => h('button', { class: 'x', 'aria-label': 'Remove ' + p.name, onclick: () => { drop([p]); photos = photos.filter(y => y !== p); drawStrip(); } }, '×');
    strip.replaceChildren(...photos.map(p => p.url // a picture: its thumbnail, dimmed while it uploads (as on the PC)
      ? h('span', { class: 'thumb' + (p.path ? '' : ' busy'), title: p.name }, h('img', { src: p.url, alt: p.name }), x(p))
      : h('span', { class: 'chip' }, icon('image', 'ic sm'), p.path ? ' ' + p.name : ` Uploading ${p.name}…`, x(p))));
  }

  function upload(files) {
    for (const f of files) {
      if (f.size > 25 * 1024 * 1024) { toast('That file is over 25 MB'); continue; }
      const p = { name: f.name || 'photo', path: null, url: f.type?.startsWith('image/') ? URL.createObjectURL(f) : null };
      photos.push(p);
      api.upload(f).then(path => { p.path = path; }, err => { drop([p]); photos = photos.filter(x => x !== p); fail(err); }).finally(drawStrip);
    }
    drawStrip();
  }

  // The / list: the PC's commands, then SKILLS (FAVORITE SKILLS with Show Favorites on), and the Show Favorites chip at the bottom left.
  let cyc = -1; // the row Tab last wrote into the box; -1 until Tab is pressed (typing redraws the list and resets it)
  function drawPop() {
    cyc = -1;
    if (!commands.length) loadCommands(); // the first fetch failed: try again, the next keystroke redraws
    const p = slashPop(box.value, opts, commands);
    pop.classList.toggle('hidden', !p || !p.commands.length && !p.skills.length && !p.on);
    if (!p) return;
    const { on, skills, hidden } = p;
    const pick = r => h('button', { 'data-insert': r.insert, onclick: () => { box.value = r.insert; box.focus(); box.dispatchEvent(new Event('input')); } }, h('b', null, '/' + r.name), h('small', null, r.help));
    const favs = h('button', { class: 'chip skillfav' + (on ? ' on' : ''), 'aria-pressed': String(on),
      onpointerdown: e => e.preventDefault(), // the box keeps its focus (and the list stays)
      onclick: () => set({ favoritesOnly: !on }).then(drawPop) }, icon('star', 'ic sm'), ' Show Favorites');
    pop.replaceChildren(
      ...(p.commands.length ? [h('p', { class: 'skillpop-head' }, 'Commands'), ...p.commands.map(pick)] : []),
      ...(skills.length ? [h('p', { class: 'skillpop-head' }, on ? 'Favorite skills' : 'Skills'), ...skills.map(pick)]
        : on ? [h('p', { class: 'skillpop-none' }, opts.skills.some(s => s.favorite) ? `No favourite matches (${hidden} other skill${hidden === 1 ? '' : 's'})` : 'No favourites yet: star skills on the Skills page')] : []),
      h('div', { class: 'skillpop-foot' }, favs));
  }

  // The Chat screen's box (with its photos), or the Code screen's (code.js: chat.chatId is its conversation then).
  async function send(box = $('#chatbox'), sendBtn = $('#sendbtn')) {
    if (sending) return;
    const own = box.id === 'chatbox';
    if (own && photos.some(p => !p.path)) { toast('The photos are still uploading'); return; }
    const body = sendPayload(chat.chatId, box.value, own ? photos.map(p => p.path) : []);
    if (!body) return;
    sending = sendBtn.disabled = true;
    chat.outgoing(body.id, body.text, body.attachments);
    // Emptied as it is sent: the PC can take a while to answer (a worker's model loading first), and what is typed or attached
    // meanwhile is the next message's, so the answer never clears the box. A failed send puts this one back.
    const sentText = box.value, sentPhotos = own ? photos : [];
    box.value = '';
    box.dispatchEvent(new Event('input'));
    if (own) { photos = []; drawStrip(); }
    let ok = false, r = null;
    try {
      r = await api.post('/api/send', body);
      ok = true;
      drop(sentPhotos);
      if (!body.id && r?.id) chat.follow(r.id);
    } catch (err) {
      fail(err);
      if (!box.value.trim()) { box.value = sentText; box.dispatchEvent(new Event('input')); }
      if (own) { photos = [...sentPhotos, ...photos]; drawStrip(); }
    } finally { sending = sendBtn.disabled = false; chat.sent(ok, !!r?.queued, r?.notice); }
  }

  box.addEventListener('input', drawPop);
  box.addEventListener('focus', () => { if (!opts) refresh(); });
  box.addEventListener('keydown', e => {
    const rows = pop.classList.contains('hidden') ? [] : [...pop.querySelectorAll('button[data-insert]')];
    if (e.key === 'Tab' && rows.length) { // cycles: the row is written into the box ("/name"), the list stays; Enter then picks it
      e.preventDefault();
      cyc = cycleIndex(cyc, rows.length, e.shiftKey);
      rows.forEach((b, i) => b.classList.toggle('hl', i === cyc));
      rows[cyc].scrollIntoView({ block: 'nearest' });
      box.value = '/' + rows[cyc].dataset.insert.trim().slice(1); // not an input event: the list keeps its rows
      return;
    }
    if (e.key !== 'Enter' || e.shiftKey || e.isComposing) return;
    e.preventDefault();
    const row = rows[Math.max(cyc, 0)];
    if (row) row.click(); else send();
  });
  sendBtn.addEventListener('click', () => send());
  const codeBox = $('#codebox'), codeSend = $('#codesend');
  codeSend.addEventListener('click', () => send(codeBox, codeSend));
  codeBox.addEventListener('keydown', e => { if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) { e.preventDefault(); send(codeBox, codeSend); } });
  // Cells pasted from a spreadsheet (Excel and Sheets put a table in the copy's HTML) go in as a Markdown table, on lines of its own.
  const pasteTable = e => {
    const md = /<table/i.test(e.clipboardData.getData('text/html')) && tableMarkdown(e.clipboardData.getData('text/plain'));
    if (!md) return;
    e.preventDefault();
    const el = e.target, before = el.value.slice(0, el.selectionStart);
    el.setRangeText((before && !before.endsWith('\n') ? '\n' : '') + md + '\n', el.selectionStart, el.selectionEnd, 'end');
    el.dispatchEvent(new Event('input'));
  };
  box.addEventListener('paste', e => {
    const files = [...e.clipboardData.files]; // a copied picture (a screenshot) or files copied in Explorer: attached, as the PC's Ctrl+V
    if (!files.length) return pasteTable(e);
    e.preventDefault();
    upload(files);
  });
  codeBox.addEventListener('paste', pasteTable);
  // Files dropped anywhere on the Chat screen are attached (the PC's own chat does the same; in Remote mode this page runs in the
  // window, so a file from this computer goes up to the PC the chat runs on). The screen dims under "Drop files here" meanwhile.
  const chatView = $('#view-chat'), dragged = e => [...e.dataTransfer.types].includes('Files');
  let depth = 0; // enter/leave fire for every child crossed: shown while any is under the pointer
  chatView.addEventListener('dragenter', e => { if (dragged(e)) { depth++; chatView.classList.add('dropping'); } });
  chatView.addEventListener('dragleave', e => { if (dragged(e) && --depth <= 0) { depth = 0; chatView.classList.remove('dropping'); } });
  chatView.addEventListener('dragover', e => { if (dragged(e)) { e.preventDefault(); e.dataTransfer.dropEffect = 'copy'; } });
  chatView.addEventListener('drop', e => {
    depth = 0;
    chatView.classList.remove('dropping');
    if (!dragged(e)) return;
    e.preventDefault();
    upload([...e.dataTransfer.files]);
  });
  document.addEventListener('click', e => {
    if (!e.target.closest('[data-sheet="sheet-tools"]')) return;
    $('#purposerow').classList.toggle('incode', !!e.target.closest('#view-code'));
    refresh();
  });
  document.querySelectorAll('[data-opt]').forEach(sw => sw.addEventListener('click', () => opts && set({ [sw.dataset.opt]: !opts[sw.dataset.opt] })));
  $('#visionchip').addEventListener('click', () => opts && set({ vision: !opts.vision }));
  $('#researchchip').addEventListener('click', () => opts && set({ research: !opts.research })); // on turns Search on too (the PC)
  $('#effortseg').addEventListener('change', e => set({ effort: e.currentTarget.dataset.value }));
  $('#imgmodel').addEventListener('change', e => set({ imageGen: { model: e.target.value } }));
  $('#imgaspect').addEventListener('change', e => set({ imageGen: { aspect: e.target.value } }));
  $('#cvidchats').addEventListener('click', () => opts?.videoGen && set({ videoGen: { chats: !opts.videoGen.chats } }));
  $('#cvidmodel').addEventListener('change', e => set({ videoGen: { model: e.target.value } }));
  $('#cvidmp').addEventListener('input', e => { $('#cvidqtext').textContent = `${Number(e.target.value).toFixed(2)} MP`; });
  $('#cvidmp').addEventListener('change', e => set({ videoGen: { megapixels: Number(e.target.value) } }));
  $('#cvidsec').addEventListener('input', e => { $('#cvidstext').textContent = `${e.target.value} s`; });
  $('#cvidsec').addEventListener('change', e => set({ videoGen: { seconds: parseInt(e.target.value, 10) } }));
  $('#cvidsplit').addEventListener('click', () => opts?.videoGen && set({ videoGen: { split: !opts.videoGen.split } }));
  $('#cvidtwos').addEventListener('click', () => opts?.videoGen && set({ videoGen: { onTwos: !opts.videoGen.onTwos } }));
  $('#cvidmode').addEventListener('click', e => { const m = e.target.closest('button')?.dataset.mode; if (m && m !== opts?.videoGen?.mode) set({ videoGen: { mode: m } }); });
  $('#cvidfps').addEventListener('input', e => { $('#cvidftext').textContent = `${e.target.value} fps`; });
  $('#cvidfps').addEventListener('change', e => set({ videoGen: { fps: parseInt(e.target.value, 10) } }));
  $('#imgwidth').addEventListener('change', e => set(sizeBody('width', e.target.value)));
  $('#imgheight').addEventListener('change', e => set(sizeBody('height', e.target.value)));
  $('#imgsteps').addEventListener('change', e => set({ imageGen: { steps: parseInt(e.target.value, 10) || 0 } }));
  $('#cimglock').addEventListener('click', () => opts && set({ imageGen: { unlocked: !opts.imageGen.unlocked } }));
  $('#cimgauto').addEventListener('click', () => opts && set({ imageGen: { autoAspect: !opts.imageGen.autoAspect } }));
  $('#imgres').addEventListener('change', e => set({ imageGen: { autoShortSide: parseInt(e.target.value, 10) } }));
  $('#cimgswap').addEventListener('click', () => opts && set(swapBody(opts.imageGen)));
  $('#photobtn').addEventListener('click', () => { closeOverlays(); picker.click(); });
  picker.addEventListener('change', () => { upload([...picker.files]); picker.value = ''; });
  // Camera: capture="environment" opens the back camera on a phone or iPad; a computer shows its file picker instead.
  const camera = $('#camerainput');
  document.querySelectorAll('[data-camera]').forEach(b => b.addEventListener('click', () => { closeOverlays(); camera.click(); }));
  camera.addEventListener('change', () => { upload([...camera.files]); camera.value = ''; });
  // A PC switch (main.js usePc): the options and the uploaded photos belong to the old PC.
  document.addEventListener('ao:pc', () => { opts = null; commands = []; loadCommands(); drop(photos); photos = []; drawStrip(); });
  refresh();
}
