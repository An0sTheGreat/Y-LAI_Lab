// Pure helpers the screens share (Node-testable: no DOM).

// The screen stack ({name, params} each, a new chat at the bottom), kept in the tab's `history` so the phone's back gesture and the
// Back button go back one screen. Each entry's state is the stack it shows. Under them sits the anchor (state null): landing
// there is a back at the root, which keeps the screen shown and pushes it again (pop says true: main.js opens the panel, as
// the header's Back does), so the gesture never leaves the app nor drops the open chat. start() makes the
// page's own entry the anchor, so a load or reload starts clean at a new chat. A tab switch or new chat replaces the entry
// (back from it goes to the screen before, or a new chat); pop(state) is popstate's.
export function makeRouter(history) {
  const root = () => [{ name: 'chat', params: { id: null } }];
  let stack;
  const set = (s, how) => { stack = s; if (how) history[how]({ stack }, ''); };
  return {
    get stack() { return stack; },
    start() { history.replaceState(null, ''); set(root(), 'pushState'); },
    go(screen) { set([...stack, screen], 'pushState'); },
    reset(s) { set(s, 'replaceState'); },
    pop(state) { if (state?.stack) { set(state.stack); return false; } set(stack, 'pushState'); return true; },
  };
}

// A long press on `el` (held `ms` with the primary button or a finger, moving under `slop` px) or a right-click calls fn(); the
// click that ends a long press is swallowed, so the row under it does not also open.
export function longPress(el, fn, ms = 500, slop = 10) {
  let timer = 0, at = null, fired = false;
  const cancel = () => { clearTimeout(timer); at = null; };
  const fire = () => { cancel(); fired = true; fn(); };
  el.addEventListener('pointerdown', e => {
    fired = false;
    if (e.button !== 0) return;
    at = [e.clientX, e.clientY];
    clearTimeout(timer);
    timer = setTimeout(fire, ms);
  });
  el.addEventListener('pointermove', e => { if (at && Math.hypot(e.clientX - at[0], e.clientY - at[1]) > slop) cancel(); });
  for (const end of ['pointerup', 'pointercancel', 'pointerleave']) el.addEventListener(end, cancel);
  el.addEventListener('contextmenu', e => { e.preventDefault(); if (!fired) fire(); });
  el.addEventListener('click', e => { if (fired) { fired = false; e.preventDefault(); e.stopImmediatePropagation(); } }, true);
}

// The shell's box while the on-screen keyboard is up: the visual viewport's height and its offset into the page (iOS scrolls the page
// to show the focused field); null while it is down (the visual viewport within `slack` px of the layout viewport's height) or with
// no visualViewport.
export const keyboardBox = (vv, layoutHeight, slack = 80) =>
  vv && vv.height < layoutHeight - slack ? { height: vv.height, top: vv.pageTop ?? vv.offsetTop } : null;
// top is pageTop: iOS also scrolls the whole page (scrollY), not only the visual viewport inside it (offsetTop), and the shell
// sits at the page's top, so it moves down by both; that keeps the header on screen and the composer on the keyboard.

// "3 min ago", "yesterday", "2 days ago", "last week", then the date: the list rows' time, as the concept writes it.
export function ago(when, now = new Date()) {
  const d = new Date(when), mins = Math.floor((now - d) / 60000);
  if (mins < 1) return 'just now';
  if (mins < 60) return `${mins} min ago`;
  const day = x => new Date(x.getFullYear(), x.getMonth(), x.getDate());
  const days = Math.round((day(now) - day(d)) / 864e5);
  if (days === 0) return `${Math.floor(mins / 60)} h ago`;
  if (days === 1) return 'yesterday';
  if (days < 7) return `${days} days ago`;
  if (days < 14) return 'last week';
  return d.toLocaleDateString('en-US', { month: 'short', day: 'numeric' });
}

// Aspect ratios ("3:2"): flipped is "2:3"; portrait when the first number is the smaller. "Custom" and "" stay as they are.
export const flipRatio = r => /^\d+:\d+$/.test(r || '') ? r.split(':').reverse().join(':') : r;
export const isPortrait = r => { const m = /^(\d+):(\d+)$/.exec(r || ''); return !!m && +m[1] < +m[2]; };
// The aspect presets ({name, ratio}) as [value, label] in the orientation of `current`: the desktop's ↑↓ swap shows them
// flipped for portrait ("2:3 Photo"), which is how portrait sizes are picked.
export function aspectOptions(aspects, current) {
  const flip = isPortrait(current);
  return (aspects || []).map(a => {
    const r = typeof a === 'string' ? a : a.ratio, ratio = flip ? flipRatio(r) : r, name = typeof a === 'string' ? '' : a.name;
    return [ratio, ratio === 'Custom' ? 'Custom' : ratio + (name ? ' ' + name : '')]; // the ratio first: a narrow select still shows it
  });
}

// A finger's gesture as the shell reads it (main.js): 'right', a quick flat swipe right (back, or the drawer at the root);
// 'pull', a pull down that began with the page at its top (refresh); else null. blocked: it began where a swipe is the
// page's own (a sheet, the viewer, the composer, a sideways scroller).
export function swipeIntent({ dx, dy, ms, startedAtTop, blocked }) {
  if (blocked) return null;
  if (dx >= 60 && Math.abs(dx) > 2 * Math.abs(dy) && ms < 600) return 'right';
  if (startedAtTop && dy >= 80 && Math.abs(dy) > 2 * Math.abs(dx)) return 'pull';
  return null;
}

// Strata's and Basalt's sheets, as the PC's popovers: Save as preset…'s offered name (the chosen preset's part before " | ",
// else `fallback`, then the size), the KV format kept when the model takes it (else int8, else the first), and the RAM guard
// off (reserve 0) with Auto experts' RAM (0) taking the cap.
export const presetName = (chosen, fallback, size) => `${chosen ? chosen.split(' | ')[0] : fallback} | ${size / 1024}K`;
export const kvPick = (formats, want) => formats.includes(want) ? want : formats.includes('int8') ? 'int8' : formats[0];
export const guardCap = (ramReserve, residentGib, cap) => ramReserve === 0 && residentGib === 0 ? cap : residentGib;

// The TODO items of a `tool` event for the model's todo tool (its whole list, each call); null for any other event.
const STATES = { done: 'done', completed: 'done', complete: 'done', doing: 'doing', in_progress: 'doing', active: 'doing', current: 'doing' };
export function todoFromTool(ev) {
  if (ev?.e !== 'tool' || ev.name !== 'todo') return null;
  let a = ev.args;
  if (typeof a === 'string') { try { a = JSON.parse(a); } catch { return null; } }
  const items = Array.isArray(a) ? a : a?.items || a?.todos;
  if (!Array.isArray(items)) return null;
  // The engine's items are strings with a marker, like the server's KeepWebTodo reads them: [x] done, [-] [~] [>] doing, else none.
  const marked = s => { const m = /^\s*\[(.)\]\s*([\s\S]*)$/.exec(s); return m ? { text: m[2].trim(), state: { x: 'done', '-': 'doing', '~': 'doing', '>': 'doing' }[m[1].toLowerCase()] || '' } : { text: s.trim(), state: '' }; };
  return items.map(i => typeof i === 'string' ? marked(i)
    : { text: String(i.text ?? i.content ?? i.title ?? ''), state: STATES[String(i.state ?? i.status ?? '').toLowerCase()] || (i.done ? 'done' : '') });
}

// The items as the card shows them: while the reply runs (busy) and the model marked none '[-]', the first open one spins.
export function todoShown(items, busy) {
  const at = busy && items && !items.some(i => i.state === 'doing') ? items.findIndex(i => i.state !== 'done') : -1;
  return at < 0 ? items : items.map((i, n) => n === at ? { ...i, state: 'doing' } : i);
}

// The card's rows: each item, and the current one (doing, else the first open; all done: the last) marked `cur` with its place
// ("2 of 4"; all done: "All done"), which the card shows only folded, on that line.
export function todoRows(items) {
  const list = items || [], n = list.length;
  let at = list.findIndex(i => i.state === 'doing');
  if (at < 0) at = list.findIndex(i => i.state !== 'done');
  const all = n > 0 && at < 0;
  if (all) at = n - 1;
  return list.map((i, k) => ({ ...i, cur: k === at, cnt: k !== at ? '' : all ? 'All done' : `${at + 1} of ${n}` }));
}

// A saved video's URL on the PC (the Video Generation page and a chat's video line).
export const videoSrc = path => '/api/videos/file?path=' + encodeURIComponent(path);
// The confirm texts for the PC's deletes, by Settings > General > Deleted files go to (permanent: deleted for good).
export const deleteText = (what, pc, permanent) => permanent
  ? `Delete this ${what} from ${pc} for good? It can't be brought back.`
  : `Delete this ${what} from ${pc}? It goes to the Recycle Bin on the PC.`;
export const deleteChatText = (title, permanent) => `Delete "${title}"? This can't be undone. The pictures and videos only it shows go ` +
  (permanent ? 'too, for good.' : 'to the Recycle Bin on the PC.');
// A gallery thumbnail's time to make (the PC's GenTime.Text): 42s, 3m 05s, 1h 02m; '' without one.
export const tookText = s => {
  if (typeof s !== 'number' || !Number.isFinite(s)) return '';
  const n = Math.round(s), pad = v => String(v).padStart(2, '0');
  return n < 60 ? `${n}s` : n < 3600 ? `${Math.floor(n / 60)}m ${pad(n % 60)}s` : `${Math.floor(n / 3600)}h ${pad(Math.floor(n % 3600 / 60))}m`;
};
