// The web app lock's sign-in screen (index.html #lock), like signing in to Windows: the owner's picture, "Hello, {name}", the PIN
// or password box with a go arrow, and "Sign-in options" to switch when both are set. main.js awaits signIn() before the app
// loads and sets it as api.onLocked, so a 401 Locked mid-session brings the screen back and the request is sent again.
import { api, apiUrl, setToken } from './api.js';

// What the PIN box keeps of what was typed: digits only, at most 8. Pure.
export const pinDigits = s => String(s).replace(/\D/g, '').slice(0, 8);

// Which box the sign-in shows for /api/lock/state: null (the lock is off, or the kept token is still live: no screen), 'unset' (on with nothing set: a hand-edited
// settings file), 'pin' (first whenever a PIN is set) or 'password'; `chosen` is the Sign-in options pick, kept only when both are set. Pure.
export const lockBox = (state, chosen) => !state?.locked || state.signedIn ? null : !state.passwordSet ? 'unset'
  : state.pin && state.password ? (chosen === 'password' ? 'password' : 'pin') : state.pin ? 'pin' : 'password';

// Resolves once signed in, or at once when the lock is off (or the state can't be read: the request that follows says why).
// Every caller waiting meanwhile shares the one screen.
let pending = null;
export const signIn = () => pending ||= show().finally(() => { pending = null; });

async function show() {
  let state;
  try { state = await api.get('/api/lock/state'); } catch { return; }
  let box = lockBox(state);
  if (!box) return;
  const $ = s => document.getElementById(s);
  const screen = $('lock'), form = $('lockform'), input = $('lockinput'), go = $('lockgo'), msg = $('lockmsg'), opts = $('lockopts');
  const name = state.name || state.pcName || '';
  $('lockinitial').textContent = (name || '?')[0].toUpperCase();
  const pic = $('lockimg');
  pic.hidden = false;
  pic.onerror = () => { pic.hidden = true; }; // no picture set: the initial shows
  pic.src = apiUrl('/api/profile/picture');
  $('lockhello').textContent = name ? 'Hello, ' + name : 'Hello';
  $('lockpc').textContent = state.pcName || '';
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
  const shell = document.querySelector('.shell'), back = document.activeElement;
  shell.inert = true; // nothing behind the sign-in can be tabbed to
  screen.hidden = false;
  draw();
  return new Promise(resolve => {
    opts.onclick = () => { box = lockBox(state, box === 'pin' ? 'password' : 'pin'); draw(); };
    input.oninput = () => { if (box === 'pin') input.value = pinDigits(input.value); msg.textContent = ''; };
    form.onsubmit = async e => {
      e.preventDefault();
      if (!input.value || go.disabled) return;
      if (box === 'pin' && pinDigits(input.value).length < 4) { shake(); return; } // too short to be a PIN: no try used
      go.disabled = true;
      try {
        setToken((await api.post('/api/unlock', { password: input.value })).token);
        screen.hidden = true;
        shell.inert = false;
        if (back?.isConnected) back.focus();
        input.value = '';
        resolve();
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
