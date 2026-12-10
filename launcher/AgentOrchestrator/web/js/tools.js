// The Code screen's tools: the PC's terminal (the card in Files) and the model's browser pane (the Browser pane). Each polls only
// while it is on screen (an IntersectionObserver: a hidden pane, another screen or the card scrolled away all stop it) and the
// phone is in front; a PC switch ('ao:pc') stops both and forgets the terminal's output.
// The pure helpers below are Node-tested; the DOM part loads only in a page (code.js imports this module).
import { api, send } from './api.js';
import { h } from './h.js';

/* ---------- pure ---------- */
export const TERM_LINES = 2000;

// The terminal as text: finished `lines`, the cursor's `line` and column, and `rest` (an escape cut off at a chunk's end).
export const termEmpty = () => ({ lines: [], line: '', col: 0, rest: '' });
export const termText = t => [...t.lines, t.line].join('\n');

// A chunk of PowerShell output fed into the terminal: escape codes dropped (CSI K erases to the line's end, C / D move the
// cursor, the rest are ignored), \r back to the line's start, backspace one left, \n a new line; the last TERM_LINES kept.
const TOKEN = /([^\x00-\x08\x0a-\x1f\x7f]+)|(\r)|(\n)|(\x08)|\x1b\[([0-?]*)[ -/]*([@-~])|\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)|\x1b[ -/]*[0-~]|[\x00-\x1f\x7f]/g;
const CUT = /\x1b(?:\[[0-?]*[ -/]*|\][^\x07\x1b]*\x1b?|[ -/]*)$/;
export function termFeed(t, chunk) {
  let s = t.rest + String(chunk ?? '');
  const cut = s.match(CUT);
  const rest = cut ? cut[0] : '';
  if (cut) s = s.slice(0, cut.index);
  let lines = t.lines.slice(), line = t.line, col = t.col;
  for (const m of s.matchAll(TOKEN)) {
    const [, text, cr, lf, bs, args, op] = m;
    if (text) { line = line.slice(0, col).padEnd(col) + text + line.slice(col + text.length); col += text.length; }
    else if (cr) col = 0;
    else if (lf) { lines.push(line); line = ''; col = 0; }
    else if (bs) col = Math.max(0, col - 1);
    else if (op === 'K' && !args.replace('0', '')) line = line.slice(0, col);
    else if (op === 'C') col += parseInt(args, 10) || 1;
    else if (op === 'D') col = Math.max(0, col - (parseInt(args, 10) || 1));
  }
  if (lines.length > TERM_LINES - 1) lines = lines.slice(-(TERM_LINES - 1));
  return { lines, line, col, rest };
}

// A GET /api/terminal?since= answer {seq, text} merged into the terminal read up to `since`: a seq behind it means a fresh
// buffer on the PC (its output starts over); the next poll asks from the answer's seq.
export function termMerge(t, since, r) {
  const seq = Number(r?.seq) || 0;
  return { t: termFeed(seq < since ? termEmpty() : t, r?.text || ''), since: seq };
}

// The last folder of the PC's working directory (either slash), for the header.
export const folderName = cwd => String(cwd || '').replace(/[\\/]+$/, '').split(/[\\/]/).pop();

// Keystrokes to the PC: one post in flight at a time, keys typed meanwhile wait and go together as the next post, so their order
// can never flip. `post(data)` returns a promise.
export function inputQueue(post) {
  let buf = '', busy = false;
  const flush = async () => {
    if (busy || !buf) return;
    const data = buf; buf = ''; busy = true;
    try { await post(data); } finally { busy = false; }
    flush();
  };
  return { add(d, now = true) { buf += d; if (now) return flush(); }, flush };
}

// The raw terminal's answer {seq, text} after we read up to `since`: more bytes passed than came back, so the PC's ring wrapped
// while the page was hidden and the window must start over from the ring.
export const ringWrapped = (seq, since, text) => seq - since > String(text || '').length;

// Where a w × h picture shown `object-fit: contain` in `box` ({left, top, width, height}) is drawn: scaled to fit, centred,
// the rest of the box letterboxed.
export function containRect(box, w, h) {
  const k = Math.min(box.width / (w || 1), box.height / (h || 1)), width = w * k, height = h * k;
  return { left: box.left + (box.width - width) / 2, top: box.top + (box.height - height) / 2, width, height };
}

// A tap at (clientX, clientY) on the screenshot shown `contain` in `box` → that point in the shot's own pixels (w × h, the
// image's natural size), inside it; null on the letterbox around the picture.
export function shotPoint(clientX, clientY, box, w, h) {
  const r = containRect(box, w, h);
  if (clientX < r.left || clientY < r.top || clientX > r.left + r.width || clientY > r.top + r.height) return null;
  const at = (v, from, size, n) => Math.min(n - 1, Math.max(0, Math.round((v - from) * n / (size || 1))));
  return { x: at(clientX, r.left, r.width, w), y: at(clientY, r.top, r.height, h) };
}

// The URL bar: a tab's address shown without https:// (and a bare host's trailing /); what the user types goes to the PC as
// typed (trimmed), which decides between a URL and a search.
export const barUrl = url => String(url || '').replace(/^https:\/\//i, '').replace(/^((?:[a-z][a-z0-9+.-]*:\/\/)?[^/?#]+)\/$/i, '$1');
export const typedUrl = text => String(text || '').trim();

export const TERM_KEYS = [['Ctrl+C', '\x03'], ['Tab', '\t'], ['↑', '\x1b[A'], ['↓', '\x1b[B'], ['Esc', '\x1b']];
export const PAGE_KEYS = [['Enter', 'Enter'], ['⌫', 'Backspace'], ['Tab', 'Tab'], ['Esc', 'Escape'],
  ['←', 'ArrowLeft'], ['↑', 'ArrowUp'], ['↓', 'ArrowDown'], ['→', 'ArrowRight']];

// The PC has one browser, so its pane is one node: shown in the Code tab's Browser pane or a regular chat's Browser screen
// (host), moved to whichever opens it. Its poller follows it (an IntersectionObserver).
export function mountBrowser(host) {
  const body = document.getElementById('browserbody');
  if (body && host && body.parentElement !== host) host.append(body);
  placeBar();
}
let placeBar = () => {}; // the DOM part: the bar under the page, or in the Browser screen's header (landscape, iPad)

// The workspace column's width: no narrower than its first size (`min`), no wider than 60% of the screen (`room`) unless
// that is narrower still; a missing or unreadable width is the first size.
export const WS_MIN = { phone: 300, ipad: 330 };
export const wsClamp = (w, min, room) => Math.round(Math.max(min, Math.min(room * .6, Number(w) || min)));

// Chat and Code share one workspace (#ws): mountWs(view, 'chat'|'code') puts it beside that view's conversation (landscape, iPad)
// or into the portrait sheet; set by the DOM part.
export let mountWs = () => {};

/* ---------- the DOM part ---------- */
if (typeof document !== 'undefined') {
  const { fail, confirmSheet, openSheet, closeOverlays, pinned, landscape, openRoot } = await import('./main.js');
  const $ = s => document.querySelector(s);
  let pc = 0; // bumped on a PC switch: answers from the earlier PC are dropped
  document.addEventListener('ao:pc', () => { pc++; term.stop(); term.reset(); page.stop(); });

  // A poller: `fn` now and every `ms` (a number, or a function giving it) while `el` is on screen and the phone shows the page.
  function poller(el, ms, fn) {
    const every = typeof ms === 'function' ? ms : () => ms;
    let timer = 0, seen = false;
    // The observer ignores visibility: a closed sheet (centred and hidden on an iPad in portrait) still counts as on screen, so
    // inside one the poll only checks back (cheaply, every 300 ms) until the sheet opens.
    const run = () => {
      clearTimeout(timer);
      if (!seen) return;
      const live = !document.hidden && !el.closest('.sheet:not(.open)');
      if (live) fn();
      timer = setTimeout(run, live ? every() : 300);
    };
    const io = new IntersectionObserver(es => { seen = es[es.length - 1].isIntersecting; if (seen) run(); else clearTimeout(timer); });
    io.observe(el);
    document.addEventListener('visibilitychange', () => { if (!document.hidden && seen) run(); });
    return { now: run, stop: () => { clearTimeout(timer); seen = false; io.unobserve(el); io.observe(el); } }; // observing again reports the element's state: still on screen restarts the poll
  }

  /* the terminal: a card on a phone; on a large screen (the wide layout) an xterm.js window filling the pane, typed into
     directly, fed the PC's raw output. xterm.js loads (from /vendor/, the desktop panel's own copy) the first time it shows. */
  const term = (() => {
    const out = $('#termtext'), input = $('#terminput'), pane = $('#pane-terminal');
    const wide = matchMedia('(min-width: 768px) and (min-height: 561px)');
    let t = termEmpty(), since = 0, running = false, busy = false, xt = null, shown = false; // xt: null not loaded yet, false not loadable
    // ponytail: the window is never sized to the PC's terminal (it is shared with the primary's desktop panel), so a width that
    // differs only re-wraps the output here; resize the pty from the phone if the two ever need to agree.
    const load = async () => {
      document.head.append(h('link', { rel: 'stylesheet', href: '/vendor/xterm.css' }));
      await import('/vendor/xterm.js'); // UMD: in a module it sets globalThis.Terminal / FitAddon
      await import('/vendor/addon-fit.js');
      await document.fonts.ready; // the mono font's cell size, measured once
      const css = n => getComputedStyle(document.documentElement).getPropertyValue(n).trim();
      const x = new Terminal({ fontFamily: css('--mono'), fontSize: 12.5, cursorBlink: true, scrollback: 5000, allowTransparency: true,
        theme: { background: '#00000000', foreground: css('--text'), cursor: css('--accent'), cursorAccent: css('--deep'), selectionBackground: css('--accent') + '55' } });
      const fit = new FitAddon.FitAddon(), box = h('div', { id: 'termxt' });
      x.loadAddon(fit);
      $('#termcard .term').append(box);
      x.open(box);
      // Ctrl+C copies when text is selected (xterm.js does the copy; else ^C goes to the PC); Ctrl+V is left to the browser's paste, which xterm.js takes
      x.attachCustomKeyEventHandler(e => {
        if (e.type !== 'keydown' || !e.ctrlKey || e.shiftKey || e.altKey) return true;
        if (e.code === 'KeyC' && x.hasSelection()) { setTimeout(() => x.clearSelection()); return false; } // xterm's own copy runs first
        return e.code !== 'KeyV';
      });
      let timer = 0; // keystrokes batched over ~30 ms, then queued: one post in flight
      x.onData(d => { q.add(d, false); timer ||= setTimeout(() => { timer = 0; q.flush(); }, 30); });
      new ResizeObserver(() => { try { fit.fit(); } catch {} }).observe(box);
      return x;
    };
    async function pull() {
      if (busy) return;
      busy = true;
      const mine = pc;
      if (wide.matches && xt === null) xt = await load().catch(() => false); // false: xterm.js would not load, the card stays
      const on = wide.matches && !!xt;
      if (on !== shown) { shown = on; pane.classList.toggle('xt', on); t = termEmpty(); since = 0; out.textContent = ''; if (on) xt.reset(); } // the other view starts from the PC's whole buffer
      let r;
      try { r = await api.get('/api/terminal?since=' + since); } catch (err) { busy = false; if (mine === pc && err.status !== 404) fail(err); return; }
      busy = false;
      if (mine !== pc || on !== shown) return;
      const before = termText(t);
      if (on) { // raw: xterm.js draws the colours and the cursor moves itself; a seq behind ours is a fresh terminal
        const seq = Number(r.seq) || 0;
        if (seq < since || ringWrapped(seq, since, r.text)) xt.reset();
        since = seq;
        if (r.text) xt.write(r.text);
      } else ({ t, since } = termMerge(t, since, r));
      running = !!r.running;
      $('#termcwd').textContent = running && r.cwd ? r.cwd + '>' : '';
      $('#termhead').textContent = 'TERMINAL · PowerShell' + (r.cwd ? ' in ' + folderName(r.cwd) : '');
      $('#termnew').textContent = running ? 'New' : 'Start';
      $('#termnote').hidden = running;
      pane.classList.toggle('idle', !running);
      input.disabled = !running;
      if (on) return;
      const text = termText(t);
      if (text === before) return;
      const stick = out.scrollHeight - out.scrollTop - out.clientHeight < 24;
      out.textContent = text;
      if (stick) out.scrollTop = out.scrollHeight;
    }
    // typing into the window: polled every 160 ms for a quick echo, else every 700 ms
    const poll = poller($('#termcard'), () => shown && xt.element.contains(document.activeElement) ? 160 : 700, pull);
    const q = inputQueue(async data => {
      try { await api.post('/api/terminal/input', { data }); } catch (err) { fail(err); return; }
      poll.now();
    });
    const send = data => q.add(data);
    input.addEventListener('keydown', e => {
      if (e.key !== 'Enter' || e.isComposing) return;
      e.preventDefault();
      const data = input.value + '\r';
      input.value = '';
      send(data);
    });
    // Tab sends what is typed first, so PowerShell completes it.
    $('#termkeys').replaceChildren(...TERM_KEYS.map(([label, key]) => h('button', { class: 'chip', onclick: () => {
      const data = (key === '\t' ? input.value : '') + key;
      if (key === '\t') input.value = '';
      send(data);
    } }, label)));
    const start = async restart => {
      try { await api.post('/api/terminal/new', restart ? { restart: true } : {}); } catch (err) { fail(err); return; }
      poll.now();
    };
    $('#termnew').addEventListener('click', () => running
      ? confirmSheet('New terminal', 'End the running PowerShell on the PC and start a new one?', () => start(true), 'New')
      : start(false));
    return { stop: poll.stop, reset() { t = termEmpty(); since = 0; out.textContent = ''; if (xt) xt.reset(); } };
  })();

  /* the browser pane */
  const page = (() => {
    const img = $('#bshot'), bar = $('#burl'), stage = $('#bpage'), none = $('#bnone');
    let state = null, shotUrl = '', loading = false;
    // The shot is shown only once it has decoded (never the broken-image icon); a missing or undecodable one shows #bnone.
    const showShot = on => { img.hidden = !on; none.hidden = on; if (!on) img.removeAttribute('src'); };
    async function shot() {
      if (loading) return;
      loading = true;
      const mine = pc;
      let blob = null;
      try {
        const res = await send('/api/browser/shot', { cache: 'no-store' });
        if (res.ok) blob = await res.blob();
      } catch { /* the state poll reports a lost PC */ }
      let url = blob ? URL.createObjectURL(blob) : '';
      if (url) try { const next = new Image(); next.src = url; await next.decode(); } catch { URL.revokeObjectURL(url); url = ''; }
      loading = false;
      if (mine !== pc) { if (url) URL.revokeObjectURL(url); return; }
      if (shotUrl) URL.revokeObjectURL(shotUrl);
      shotUrl = url;
      if (url) img.src = url;
      showShot(!!url);
    }
    function draw() {
      const tabs = state.tabs || [], on = tabs.find(t => t.shown);
      $('#btabs').replaceChildren(...tabs.map(t => h('span', { class: t.shown ? 'btab on' : 'btab' },
        h('button', { onclick: () => act('tab', { index: t.index }) }, t.title || barUrl(t.url) || 'New tab'),
        h('button', { class: 'btabx', 'aria-label': 'Close tab', onclick: () => act('close', { index: t.index }) }, '✕'))),
        h('button', { class: 'iconbtn sm', 'aria-label': 'New tab', onclick: () => act('newtab') }, '+'));
      if (document.activeElement !== bar) bar.value = barUrl(on?.url);
      none.textContent = state.open ? 'No page to show yet.' : 'The browser pane is closed on the PC. + opens a tab.';
      $('#bfollow').classList.toggle('on', !!state.follow);
      $('#bfollowchip').classList.toggle('on', !!state.follow);
      $('#bmodel').classList.toggle('off', !state.follow);
      $('#binput').classList.toggle('on', !!state.input);
    }
    async function pull() {
      const mine = pc;
      let s;
      try { s = await api.get('/api/browser'); } catch (err) { if (mine === pc) fail(err); return; }
      if (mine !== pc) return;
      state = s;
      draw();
      shot();
    }
    const poll = poller(stage, 3000, pull);
    async function act(verb, body) {
      try { await api.post('/api/browser/' + verb, body); } catch (err) { fail(err); return; }
      poll.now();
    }
    bar.addEventListener('focus', () => { bar.value = state?.tabs?.find(t => t.shown)?.url || bar.value; bar.select(); });
    bar.addEventListener('blur', () => { if (state) draw(); });
    bar.addEventListener('keydown', e => {
      if (e.key !== 'Enter' || e.isComposing) return;
      e.preventDefault();
      const url = typedUrl(bar.value);
      if (url) { bar.blur(); act('navigate', { url }); }
    });
    $('#bback').addEventListener('click', () => act('back'));
    $('#bfwd').addEventListener('click', () => act('forward'));
    $('#breload').addEventListener('click', () => act('reload'));
    // A tap on the picture clicks there on the PC (a ring shows where); the letterbox around it does nothing.
    img.addEventListener('click', e => {
      const at = shotPoint(e.clientX, e.clientY, img.getBoundingClientRect(), img.naturalWidth, img.naturalHeight);
      if (!at) return;
      const box = stage.getBoundingClientRect(), ring = h('span', { class: 'ripple', 'aria-hidden': 'true' });
      ring.style.left = (e.clientX - box.left) + 'px';
      ring.style.top = (e.clientY - box.top) + 'px';
      stage.append(ring);
      setTimeout(() => ring.remove(), 700);
      act('tap', at);
    });
    const type = () => { const text = $('#btype').value; if (!text) return; $('#btype').value = ''; act('type', { text }); };
    $('#btypesend').addEventListener('click', type);
    $('#btype').addEventListener('keydown', e => { if (e.key === 'Enter' && !e.isComposing) { e.preventDefault(); type(); } });
    $('#bkeys').replaceChildren(...PAGE_KEYS.map(([label, key]) => h('button', { class: 'chip', onclick: () => act('key', { key }) }, label)));
    const options = async (name, on, undo) => {
      try { await api.post('/api/browser/options', { [name]: on }); poll.now(); } catch (err) { undo(); fail(err); }
    };
    // Follow the model is the chip and the ⋯ switch (and the pill on the page); main.js has flipped a switch already; a refusal flips back.
    const follow = on => { if (state) state.follow = on; $('#bfollowchip').classList.toggle('on', on); $('#bfollow').classList.toggle('on', on); $('#bmodel').classList.toggle('off', !on); };
    $('#bfollow').addEventListener('click', e => { const on = e.currentTarget.classList.contains('on'); follow(on); options('follow', on, () => follow(!on)); });
    $('#bfollowchip').addEventListener('click', e => { const on = !e.currentTarget.classList.contains('on'); follow(on); options('follow', on, () => follow(!on)); });
    $('#binput').addEventListener('click', e => { const sw = e.currentTarget, on = sw.classList.contains('on'); options('input', on, () => sw.classList.toggle('on', !on)); });
    // Keyboard opens the tray (slides); ⋯ opens the two switches, closed by a tap anywhere else.
    const tray = $('#btray'), kbd = $('#bkbd'), pop = $('#bpop'), more = $('#bmore');
    kbd.addEventListener('click', () => { const open = tray.classList.toggle('open'); kbd.classList.toggle('on', open); kbd.setAttribute('aria-expanded', open); });
    const popOpen = open => { pop.classList.toggle('open', open); more.classList.toggle('on', open); more.setAttribute('aria-expanded', open); };
    more.addEventListener('click', () => popOpen(!pop.classList.contains('open')));
    document.addEventListener('click', e => { if (pop.classList.contains('open') && !e.target.closest('#bpop, #bmore')) popOpen(false); });
    // Phone landscape and iPad: the bar sits at the right of the Browser screen's header, so the page reaches the bottom.
    const bbar = $('#bbar'), bbody = $('#browserbody'), bhead = $('#view-browser > .vhead');
    placeBar = () => {
      const top = bbody.parentElement?.id === 'browserhost' && document.body.matches('.landscape, .pinned');
      const to = top ? bhead : bbody;
      if (bbar.parentElement !== to) { popOpen(false); to.append(bbar); }
    };
    addEventListener('resize', () => placeBar());
    for (const q of [pinned, landscape]) q.addEventListener('change', () => placeBar()); // after main.js has set body.pinned/.landscape: resize fires first
    placeBar();
    return { stop: poll.stop };
  })();

  /* the workspace: a column beside the open chat (landscape, iPad; starts collapsed, resizable, width kept per device) or a sheet */
  const ws = $('#ws'), body = document.body;
  const device = () => body.classList.contains('pinned') ? 'ipad' : 'phone';
  const key = () => 'ao.wsWidth.' + device();
  let host = null;
  const size = w => {
    let saved = null;
    try { saved = localStorage.getItem(key()); } catch {}
    const v = wsClamp(w ?? saved, WS_MIN[device()], host?.clientWidth || innerWidth);
    ws.style.setProperty('--w', v + 'px');
    return v;
  };
  const sync = () => document.querySelectorAll('.wsbtn').forEach(b => b.classList.toggle('on', ws.parentElement === host && !ws.classList.contains('collapsed')));
  const place = () => {
    if (!host?.classList.contains('on')) return;
    const to = body.matches('.landscape, .pinned') ? host : $('#sheet-ws');
    if (ws.parentElement !== to) {
      if ($('#sheet-ws').classList.contains('open')) closeOverlays(); // rotated with the sheet open: it would stay, empty
      ws.classList.add('collapsed');
      to.append(ws);
    }
    size(); sync();
  };
  const tab = name => $(`#wsseg [data-wstab="${name}"]`).click();
  mountWs = (view, kind) => {
    if (host !== view) ws.classList.add('collapsed');
    host = view;
    ws.dataset.kind = kind;
    if (kind === 'chat' && $('#pane-run').classList.contains('on')) tab('files');
    mountBrowser($('#pane-browser')); // back from the Browser screen
    place();
    ws.dispatchEvent(new Event('mount')); // code.js draws a chat's Files
  };
  $('#wsseg').addEventListener('change', () => {
    const on = 'pane-' + $('#wsseg button.on').dataset.wstab;
    ws.querySelectorAll('.wsbody > .pane').forEach(p => p.classList.toggle('on', p.id === on));
  });
  document.addEventListener('click', e => {
    if (e.target.closest('[data-ws]')) { ws.classList.toggle('collapsed'); sync(); }
    const open = e.target.closest('[data-wsopen]');
    if (open) { tab(open.dataset.wsopen); openSheet('sheet-ws'); }
  });
  // The desktop's title bar in Remote (MainWindow.RemoteWeb.cs) opens a tab here: 'terminal', 'files' or 'browser'. With no chat or
  // code on screen, a new chat holds the workspace. 'files' opens the explorer instead (files.js, which Node can't import from here).
  window.aoOpenWorkspace = name => {
    if (name === 'files') return document.dispatchEvent(new Event('ao:files'));
    if (!host?.classList.contains('on')) { openRoot('chat', { id: null }); mountWs($('#view-chat'), 'chat'); }
    tab(name);
    if (ws.parentElement === host) { ws.classList.remove('collapsed'); sync(); } else openSheet('sheet-ws');
  };
  addEventListener('resize', place);
  for (const q of [pinned, landscape]) q.addEventListener('change', place); // a rotation: resize fires before body.pinned/.landscape change
  // Dragging the grab bar resizes the column.
  ws.querySelector('.wsgrip').addEventListener('pointerdown', e => {
    e.preventDefault();
    const grip = e.currentTarget, right = host.getBoundingClientRect().right;
    let w = 0;
    ws.classList.add('dragging');
    grip.setPointerCapture(e.pointerId);
    const move = ev => { w = size(right - ev.clientX); };
    const up = () => {
      ws.classList.remove('dragging');
      grip.removeEventListener('pointermove', move); grip.removeEventListener('pointerup', up); grip.removeEventListener('pointercancel', up);
      if (w) try { localStorage.setItem(key(), w); } catch {}
    };
    grip.addEventListener('pointermove', move); grip.addEventListener('pointerup', up); grip.addEventListener('pointercancel', up);
  });
}
