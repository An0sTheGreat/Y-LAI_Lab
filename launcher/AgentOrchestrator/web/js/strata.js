// The drawer's Start Strata button: the PC's sidebar button (/api/strata), which always starts Strata on the primary PC.
// "Start Strata" (a sheet with Vision and Projection, the PC's last choices) -> "Starting Strata… m:ss" -> "Stop Strata" (red);
// a tap while starting or running stops it.

export const label = (state, seconds = 0) =>
  state === 'starting' ? `Starting Strata… ${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`
  : state === 'running' ? 'Stop Strata' : 'Start Strata';

// How often to ask the PC while the drawer is open: every 2 s while starting, else every 10 s.
// The Context picker's sizes as the PC's window shows them: 131072 -> "128k".
export const contextText = size => `${size / 1024}k`;

// Whether the poller asks the PC now: not once it answered 501 (no Strata there; the PC changing or a reload starts it again).
export const shouldLook = unsupportedPc => !unsupportedPc;

export const pollEvery = state => state === 'starting' ? 2 : 10;

// The message box's line while Strata starts (as the PC's box), and when the "Strata loaded" pill shows: starting -> running.
export const startingText = seconds => `Strata is starting… ${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
export const justLoaded = (before, after) => before === 'starting' && after === 'running';
// The message box's spinner line: Strata starting, else a chat model loading on the PC ("Loading Qwen…"), else none.
export const boxLine = (state, seconds, loading) => state === 'starting' ? startingText(seconds) : loading || '';

if (typeof document !== 'undefined') {
  const { api, unsupported, isOff } = await import('./api.js');
  const { fail, toast, openSheet, closeOverlays, pinned } = await import('./main.js');
  const btn = document.getElementById('strata'), text = document.getElementById('stratatext');
  const vision = document.getElementById('stratavision'), projection = document.getElementById('strataprojection');
  const context = document.getElementById('stratacontext');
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
    vision.classList.toggle('on', s.vision !== false);
    projection.classList.toggle('on', s.projection !== false);
    if (s.contexts?.length) // the PC's sizes, its saved one lit (main.js lights a tapped one and keeps data-value)
      context.replaceChildren(...s.contexts.map(size => {
        const b = document.createElement('button');
        b.textContent = contextText(size);
        b.dataset.segOn = String(size);
        b.classList.toggle('on', size === s.context);
        return b;
      }));
    context.dataset.value = String(s.context ?? '');
  };
  let noStrataBase = null; // the base that answered 501: no more looks while it is the PC in use
  const look = async () => {
    if (!shouldLook(isOff(noStrataBase, api.base))) return;
    const base = api.base;
    try { take(await api.get('/api/strata')); } catch (err) { if (unsupported(err)) noStrataBase = base; /* else the next look tries again */ }
  };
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
  btn.addEventListener('click', () => now.state === 'off' ? openSheet('sheet-strata') : send({ action: 'stop' }));
  for (const s of [vision, projection]) s.addEventListener('click', () => s.classList.toggle('on'));
  document.getElementById('stratago').addEventListener('click', () => {
    closeOverlays();
    const size = Number(context.dataset.value);
    send({ action: 'start', vision: vision.classList.contains('on'), projection: projection.classList.contains('on'), ...(size ? { context: size } : {}) });
  });
}
