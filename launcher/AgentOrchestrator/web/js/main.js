// The app shell: screens, the drawer, sheets, segments and switches, the landscape layout and the connection to the PC.
// Screen modules load as their own <script type="module"> after this one and call registerScreen at their top level;
// start() runs on DOMContentLoaded, after every module script has run.
import { api, setToken, nextWait, tailnetOf, failAction, baseOf, startBase, gone, latestOnly } from './api.js';
import { signIn } from './lock.js';
import { makeRouter, keyboardBox, swipeIntent, deleteChatText } from './util.js';
import { h } from './h.js';

const $ = (s, r = document) => r.querySelector(s);
const $$ = (s, r = document) => [...r.querySelectorAll(s)];
const IMMERSIVE = ['chat', 'code', 'agent', 'remoteapi', 'browser', 'files']; // no tab bar in portrait
const screens = new Map(); // name -> {mount, show, mounted}
// Every go is a browser history entry, so the phone's back gesture goes back one screen (popstate) and the Back button goes
// through history too, keeping the two in step; at the root a back gesture stays in the app (util.js makeRouter).
const router = makeRouter(history);
router.start();

/* ---------- screens ---------- */
// mount(view) runs once, on the first visit; show(params, view) on every visit (and after a reconnect).
export function registerScreen(name, { mount, show } = {}) { screens.set(name, { mount, show, mounted: false }); }

function render() {
  const stack = router.stack, { name, params } = stack[stack.length - 1];
  const view = document.getElementById('view-' + name);
  if (!view) return;
  $$('.view').forEach(v => v.classList.toggle('on', v === view));
  document.body.classList.toggle('atroot', stack.length === 1); // nothing to go back to: a pinned screen hides Back
  $('#app').dataset.tabs = IMMERSIVE.includes(name) ? 'off' : 'on';
  const tabs = $$('.tab'), names = tabs.map(t => t.dataset.open.replace(/^view-/, ''));
  const lit = names.includes(name) ? name : stack[0].name;
  tabs.forEach((t, i) => t.classList.toggle('on', names[i] === lit));
  closeOverlays();
  document.dispatchEvent(new Event('ao:screen')); // settings.js closes its large-screen window
  showScreen(name, params, view);
  chatsChanged();
}
// The panel's conversation list reloads (chats.js): on every screen change, and after a chat is renamed, moved or archived.
export const chatsChanged = () => document.dispatchEvent(new Event('ao:chats'));
// The screen on top (the panel lights its conversation).
export const current = () => router.stack[router.stack.length - 1];

export function showScreen(name, params, view) {
  const s = screens.get(name);
  if (!s) return;
  if (!s.mounted) { s.mounted = true; s.mount?.(view); }
  s.show?.(params, view);
}

// A page opened scrolled down (its list, or an ancestor a focus scrolled) starts at the top.
export function resetScroll(view) { for (let e = view; e; e = e.parentElement) e.scrollTop = 0; }
export function go(name, params = {}) { router.go({ name: name.replace(/^view-/, ''), params }); render(); }
// With no screen to go back to (the root: a new chat, one opened from the panel, a tab's own screen), Back opens the panel: the
// drawer on a phone, the slid-away sidebar on a large screen.
const openPanel = () => { if (!pinned.matches) toggleDrawer(); else if (document.body.classList.contains('navhidden')) toggleNav(); };
export function back() { if (router.stack.length > 1) history.back(); else openPanel(); }
addEventListener('popstate', e => { if (router.pop(e.state)) openPanel(); else render(); }); // at the anchor: the panel, as Back
// Replaces the top screen (its history entry too) and shows it.
export function replace(name, params = {}) { router.reset([...router.stack.slice(0, -1), { name, params }]); render(); }
// A screen as the only one (the panel's conversations, New chat): Back from it opens the panel.
export function openRoot(name, params = {}) { router.reset([{ name, params }]); render(); }
// A tab's screen, told it came from the tab bar (Code then opens the latest code chat instead of asking for a folder).
const tabTo = name => openRoot(name.replace(/^view-/, ''), { tab: true });

// iOS Safari ignores user-scalable=no: a pinch is cancelled here, so the app never zooms (touch-action covers double-tap).
document.addEventListener('gesturestart', e => e.preventDefault());

document.addEventListener('click', e => {
  const el = e.target.closest('[data-open],[data-go],[data-back],[data-drawer],[data-nav],[data-sheet],[data-close],[data-newchat],[data-retry]');
  if (!el) return;
  if (el.dataset.go) go(el.dataset.go);
  else if (el.classList.contains('tab')) tabTo(el.dataset.open);
  else if (el.dataset.open) go(el.dataset.open);
  else if (el.hasAttribute('data-back')) back();
  else if (el.hasAttribute('data-drawer')) toggleDrawer();
  else if (el.hasAttribute('data-nav')) toggleNav();
  else if (el.hasAttribute('data-newchat')) openRoot('chat', { id: null });
  else if (el.dataset.sheet) openSheet(el.dataset.sheet);
  else if (el.hasAttribute('data-close')) closeOverlays();
  else if (el.hasAttribute('data-retry')) connect();
});

/* ---------- overlays ---------- */
function toggleDrawer() {
  const open = !$('#drawer').classList.contains('open');
  closeOverlays();
  if (open) { $('#drawer').classList.add('open'); $('#drawer').setAttribute('aria-hidden', 'false'); $('#scrim').classList.add('on'); }
}
export function openSheet(id) {
  closeOverlays();
  $('#' + id).classList.add('open');
  $('#scrim').classList.add('on');
  const field = $('#' + id).querySelector('input');
  if (field) setTimeout(() => field.focus({ preventScroll: true }), 120);
}
export function closeOverlays() {
  $('#drawer').classList.remove('open');
  $('#drawer').setAttribute('aria-hidden', 'true');
  $$('.sheet').forEach(s => s.classList.remove('open'));
  $('#scrim').classList.remove('on');
}
$('#scrim').addEventListener('click', closeOverlays);

// The confirm sheet: a title, its text, a red button (calls onYes; "Delete" with the bin, or `yes` without it) and Cancel.
let onConfirm = null;
export function confirmSheet(title, text, onYes, yes = 'Delete') {
  $('#sheet-confirm .confirm-title').textContent = title;
  $('#sheet-confirm .confirm-text').textContent = text;
  $('#confirmyes span').textContent = yes;
  $('#confirmyes svg').style.display = yes === 'Delete' ? '' : 'none';
  onConfirm = onYes;
  openSheet('sheet-confirm');
}
$('#confirmyes').addEventListener('click', () => { const yes = onConfirm; onConfirm = null; closeOverlays(); yes?.(); });

// Deletes a chat on the PC once confirmed: the open one gives way to a new chat, else the panel's list reloads; a refusal (409) is
// the server's toast.
// Whether the PC deletes for good (Settings > General > Deleted files go to), asked as a confirm opens; unknown: for good.
export const deletesForGood = () => api.get('/api/settings').then(s => s.general?.deleteTo !== 'recycle', () => true);

export async function askDeleteChat(id, title) {
  confirmSheet('Delete chat', deleteChatText(title, await deletesForGood()), async () => {
    try { await api.post('/api/conversation/' + encodeURIComponent(id) + '/delete'); } catch (err) { fail(err); return; }
    if (current().params?.id === id) openRoot('chat', { id: null }); else chatsChanged();
  });
}

// The name sheet: a title, a text field holding `value` and a button (`yes`); onSave(the trimmed text) runs once it is pressed
// (or Enter). Used for renaming chats and projects and naming a new project.
let onName = null;
export function askName(title, value, onSave, yes = 'Save') {
  $('#sheet-name .secthead').textContent = title;
  $('#sheet-name input').value = value || '';
  $('#sheet-name button').textContent = yes;
  onName = onSave;
  openSheet('sheet-name');
}
$('#sheet-name').addEventListener('submit', e => {
  e.preventDefault();
  const save = onName, text = $('#sheet-name input').value.trim();
  onName = null;
  closeOverlays();
  save?.(text);
});

let toastTimer;
export function toast(msg) {
  const t = $('#toast');
  t.textContent = msg;
  t.classList.add('on');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => t.classList.remove('on'), 2000);
}

/* ---------- a switch's liquid flip (.switch.moved, styles.css) ---------- */
// Played only when the user flips one, never on first paint. One place for every switch: a tap that changes a switch in place
// (data-switch below, or the switch's own onclick) marks it after all its handlers have run; a screen that redraws on a flip
// (Voice at once, Settings when the PC answers) is caught by the observer, which hands the flip on to the switch that replaced
// the old one (matched by aria-label).
const FLIP_MS = 260;
function markMoved(sw, since = performance.now()) {
  sw.classList.remove('moved');
  sw.style.setProperty('--swd', (since - performance.now()) + 'ms'); // a redrawn switch starts part way through the move
  void sw.offsetWidth; // restart the animation
  sw.classList.add('moved');
  sw.dataset.movedAt = since;
}
let swTap = null;
document.addEventListener('click', e => {
  const sw = e.target.closest('.switch');
  swTap = sw && !sw.disabled ? { sw, on: sw.classList.contains('on') } : null;
}, true);
window.addEventListener('click', () => { // window: after every handler on the switch and the document
  if (swTap?.sw.isConnected && swTap.sw.classList.contains('on') !== swTap.on) markMoved(swTap.sw);
  swTap = null;
});
// done: drop .moved, so a screen shown again does not replay it (a refusal later flips back with the plain transition)
document.addEventListener('animationend', e => { if (/^drop(On|Off)$/.test(e.animationName)) e.target.classList.remove('moved'); });
const switchesIn = nodes => nodes.flatMap(n => n.nodeType !== 1 ? [] : n.matches('.switch') ? [n] : [...n.querySelectorAll('.switch')]);
new MutationObserver(records => {
  const old = new Map(switchesIn(records.flatMap(r => [...r.removedNodes])).map(s => [s.getAttribute('aria-label'), s]));
  if (!old.size) return;
  for (const s of switchesIn(records.flatMap(r => [...r.addedNodes]))) {
    const was = old.get(s.getAttribute('aria-label'));
    if (!was) continue;
    if (was.classList.contains('on') !== s.classList.contains('on')) markMoved(s);
    else if (was.classList.contains('moved') && performance.now() - was.dataset.movedAt < FLIP_MS) markMoved(s, +was.dataset.movedAt);
  }
}).observe(document.body, { childList: true, subtree: true });

/* ---------- switches, segments, radios, chips, disclosure (visuals only) ---------- */
// A segment bar records its choice in data-value and fires a bubbling 'change' event for the screen that owns it.
// A switch flips in the capture phase (after the flip animation's note above), so its own click handlers read the new state.
document.addEventListener('click', e => { e.target.closest('[data-switch]')?.classList.toggle('on'); }, true);
document.addEventListener('click', e => {
  if (e.target.closest('[data-switch]')) return;

  const segBtn = e.target.closest('.seg > button');
  if (segBtn) {
    const seg = segBtn.parentElement;
    $$('button', seg).forEach(b => b.classList.toggle('on', b === segBtn));
    seg.dataset.value = segBtn.dataset.segOn ?? segBtn.textContent.trim();
    seg.dispatchEvent(new Event('change', { bubbles: true }));
    return;
  }

  const radio = e.target.closest('[data-radio]');
  if (radio) { $$('[data-radio]', radio.closest('[data-radio-group]') || document).forEach(r => r.classList.toggle('on', r === radio)); return; }

  const tick = e.target.closest('[data-tick]');
  if (tick) { tick.classList.toggle('on'); return; }

  const chip = e.target.closest('.chip[data-toggle]');
  if (chip) { chip.classList.toggle('on'); return; }

  const unfold = e.target.closest('[data-disclose]');
  if (unfold) { unfold.classList.toggle('open'); $('#' + unfold.dataset.disclose).classList.toggle('hidden'); }
});

/* ---------- composer: a resting pill until tapped, grows with its text (composer.js: send, the + sheet, / completion) ---------- */
// An iPad or a computer in landscape: always the full box, as on the PC; a phone keeps the pill.
const wideBox = matchMedia('(orientation: landscape) and (min-width: 768px) and (min-height: 561px)');
$$('.composer').forEach(footer => {
  const box = footer.querySelector('textarea'), wrap = footer.querySelector('.inputwrap');
  if (!box || !wrap) return;
  const collapse = () => { if (!wideBox.matches && document.activeElement !== box && !box.value.trim() && !footer.querySelector('.skillpop:not(.hidden)')) footer.classList.add('collapsed'); };
  collapse();
  wideBox.addEventListener('change', () => wideBox.matches ? footer.classList.remove('collapsed') : collapse());
  wrap.addEventListener('click', () => { if (footer.classList.contains('collapsed')) { footer.classList.remove('collapsed'); box.focus(); } });
  box.addEventListener('focus', () => footer.classList.remove('collapsed'));
  box.addEventListener('blur', () => setTimeout(collapse, 120));
  // A tap on the box's own controls (the agent and effort menus, Vision, their menu rows) while typing leaves the keyboard up and the
  // box open: the tap does not take the focus, and the box gets it back once the control has acted. Send, the mic and + still may.
  let keep = false;
  // The agent menu on a new chat is not kept: it takes the keyboard down (composer.js).
  const ours = e => { const b = e.target.closest('button'); return b && document.activeElement === box && !b.matches('.send, .mic, .stop, [data-sheet]')
    && !(b.id === 'workerchip' && footer.closest('.fresh')) ? b : null; };
  footer.addEventListener('pointerdown', e => { keep = !!ours(e); if (keep) e.preventDefault(); }); // a mouse: no focus change
  footer.addEventListener('click', () => { if (keep) { keep = false; box.focus({ preventScroll: true }); } });
  // iPad/iPhone: the focus leaves the box (and the keyboard drops) at the tap's end, whatever pointerdown did; so the tap's end is
  // cancelled on our controls and the control is clicked from here: the box keeps the focus, the keyboard and its full size.
  footer.addEventListener('touchend', e => {
    const b = ours(e);
    if (!b) return;
    e.preventDefault();
    keep = false;
    b.click();
  }, { passive: false });
  box.addEventListener('input', () => {
    box.style.height = 'auto';
    box.style.height = Math.min(96, box.scrollHeight) + 'px';
  });
});

/* ---------- iOS keyboard: the shell fits the visible part above it, so the header stays and no gap opens over the keyboard ---------- */
const vv = window.visualViewport;
if (vv) {
  const fitShell = () => {
    const box = keyboardBox(vv, document.documentElement.clientHeight), style = $('.shell').style;
    style.height = box ? box.height + 'px' : ''; // '' restores the stylesheet's 100dvh / 100lvh
    style.transform = box ? `translateY(${box.top}px)` : '';
    if (!box && scrollY) scrollTo(0, 0); // the keyboard closed: iOS can leave the page scrolled up
  };
  vv.addEventListener('resize', fitShell);
  vv.addEventListener('scroll', fitShell);
  addEventListener('scroll', fitShell, { passive: true }); // iOS scrolls the page too, which moves pageTop without a viewport event
}

/* ---------- landscape: a phone on its side (short and wide) gets the rail layout ---------- */
export const landscape = matchMedia('(orientation: landscape) and (max-height: 560px)');
const applyLandscape = () => document.body.classList.toggle('landscape', landscape.matches);
landscape.addEventListener('change', applyLandscape);
applyLandscape();
// A tablet wide enough (an iPad in landscape, a 13" in portrait): the drawer stays pinned on the left as a sidebar.
export const pinned = matchMedia('(min-width: 1000px) and (min-height: 561px)');
// Its header's sidebar button slides it away, the same button in every screen's header brings it back; remembered on this device.
const NAV = 'sidebarHidden';
try { document.body.classList.toggle('navhidden', localStorage.getItem(NAV) === '1'); } catch {}
const syncSidebar = () => {
  const away = !pinned.matches || document.body.classList.contains('navhidden');
  $('#drawer').setAttribute('aria-hidden', String(away));
  $('#drawer').inert = pinned.matches && away; // slid away: out of the tab order too
};
function toggleNav() {
  const hidden = document.body.classList.toggle('navhidden');
  document.body.classList.add('navslide'); // animates only from these buttons
  try { localStorage.setItem(NAV, hidden ? '1' : '0'); } catch {}
  syncSidebar();
}
const applyPinned = () => {
  document.body.classList.toggle('pinned', pinned.matches);
  document.body.classList.remove('navslide');
  if (pinned.matches) closeOverlays();
  syncSidebar();
};
pinned.addEventListener('change', applyPinned);
applyPinned();

/* ---------- the PC: /api/hello, the banners, retry ---------- */
let retryWait = 1000, retryTimer = 0, connected = false;
// A switch, retry or Retry during a connect supersedes it: the earlier PC's late hello (or failure) is dropped.
const hello = latestOnly(() => api.get('/api/hello'));

// For every module's API errors: the signed-out 403 reloads once, so the server answers with the signed-out page (the flag,
// cleared by a good /api/hello, stops a loop); unreachable shows the connection-lost banner and retries; anything else is a toast.
const RELOADED = 'ao.signedOutReload';
export function fail(err) {
  const action = failAction(err, sessionStorage.getItem(RELOADED) !== null);
  if (action === 'reload') { sessionStorage.setItem(RELOADED, '1'); location.reload(); }
  else if (action === 'lost') lost();
  else if (err?.status === 409 && err.message === 'DialogOpen') toast('The PC is waiting on a dialog');
  else toast(err?.message === 'SignedOut' ? 'Signed out of Tailscale' : err?.message || String(err));
}

function lost() {
  $('#bannerLost').classList.add('on');
  drawOtherPcs();
  if (retryTimer) return;
  retryTimer = setTimeout(connect, retryWait);
  retryWait = nextWait(retryWait);
}

async function connect() {
  clearTimeout(retryTimer);
  retryTimer = 0;
  let me;
  try { me = await hello(); } catch (err) { fail(err); return; }
  sessionStorage.removeItem(RELOADED);
  clearTimeout(retryTimer);
  retryTimer = 0;
  retryWait = 1000;
  $('#bannerLost').classList.remove('on');
  showPcName(me.pc, me.dnsName);
  $$('[data-pc-star]').forEach(el => { el.hidden = !me.primary; }); // "★ NAME": the primary PC
  // the profile set on the PC (synced across the account's PCs): its name, and its picture or the name's initial
  $('#meName').textContent = me.profile || me.user || 'Tailscale';
  $('#meAvatar').replaceChildren(me.picture ? h('img', { src: `${api.base}/api/profile/picture?v=${me.picture}`, alt: '' }) : (me.profile || me.user || '?')[0].toUpperCase());
  $('#meName').title = tailnetOf(me.dnsName);
  api.get('/api/pcs').then(rememberPcs, () => {});
  document.dispatchEvent(new Event('ao:hello')); // connected (again): settings.js applies the PC's accent
  if (!connected) { connected = true; render(); return; }
  const { name, params } = router.stack[router.stack.length - 1]; // back after a loss: the screen reloads its data
  showScreen(name, params, document.getElementById('view-' + name));
}

const applyOnline = () => {
  $('#bannerOffline').classList.toggle('on', !navigator.onLine);
  if (navigator.onLine && retryTimer) connect();
};
addEventListener('online', applyOnline);
addEventListener('offline', applyOnline);

/* ---------- the PCs: api.base is the PC the app talks to ('' = this page's own) ---------- */
const LAST_PC = 'ao.lastPc', PCS = 'ao.pcs';
// The owner's PCs from the last good /api/pcs, for the connection-lost banner when the PC the app talks to stops answering.
// A remembered PC the list no longer has is forgotten.
export const rememberPcs = pcs => {
  localStorage.setItem(PCS, JSON.stringify(pcs));
  if (gone(localStorage.getItem(LAST_PC), pcs)) localStorage.removeItem(LAST_PC);
  return pcs;
};

// Talks to another PC in place, no navigation: its API, then a new chat and the panel's list, the titles and the drawer's ticks come from it; an open
// chat's stream closes (chat.js, on 'ao:pc'). Remembered for the next start.
// A PC's name on this device: the one given it here (pcs.js's pencil), else its own. Kept per device, by its DNS name.
const ALIASES = 'ao.pcAliases';
const aliases = () => { try { return JSON.parse(localStorage.getItem(ALIASES)) || {}; } catch { return {}; } };
const aliasKey = dns => (dns || '').replace(/\.$/, '').toLowerCase();
export const pcAlias = dns => aliases()[aliasKey(dns)] || '';
export function setPcAlias(dns, name) {
  const all = aliases();
  if (name) all[aliasKey(dns)] = name; else delete all[aliasKey(dns)];
  localStorage.setItem(ALIASES, JSON.stringify(all));
}
let shown = { pc: '', dns: '' };
export function showPcName(pc = shown.pc, dns = shown.dns) {
  shown = { pc, dns };
  $$('[data-pc-subtitle], [data-pc-name]').forEach(el => { el.textContent = pcAlias(dns) || pc || 'this PC'; });
}

export function usePc(dnsName, name) {
  localStorage.setItem(LAST_PC, dnsName.replace(/\.$/, ''));
  api.base = baseOf(dnsName, location.host);
  document.dispatchEvent(new Event('ao:pc')); // stops the old PC's streams, so clearing the token below reopens none
  setToken(''); // a token is one PC's: the other PC's lock asks for its own
  showPcName(name, dnsName);
  openRoot('chat', { id: null });
  connect();
}

// The connection-lost banner's other PCs (any but the one not answering), each a tap away.
function drawOtherPcs() {
  let pcs;
  try { pcs = JSON.parse(localStorage.getItem(PCS)) || []; } catch { pcs = []; }
  const others = pcs.filter(pc => pc.dnsName && baseOf(pc.dnsName, location.host) !== api.base);
  $('#lostPcs').replaceChildren(...(others.length ? [h('span', {}, 'Switch to'),
    ...others.map(pc => h('button', { class: 'ghosttiny', onclick: () => usePc(pc.dnsName, pc.pc) }, pc.pc))] : []));
}

// The service worker (sw.js) comes from this page's own PC, so its shell (a hash of the PC's web/ files) is that PC's, whichever
// PC the app talks to. A new
// one takes over at once; the page then reloads, so the index (network-first) and its scripts come from the same publish.
function registerWorker() {
  const sw = navigator.serviceWorker;
  if (!sw) return;
  const had = !!sw.controller;
  sw.addEventListener('controllerchange', () => { if (had) location.reload(); });
  fetch('/api/hello').then(r => r.ok ? r.json() : Promise.reject())
    .then(me => sw.register('sw.js?v=' + encodeURIComponent(me.shell), { type: 'module' }))
    .catch(err => console.warn('Service worker not registered:', err));
}

// On start: the remembered PC if it answers within 5 s, else this one; one that refuses (an HTTP answer) is forgotten. With the
// web app lock on, its sign-in comes before anything loads (lock.js); a 401 Locked later brings it back (api.onLocked).
api.onLocked = signIn;
document.addEventListener('DOMContentLoaded', async () => {
  applyOnline();
  registerWorker(); // first, so a new publish (the sign-in screen's own included) reaches a locked app: /api/hello needs no sign-in
  const probe = base => fetch(base + '/api/hello', { credentials: 'omit', signal: AbortSignal.timeout(5000) })
    .then(r => r.ok || Promise.reject({ status: r.status }));
  api.base = await startBase(localStorage.getItem(LAST_PC), location.host, probe, () => localStorage.removeItem(LAST_PC));
  await signIn(true);
  connect();
});

/* ---------- gestures: a swipe right goes back (at the root it opens the drawer), a pull down from the top reloads the app ---------- */
// Never where a swipe is the page's own: a sheet, the drawer, the viewer, the composer, a field, or anything scrolling sideways
// (a wide table, a code block, the chips), the open drawer, or the workspace column's resize grip. On an iPad (the drawer pinned)
// too: a swipe right at the root brings back a slid-away sidebar (openPanel). In Safari (not the installed app) a touch from the
// very left edge is Safari's own back swipe.
{
  const pull = h('div', { class: 'pullhint', 'aria-hidden': 'true' });
  document.body.append(pull);
  const standalone = matchMedia('(display-mode: standalone)').matches || navigator.standalone;
  const sideways = el => {
    for (; el && el !== document.body; el = el.parentElement)
      if (el.scrollWidth > el.clientWidth + 1 && /auto|scroll/.test(getComputedStyle(el).overflowX)) return true;
    return false;
  };
  const atTop = el => { for (; el && el !== document.body; el = el.parentElement) if (el.scrollTop > 0) return false; return true; };
  let start = null;
  const reset = () => { pull.style.height = ''; pull.classList.remove('on', 'go'); };
  document.addEventListener('touchstart', e => {
    const t = e.touches[0], target = e.target;
    start = e.touches.length !== 1 ? null : {
      x: t.clientX, y: t.clientY, at: Date.now(), startedAtTop: atTop(target),
      blocked: $('#drawer').classList.contains('open') || !$('#viewer').hidden || $('.sheet.open') != null
        || !!target.closest('.sheet,.viewer,.composer,input,textarea,select,[contenteditable],.drawer,.wsgrip') || sideways(target)
        || (!standalone && t.clientX < 24),
    };
  }, { passive: true });
  document.addEventListener('touchmove', e => {
    if (!start || start.blocked || !start.startedAtTop) return;
    const t = e.touches[0], dy = t.clientY - start.y, dx = t.clientX - start.x;
    if (dy > 10 && dy > 2 * Math.abs(dx)) {
      pull.classList.add('on');
      pull.classList.toggle('go', dy >= 80);
      pull.style.height = Math.min(dy, 100) + 'px';
    } else reset();
  }, { passive: true });
  document.addEventListener('touchend', e => {
    if (!start) return;
    const t = e.changedTouches[0];
    const intent = swipeIntent({ dx: t.clientX - start.x, dy: t.clientY - start.y, ms: Date.now() - start.at, startedAtTop: start.startedAtTop, blocked: start.blocked });
    start = null;
    reset();
    if (intent === 'pull') location.reload();
    else if (intent === 'right') back();
  }, { passive: true });
  document.addEventListener('touchcancel', () => { start = null; reset(); }, { passive: true });
}
