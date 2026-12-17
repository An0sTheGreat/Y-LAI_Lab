// The web app lock's sign-in screen (index.html #lock), like signing in to Windows: the owner's picture, "Hello, {name}", the PIN
// or password box with a go arrow, and "Sign-in options" to switch when both are set. main.js awaits signIn() before the app
// loads and sets it as api.onLocked, so a 401 Locked mid-session brings the screen back and the request is sent again.
import { api, apiUrl, setToken, baseOf } from './api.js';

// What the PIN box keeps of what was typed: digits only, at most 8. Pure.
export const pinDigits = s => String(s).replace(/\D/g, '').slice(0, 8);

// Which box the sign-in shows for /api/lock/state: null (the lock is off, or the kept token is still live: no screen), 'unset' (on with nothing set: a hand-edited
// settings file), 'pin' (first whenever a PIN is set) or 'password'; `chosen` is the Sign-in options pick, kept only when both are set. Pure.
export const lockBox = (state, chosen) => !state?.locked || state.signedIn ? null : !state.passwordSet ? 'unset'
  : state.pin && state.password ? (chosen === 'password' ? 'password' : 'pin') : state.pin ? 'pin' : 'password';

// The PCs the sign-in offers, from the last good /api/pcs this page kept (main.js rememberPcs): {pc, dnsName, base, current}
// for each with a DNS name, `current` the one the app talks to (`base`), in the list's order. Pure.
export const lockPcs = (pcs, base, here) => (Array.isArray(pcs) ? pcs : []).filter(p => p?.dnsName)
  .map(p => ({ pc: p.pc || p.dnsName, dnsName: p.dnsName, base: baseOf(p.dnsName, here) })).map(p => ({ ...p, current: p.base === base }));

const kept = key => { try { return JSON.parse(localStorage.getItem(key)); } catch { return null; } };
const pcLabel = pc => (kept('ao.pcAliases') || {})[pc.dnsName.replace(/\.$/, '').toLowerCase()] || pc.pc; // main.js pcAlias

// Resolves once signed in, or at once when the lock is off (or the state can't be read: the request that follows says why).
// Every caller waiting meanwhile shares the one screen. `start`: the app's first sign-in, before anything loaded.
let pending = null;
export const signIn = (start = false) => pending ||= show(start === true).finally(() => { pending = null; });

// With more than one PC known, the screen opens on Choose a PC (each a button with its online state, checked through its
// /api/hello, which needs no sign-in); a tap shows that PC's own sign-in, and "Other PCs" goes back. Picking another PC
// talks to it from then on (as main.js usePc); mid-session the app then reloads on it once signed in.
async function show(start) {
  let state;
  try { state = await api.get('/api/lock/state'); } catch { return; }
  let box = lockBox(state);
  if (!box) return;
  const $ = s => document.getElementById(s);
  const screen = $('lock'), form = $('lockform'), input = $('lockinput'), go = $('lockgo'), msg = $('lockmsg'), opts = $('lockopts');
  const login = $('locklogin'), chooser = $('lockpcs'), back = $('lockback'), from = api.base;
  const pcs = lockPcs(kept('ao.pcs'), api.base, location.host);
  const greet = () => {
    const name = state.name || state.pcName || '';
    $('lockinitial').textContent = (name || '?')[0].toUpperCase();
    const pic = $('lockimg');
    pic.hidden = false;
    pic.onerror = () => { pic.hidden = true; }; // no picture set: the initial shows
    pic.src = apiUrl('/api/profile/picture');
    $('lockhello').textContent = name ? 'Hello, ' + name : 'Hello';
    $('lockpc').textContent = state.pcName || '';
  };
  const draw = () => {
    const pin = box === 'pin';
    form.hidden = box === 'unset';
    $('lockunset').hidden = box !== 'unset';
    opts.hidden = !(state.pin && state.password);
    input.value = '';
    input.placeholder = pin ? 'PIN' : 'Password';
    input.setAttribute('aria-label', input.placeholder);
    input.inputMode = pin ? 'numeric' : 'text';
    input.autocomplete = pin ? 'off' : 'current-password';
    msg.textContent = '';
    if (!form.hidden) input.focus();
  };
  const shake = () => { form.classList.remove('shake'); void form.offsetWidth; form.classList.add('shake'); }; // offsetWidth restarts the animation
  const shell = document.querySelector('.shell'), focused = document.activeElement;
  shell.inert = true; // nothing behind the sign-in can be tabbed to
  screen.hidden = false;
  return new Promise(resolve => {
    const done = () => {
      screen.hidden = true;
      shell.inert = false;
      input.value = '';
      if (!start && api.base !== from) { location.reload(); return; } // signed in on another PC mid-session: the app starts again on it
      if (focused?.isConnected) focused.focus();
      resolve();
    };
    const showLogin = () => { chooser.hidden = true; login.hidden = false; back.hidden = pcs.length < 2; greet(); draw(); };
    const choose = () => {
      login.hidden = true;
      chooser.hidden = false;
      $('lockpclist').replaceChildren(...pcs.map(pc => {
        const status = document.createElement('small'), dot = document.createElement('i'), name = document.createElement('b');
        const b = document.createElement('button');
        b.type = 'button';
        b.className = 'lockpcbtn' + (pc.current ? ' current' : '');
        dot.className = 'dot';
        name.textContent = pcLabel(pc);
        status.textContent = 'Checking…';
        b.append(dot, name, status);
        fetch(pc.base + '/api/hello', { credentials: 'omit', signal: AbortSignal.timeout(5000) })
          .then(r => r.ok, () => false).then(on => { status.textContent = on ? 'Online' + (pc.current ? ' · last used' : '') : 'Offline'; dot.classList.toggle('off', !on); });
        b.onclick = () => pick(pc, b);
        return b;
      }));
    };
    const pick = async (pc, b) => {
      if (pc.base !== api.base) {
        b.disabled = true;
        const was = [api.base, localStorage.getItem('ao.lastPc')];
        api.base = pc.base;
        try {
          const next = await api.get('/api/lock/state');
          localStorage.setItem('ao.lastPc', pc.dnsName.replace(/\.$/, ''));
          setToken(''); // a token is one PC's: this PC's lock asks for its own
          state = next;
          pcs.forEach(p => { p.current = p === pc; });
        } catch {
          api.base = was[0];
          b.querySelector('small').textContent = 'Offline';
          b.querySelector('.dot').classList.add('off');
          return;
        } finally { b.disabled = false; }
        if (!(box = lockBox(state))) { done(); return; } // that PC's lock is off
      }
      showLogin();
    };
    back.onclick = choose;
    if (pcs.length > 1) choose(); else showLogin();
    opts.onclick = () => { box = lockBox(state, box === 'pin' ? 'password' : 'pin'); draw(); };
    input.oninput = () => { if (box === 'pin') input.value = pinDigits(input.value); msg.textContent = ''; };
    form.onsubmit = async e => {
      e.preventDefault();
      if (!input.value || go.disabled) return;
      if (box === 'pin' && pinDigits(input.value).length < 4) { shake(); return; } // too short to be a PIN: no try used
      go.disabled = true;
      try {
        setToken((await api.post('/api/unlock', { password: input.value })).token);
        done();
      } catch (err) {
        msg.textContent = err.status === 401 ? 'Wrong password'
          : err.status === 429 ? `Too many tries — wait ${err.body?.retryAfter ?? ''} s`
          : err.message === 'NoPassword' ? 'Set a password or PIN on the PC (Settings > Security)' : err.message;
        input.value = '';
        shake();
        input.focus();
      } finally { go.disabled = false; }
    };
  });
}
