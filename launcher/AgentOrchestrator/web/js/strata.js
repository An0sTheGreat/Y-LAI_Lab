// The drawer's Start Strata button: the PC's sidebar button (/api/strata), which always starts Strata on the primary PC.
// "Start Strata" (a sheet with Vision and Projection, the PC's last choices) -> "Starting Strata… m:ss" -> "Stop Strata" (red);
// a tap while starting or running stops it.

export const label = (state, seconds = 0) =>
  state === 'starting' ? `Starting Strata… ${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`
  : state === 'running' ? 'Stop Strata' : 'Start Strata';

// How often to ask the PC while the drawer is open: every 2 s while starting, else every 10 s.
// The Context picker's sizes as the PC's window shows them: 131072 -> "128k".
export const contextText = size => `${size / 1024}k`;

// The Model list: "Preset default" first, then the PC's models; a chosen id not in the list stays so it isn't lost.
export const modelChoices = (models = [], selected = '') => [
  ['', 'Preset default'], ...models.map(m => [m.id, m.name]),
  ...(selected && !models.some(m => m.id === selected) ? [[selected, selected]] : []),
];

export const pollEvery = state => state === 'starting' ? 2 : 10;

// The message box's line while Strata starts (as the PC's box), and when the "Strata loaded" pill shows: starting -> running.
export const startingText = seconds => `Strata is starting… ${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
export const justLoaded = (before, after) => before === 'starting' && after === 'running';
// The message box's spinner line: Strata starting, else a chat model loading on the PC ("Loading Qwen…"), else none.
export const boxLine = (state, seconds, loading) => state === 'starting' ? startingText(seconds) : loading || '';

if (typeof document !== 'undefined') {
  const { api } = await import('./api.js');
  const { fail, toast, openSheet, closeOverlays, pinned, askName, confirmSheet } = await import('./main.js');
  const { h, pickRow } = await import('./h.js');
  const { presetName } = await import('./util.js');
  const btn = document.getElementById('strata'), text = document.getElementById('stratatext');
  const vision = document.getElementById('stratavision'), projection = document.getElementById('strataprojection');
  const context = document.getElementById('stratacontext'), model = document.getElementById('stratamodel');
  let now = { state: 'off', seconds: 0 }, ticks = 0, watched = false, busy = false;
  // Each composer (Chat, Code): a spinner line while Strata starts, and the "Strata loaded" pill over its centre.
  const notes = [...document.querySelectorAll('.composer')].map(c => {
    const note = document.createElement('div'), pill = document.createElement('div');
    note.className = 'stratanote hidden';
    note.innerHTML = '<span class="spin"></span><span></span>';
    pill.className = 'strataloaded';
    pill.innerHTML = '<span class="dot"></span>Strata loaded';
    c.prepend(note);
    c.append(pill);
    return { note, pill };
  });
  let pillTimer = null;
  const showLoaded = () => {
    for (const { pill } of notes) pill.classList.add('on');
    clearTimeout(pillTimer);
    pillTimer = setTimeout(() => { for (const { pill } of notes) pill.classList.remove('on'); }, 4000);
  };

  const draw = () => {
    text.textContent = label(now.state, now.seconds);
    btn.setAttribute('aria-label', now.state === 'off' ? 'Start Strata on the primary PC' : 'Stop Strata');
    btn.querySelector('use').setAttribute('href', now.state === 'off' ? '#i-play' : '#i-stop');
    btn.classList.toggle('danger', now.state === 'running'); // running: the tap stops it, in red
    const line = boxLine(now.state, now.seconds, now.loading);
    for (const { note } of notes) {
      note.classList.toggle('hidden', !line);
      note.lastChild.textContent = line;
    }
  };
  const take = s => {
    if (justLoaded(now.state, s.state)) showLoaded();
    now = { state: s.state, seconds: s.seconds || 0, loading: s.loading || '' };
    ticks = 0;
    draw();
    last = s;
  };
  // The sheet from the PC's state, as its popover opens: the saved choices, or the preset `pick`'s.
  const preset = document.getElementById('stratapreset'), del = document.getElementById('stratadel'), engine = document.getElementById('strataengine');
  let last = null, rows = {};
  const setSeg = v => { for (const b of context.children) b.classList.toggle('on', b.dataset.segOn === String(v)); context.dataset.value = String(v ?? ''); };
  const apply = p => {
    vision.classList.toggle('on', p.vision !== false);
    projection.classList.toggle('on', p.projection !== false);
    setSeg(p.context);
    model.value = p.model ?? '';
    for (const [key, sel] of Object.entries(rows)) sel.value = p.engine?.[key] ?? '';
  };
  const fill = pick => {
    const s = last;
    if (!s) return;
    if (s.contexts?.length) // the PC's sizes (main.js lights a tapped one and keeps data-value)
      context.replaceChildren(...s.contexts.map(size => h('button', { dataset: { segOn: String(size) } }, contextText(size))));
    rows = {};
    engine.replaceChildren(...(s.engineOptions || []).map(o => {
      const { row, sel } = pickRow(o.name, o.hint, [['', o.label], ...o.values.map(v => [v, v])], '');
      rows[o.key] = sel;
      return row;
    }));
    const presets = s.presets || [];
    preset.replaceChildren(new Option('Custom', ''), ...presets.map(p => new Option(`${p.name}`, p.name)));
    preset.value = presets.some(p => p.name === pick) ? pick : '';
    const chosen = presets.find(p => p.name === preset.value);
    model.replaceChildren(...modelChoices(s.models, (chosen || s).model).map(([v, t]) => new Option(t, v)));
    apply(chosen || s);
    del.hidden = !chosen;
  };
  preset.addEventListener('change', () => fill(preset.value));
  // a choice changed by hand: Custom again, as the popover
  document.getElementById('sheet-strata').addEventListener('change', e => { if (e.target !== preset) { preset.value = ''; del.hidden = true; } });
  const shown = () => ({
    vision: vision.classList.contains('on'), projection: projection.classList.contains('on'),
    model: model.value,
    ...(Number(context.dataset.value) ? { context: Number(context.dataset.value) } : {}),
    engine: Object.fromEntries(Object.entries(rows).filter(([, sel]) => sel.value).map(([k, sel]) => [k, sel.value])),
  });
  const presetPost = async (body, reopen) => {
    try { take(await api.post('/api/strata', body)); } catch (err) { fail(err); }
    fill(reopen);
    openSheet('sheet-strata');
  };
  document.getElementById('stratasave').addEventListener('click', () => {
    const body = shown(), size = body.context || last?.context || 131072;
    askName('Save preset', presetName(preset.value, 'Flash Next', size), name => {
      if (!name) return openSheet('sheet-strata');
      const go = () => presetPost({ action: 'save', name, ...body }, name);
      if (last?.presets?.some(p => p.name === name)) confirmSheet('Replace preset', `Replace the preset ${name}?`, go, 'Replace');
      else go();
    });
  });
  del.addEventListener('click', () => {
    const name = preset.value;
    confirmSheet('Delete preset', `Delete the preset ${name}?`, () => presetPost({ action: 'delete', name }, ''));
  });
  const look = async () => { try { take(await api.get('/api/strata')); } catch { /* the next look tries again */ } };
  // Asked while the drawer shows (always when pinned) or a Chat or Code screen with its message box is open.
  const watching = () => !document.hidden && (pinned.matches || document.getElementById('drawer').classList.contains('open')
    || ['view-chat', 'view-code'].some(id => document.getElementById(id)?.classList.contains('on')));

  // Each second: the clock while starting, and a look at the PC when it is due (at once when watching begins).
  setInterval(() => {
    if (!watching()) { watched = false; return; }
    if (!watched) { watched = true; look(); return; }
    ticks++;
    if (now.state === 'starting') { now.seconds++; draw(); }
    // a Chat or Code screen asks every 2 s (a model load is short), the drawer alone as pollEvery says
    const box = ['view-chat', 'view-code'].some(id => document.getElementById(id)?.classList.contains('on'));
    if (!busy && ticks % (box ? 2 : pollEvery(now.state)) === 0) look();
  }, 1000);

  const send = async body => {
    if (busy) return;
    busy = true;
    btn.disabled = true;
    try {
      take(await api.post('/api/strata', body));
      if (body.action === 'start') toast('Starting Strata on the primary PC');
    } catch (err) { fail(err); look(); }
    finally { busy = false; btn.disabled = false; }
  };
  btn.addEventListener('click', async () => { if (now.state !== 'off') return send({ action: 'stop' }); if (!last) await look(); fill(last?.preset); openSheet('sheet-strata'); });
  for (const s of [vision, projection]) s.addEventListener('click', () => { s.classList.toggle('on'); s.dispatchEvent(new Event('change', { bubbles: true })); });
  document.getElementById('stratago').addEventListener('click', () => {
    closeOverlays();
    send({ action: 'start', preset: preset.value, ...shown() });
  });
}
