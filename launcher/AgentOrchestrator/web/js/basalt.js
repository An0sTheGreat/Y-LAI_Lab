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

if (typeof document !== 'undefined') {
  const { api } = await import('./api.js');
  const { fail, toast, openSheet, closeOverlays, pinned } = await import('./main.js');
  const btn = document.getElementById('basalt'), text = document.getElementById('basalttext');
  const model = document.getElementById('basaltmodel'), vision = document.getElementById('basaltvision');
  const context = document.getElementById('basaltcontext'), go = document.getElementById('basaltgo');
  const none = document.getElementById('basaltnone');
  let now = { state: 'off', seconds: 0 }, ticks = 0, watched = false, busy = false;

  const draw = () => {
    text.textContent = label(now.state, now.seconds);
    btn.setAttribute('aria-label', now.state === 'off' ? 'Start Basalt on the primary PC' : 'Stop Basalt');
    btn.querySelector('use').setAttribute('href', now.state === 'off' ? '#i-play' : '#i-stop');
    btn.classList.toggle('danger', now.state === 'running');
  };
  const take = s => {
    now = { state: s.state, seconds: s.since || 0 };
    ticks = 0;
    draw();
    const packs = s.packs || [];
    none.hidden = packs.length > 0;
    go.disabled = !packs.length;
    // keep the phone's pick while the sheet is open and still valid; else the PC's pack
    const keep = model.value && packs.some(p => p.path === model.value) ? model.value : s.pack;
    model.replaceChildren(...packs.map(p => Object.assign(document.createElement('option'), { value: p.path, textContent: p.name })));
    if (packs.some(p => p.path === keep)) model.value = keep;
    vision.classList.toggle('on', s.vision !== false);
    if (s.contexts?.length)
      context.replaceChildren(...s.contexts.map(size => {
        const b = document.createElement('button');
        b.textContent = contextText(size);
        b.dataset.segOn = String(size);
        b.classList.toggle('on', size === s.context);
        return b;
      }));
    context.dataset.value = String(s.context ?? '');
  };
  const look = async () => { try { take(await api.get('/api/basalt')); } catch { /* the next look tries again */ } };
  const watching = () => !document.hidden && (pinned.matches || document.getElementById('drawer').classList.contains('open'));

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
  btn.addEventListener('click', () => now.state === 'off' ? openSheet('sheet-basalt') : send({ action: 'stop' }));
  vision.addEventListener('click', () => vision.classList.toggle('on'));
  go.addEventListener('click', () => {
    closeOverlays();
    const size = Number(context.dataset.value);
    send({ action: 'start', pack: model.value, vision: vision.classList.contains('on'), ...(size ? { context: size } : {}) });
  });
}
