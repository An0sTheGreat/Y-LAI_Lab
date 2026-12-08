// The drawer's Start Basalt button: the PC's Basalt button (/api/basalt), which always starts Basalt on the primary PC.
// "Start Basalt" (a sheet with Model, Vision and Context) -> "Starting Basalt… m:ss" -> "Stop Basalt" (red);
// a tap while starting or running stops it.

export const label = (state, seconds = 0) =>
  state === 'starting' ? `Starting Basalt… ${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`
  : state === 'running' ? 'Stop Basalt' : 'Start Basalt';

// How often to ask the PC while the drawer is open: every 2 s while starting, else every 10 s.
export const pollEvery = state => state === 'starting' ? 2 : 10;
// The Context picker's sizes as the PC's window shows them: 131072 -> "128k".
export const contextText = size => `${size / 1024}k`;
// The Uncensored row: on the PC that runs Basalt (engine rows shown), for a pack with its refusal file there.
export const uncensoredShown = (engine, pack) => !!(engine && pack?.refusal);

if (typeof document !== 'undefined') {
  const { api } = await import('./api.js');
  const { fail, toast, openSheet, closeOverlays, pinned, askName, confirmSheet } = await import('./main.js');
  const { h, pickRow } = await import('./h.js');
  const { presetName, kvPick, guardCap } = await import('./util.js');
  const $ = id => document.getElementById(id);
  const btn = $('basalt'), text = $('basalttext'), model = $('basaltmodel'), vision = $('basaltvision');
  const unc = $('basaltuncensored'), uncRow = $('basaltuncrow');
  const context = $('basaltcontext'), go = $('basaltgo'), none = $('basaltnone');
  const preset = $('basaltpreset'), del = $('basaltdel'), engine = $('basaltengine'), save = $('basaltsave');
  let now = { state: 'off', seconds: 0 }, ticks = 0, watched = false, busy = false, last = null, rows = null;

  const draw = () => {
    text.textContent = label(now.state, now.seconds);
    btn.setAttribute('aria-label', now.state === 'off' ? 'Start Basalt on the primary PC' : 'Stop Basalt');
    btn.querySelector('use').setAttribute('href', now.state === 'off' ? '#i-play' : '#i-stop');
    btn.classList.toggle('danger', now.state === 'running');
  };
  // A look only keeps the PC's state; the sheet is filled as it opens (a look while it is open would undo the picks).
  const take = s => {
    now = { state: s.state, seconds: s.since || 0 };
    ticks = 0;
    draw();
    last = s;
  };
  const pack = () => (last?.packs || []).find(p => p.path === model.value);
  const setSeg = v => { for (const b of context.children) b.classList.toggle('on', b.dataset.segOn === String(v)); context.dataset.value = String(v ?? ''); };
  const fillKv = want => {
    const formats = pack()?.kv || ['int8'];
    rows.kv.replaceChildren(...formats.map(f => new Option(f, f)));
    rows.kv.value = kvPick(formats, want);
  };
  // the engine rows, as the popover's (none on a connected PC: the primary's own are used)
  const buildRows = s => {
    const l = s.lists, n = v => [v, v === 0 ? 'Off' : String(v)];
    const r = {
      kv: pickRow('KV', "The conversation memory's format: int8 is the usual; fp16 is exact but twice the size", [], ''),
      kvResident: pickRow('KV resident', 'Conversation memory kept on the graphics card; the rest waits in RAM. Off lets it grow into the experts\' room, which long chats can run out of',
        l.kvResident.map(c => [c, c === 0 ? 'Off' : `${c / 1024}K`]), 0),
      spec: pickRow('Spec', 'Words drafted ahead each step; Off leaves it to the engine', l.spec.map(n), 0),
      oneAtATime: pickRow('One at a time', 'On: one reply at a time, a little faster; others wait. Off: the phone and other PCs are answered alongside', [['true', 'On'], ['false', 'Off']], 'true'),
      ramReserve: pickRow('RAM reserve', 'RAM kept free for other programs; replies stop when free RAM stays under it. Off: never stopped, as Strata',
        l.ramReserve.map(m => [m, m === 0 ? 'Off' : `${m / 1024} GB`]), 0),
      residentGib: pickRow('RAM for experts', "The most RAM the experts' copy takes. Auto: the engine plans it from the free RAM", l.residentGib.map(g => [g, g === 0 ? 'Auto' : `${g} GB`]), 0),
      vramReserve: pickRow('VRAM reserve', "VRAM kept free beside the model for the desktop to grow into. Default: the engine's 700 MiB", l.vramReserve.map(m => [m, m === 0 ? 'Default' : `${m} MiB`]), 0),
    };
    engine.replaceChildren(h('p', { class: 'secthead' }, 'Engine'), ...Object.values(r).map(x => x.row));
    rows = Object.fromEntries(Object.entries(r).map(([k, x]) => [k, x.sel]));
    // the RAM guard off needs a cap on the experts' RAM: Auto then takes 35 GB, as the popover
    const guard = () => { rows.residentGib.value = String(guardCap(Number(rows.ramReserve.value), Number(rows.residentGib.value), l.guardOffCap)); };
    rows.ramReserve.addEventListener('change', guard);
    rows.residentGib.addEventListener('change', guard);
  };
  const setEngine = e => {
    if (!rows || !e) return;
    fillKv(e.kv);
    for (const k of ['kvResident', 'spec', 'ramReserve', 'residentGib', 'vramReserve']) rows[k].value = String(e[k]);
    rows.oneAtATime.value = String(e.oneAtATime);
    rows.residentGib.value = String(guardCap(e.ramReserve, e.residentGib, last.lists.guardOffCap));
  };
  const fill = pick => {
    const s = last;
    if (!s) return;
    const packs = s.packs || [];
    none.hidden = packs.length > 0;
    go.disabled = !packs.length;
    model.replaceChildren(...packs.map(p => new Option(p.name, p.path)));
    if (s.contexts?.length) context.replaceChildren(...s.contexts.map(size => h('button', { dataset: { segOn: String(size) } }, contextText(size))));
    if (s.engine) buildRows(s); else { rows = null; engine.replaceChildren(); }
    save.hidden = !s.engine;
    const presets = s.presets || [];
    preset.replaceChildren(new Option('Custom', ''), ...presets.map(p => new Option(p.name, p.name)));
    preset.value = presets.some(p => p.name === pick) ? pick : '';
    const chosen = presets.find(p => p.name === preset.value);
    del.hidden = !chosen || !s.engine; // a connected PC lists the primary's and can't change them
    const from = chosen || { pack: s.pack, vision: s.vision, uncensored: s.uncensored, context: s.context, engine: s.saved };
    if (packs.some(p => p.path === from.pack)) model.value = from.pack;
    vision.classList.toggle('on', from.vision !== false);
    unc.classList.toggle('on', from.uncensored === true);
    uncRow.hidden = !uncensoredShown(s.engine, pack());
    setSeg(from.context);
    setEngine(from.engine || s.saved);
  };
  preset.addEventListener('change', () => fill(preset.value));
  // Custom on another model: its family's engine settings, as the popover
  model.addEventListener('change', () => { uncRow.hidden = !uncensoredShown(last?.engine, pack()); if (rows) { if (pack()?.defaults) setEngine(pack().defaults); else fillKv(rows.kv.value); } });
  // a choice changed by hand: Custom again
  $('sheet-basalt').addEventListener('change', e => { if (e.target !== preset) { preset.value = ''; del.hidden = true; } });

  const look = async () => { try { take(await api.get('/api/basalt')); } catch { /* the next look tries again */ } };
  const watching = () => !document.hidden && (pinned.matches || $('drawer').classList.contains('open'));

  // Each second: the clock while starting, and a look at the PC when it is due (at once when watching begins).
  setInterval(() => {
    if (!watching()) { watched = false; return; }
    if (!watched) { watched = true; look(); return; }
    ticks++;
    if (now.state === 'starting') { now.seconds++; draw(); }
    if (!busy && ticks % pollEvery(now.state) === 0) look();
  }, 1000);

  const send = async body => {
    if (busy) return;
    busy = true;
    btn.disabled = true;
    try {
      take(await api.post('/api/basalt', body));
      if (body.action === 'start') toast('Starting Basalt on the primary PC');
    } catch (err) { fail(err); look(); }
    finally { busy = false; btn.disabled = false; }
  };
  const shown = () => ({
    pack: model.value, vision: vision.classList.contains('on'),
    ...(Number(context.dataset.value) ? { context: Number(context.dataset.value) } : {}),
    ...(rows ? {
      kv: rows.kv.value, oneAtATime: rows.oneAtATime.value === 'true', uncensored: unc.classList.contains('on'),
      ...Object.fromEntries(['kvResident', 'spec', 'ramReserve', 'residentGib', 'vramReserve'].map(k => [k, Number(rows[k].value)])),
    } : {}),
  });
  const presetPost = async (body, reopen) => {
    try { take(await api.post('/api/basalt', body)); } catch (err) { fail(err); }
    fill(reopen);
    openSheet('sheet-basalt');
  };
  // the sheet opens with a fresh look at the PC (its packs and presets), so a first tap never shows an empty list
  btn.addEventListener('click', async () => {
    if (now.state !== 'off') return send({ action: 'stop' });
    if (!last) await look();
    fill(preset.value || last?.preset);
    openSheet('sheet-basalt');
  });
  for (const sw of [vision, unc]) sw.addEventListener('click', () => { sw.classList.toggle('on'); sw.dispatchEvent(new Event('change', { bubbles: true })); });
  save.addEventListener('click', () => {
    const body = shown(), size = body.context || last?.context || 131072;
    askName('Save preset', presetName(preset.value, pack()?.name || 'Basalt', size), name => {
      if (!name) return openSheet('sheet-basalt');
      const go = () => presetPost({ action: 'save', name, ...body }, name);
      if (last?.presets?.some(p => p.name === name)) confirmSheet('Replace preset', `Replace the preset ${name}?`, go, 'Replace');
      else go();
    });
  });
  del.addEventListener('click', () => {
    const name = preset.value;
    confirmSheet('Delete preset', `Delete the preset ${name}?`, () => presetPost({ action: 'delete', name }, ''));
  });
  go.addEventListener('click', () => {
    closeOverlays();
    send(preset.value ? { action: 'start', preset: preset.value } : { action: 'start', ...shown() });
  });
}
