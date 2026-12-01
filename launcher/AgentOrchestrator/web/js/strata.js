// The drawer's Start Strata button: the PC's sidebar button (/api/strata), which always starts Strata on the primary PC.
// "Start Strata" -> "Starting Strata… m:ss" -> "Strata running"; a tap while starting or running stops it.

export const label = (state, seconds = 0) =>
  state === 'starting' ? `Starting Strata… ${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`
  : state === 'running' ? 'Strata running' : 'Start Strata';

// How often to ask the PC while the drawer is open: every 2 s while starting, else every 10 s.
export const pollEvery = state => state === 'starting' ? 2 : 10;

if (typeof document !== 'undefined') {
  const { api } = await import('./api.js');
  const { fail, toast } = await import('./main.js');
  const btn = document.getElementById('strata'), text = document.getElementById('stratatext');
  let now = { state: 'off', seconds: 0 }, ticks = 0, timer = null, busy = false;

  const draw = () => {
    text.textContent = label(now.state, now.seconds);
    btn.setAttribute('aria-label', now.state === 'off' ? 'Start Strata on the primary PC' : 'Stop Strata');
    btn.querySelector('use').setAttribute('href', now.state === 'off' ? '#i-play' : '#i-stop');
  };
  const take = s => { now = { state: s.state, seconds: s.seconds || 0 }; ticks = 0; draw(); };
  const look = async () => { try { take(await api.get('/api/strata')); } catch { /* the next look tries again */ } };
  const open = () => document.getElementById('drawer').classList.contains('open');

  // Each second while the drawer shows: the clock, and a look at the PC when it is due.
  const tick = () => {
    if (!open()) { clearInterval(timer); timer = null; return; }
    ticks++;
    if (now.state === 'starting') { now.seconds++; draw(); }
    if (!busy && ticks % pollEvery(now.state) === 0) look();
  };
  document.addEventListener('click', e => {
    if (!e.target.closest('[data-drawer]')) return;
    setTimeout(() => { if (open() && !timer) { look(); timer = setInterval(tick, 1000); } });
  });

  btn.addEventListener('click', async () => {
    if (busy) return;
    busy = true;
    btn.disabled = true;
    const action = now.state === 'off' ? 'start' : 'stop';
    try {
      take(await api.post('/api/strata', { action }));
      if (action === 'start') toast('Starting Strata on the primary PC');
    } catch (err) { fail(err); look(); }
    finally { busy = false; btn.disabled = false; }
  });
}
