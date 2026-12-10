// The PC's API. `api.base` is the PC's origin ('' = this page's own). A failure throws an Error with .status (0 = unreachable) and
// .body (the server's JSON answer, e.g. a 400's {errors}).

// parseSse(chunk, state): the events this chunk completes; `state` carries a split frame to the next call. Pure.
export function parseSse(chunk, state = {}) {
  const frames = ((state.rest || '') + chunk).replace(/\r\n?/g, '\n').split('\n\n');
  state.rest = frames.pop();
  const out = [];
  for (const f of frames) {
    const data = f.split('\n').filter(l => l.startsWith('data:')).map(l => l.slice(5).replace(/^ /, '')).join('\n');
    if (!data) continue; // a comment
    try { out.push(JSON.parse(data)); } catch { /* not JSON: skipped */ }
  }
  return out;
}

export const WATCHDOG = 45000;

// The next retry wait: doubles from 1 s up to 15 s.
export const nextWait = ms => Math.min(ms * 2, 15000);

// What an API error does: 'reload' for the signed-out 403 (the server then answers the page with signedout.html) unless this
// tab already reloaded for it (`reloaded`: no reload loop when a cached page keeps getting it), 'lost' when unreachable, else 'toast'.
export const failAction = (err, reloaded) =>
  err?.status === 0 ? 'lost' : err?.status === 403 && err.message === 'SignedOut' && !reloaded ? 'reload' : 'toast';

// The tailnet of a Tailscale DNS name: "home.tail0000.ts.net." -> "tail0000.ts.net".
export const tailnetOf = dnsName => (dnsName || '').replace(/\.$/, '').split('.').slice(1).join('.');

// The API base for a PC's DNS name: its https origin, or '' (this page's own origin) for the page's own PC (`here`) or none.
export const baseOf = (host, here) => {
  const h = (host || '').replace(/\.$/, '').toLowerCase();
  return !h || h === here.toLowerCase() ? '' : 'https://' + h;
};

// The base the app starts on: the remembered PC's if `probe(base)` (its /api/hello) resolves, else this page's own. A probe
// that fails with a 4xx answer (.status: the PC refused, 403/404) calls `forget`; one that is off, too slow or errors (5xx) keeps it.
export async function startBase(remembered, here, probe, forget) {
  const base = baseOf(remembered, here);
  if (!base) return '';
  try { await probe(base); return base; } catch (err) { if (err?.status >= 400 && err.status < 500) forget?.(); return ''; }
}

// Whether the remembered PC is gone: a fresh /api/pcs (`pcs`) whose own PC is on the tailnet (a dnsName) no longer lists it.
export const gone = (remembered, pcs) => !!remembered && pcs.some(pc => pc.self && pc.dnsName) &&
  !pcs.some(pc => pc.dnsName && baseOf(pc.dnsName, remembered) === '');

// `fn` wrapped so only its latest call settles: an earlier call still in flight never resolves or rejects (a late answer from
// the PC the app no longer talks to is dropped).
export function latestOnly(fn) {
  let calls = 0;
  return (...args) => {
    const mine = ++calls;
    return new Promise((resolve, reject) => fn(...args).then(
      v => { if (mine === calls) resolve(v); },
      e => { if (mine === calls) reject(e); }));
  };
}

// The web app lock's token (POST /api/unlock), kept in this origin's localStorage so a reload (a pull to refresh) stays signed in;
// the PC ends it after an hour unused, and the next request then asks for the sign-in again.
const KEY = 'ao.ft';
const store = globalThis.localStorage;
let token = store?.getItem(KEY) || '';
const onToken = new Set(); // open event streams, which reconnect at once with a new token
export const setToken = t => {
  token = t || '';
  try { token ? store?.setItem(KEY, token) : store?.removeItem(KEY); } catch { } // private mode: memory only
  onToken.forEach(f => f());
};

// `url` with the token as ?ft= (or &ft=) when it points under /api/ (on this page's origin or a PC's); anything else as it is. Pure.
export const withFt = (url, ft) => !ft || !/^(https?:\/\/[^/?#]+)?\/api\//.test(url) ? url
  : url + (url.includes('?') ? '&' : '?') + 'ft=' + encodeURIComponent(ft);

// The URL of an API path on the PC the app talks to, with the token: for every URL the app builds (pictures, previews, streams).
export const apiUrl = path => withFt(api.base + path, token);

// fetch with the token. A 401 Locked (no token, or one that expired) waits for the sign-in (api.onLocked, set by main.js), then
// sends again. Resolves to the Response; unreachable rejects with .status 0, an abort with the AbortError.
export async function send(path, init) {
  let res;
  const used = token;
  try { res = await fetch(apiUrl(path), { credentials: 'omit', ...init }); }
  catch (err) { if (err?.name === 'AbortError') throw err; throw Object.assign(new Error('The PC could not be reached'), { status: 0 }); }
  if (res.status === 401 && api.onLocked && (await res.clone().json().catch(() => null))?.error === 'Locked') {
    if (token === used) await api.onLocked(); // a late 401 for a token already replaced: no sign-in, just the resend
    if (token !== used) return send(path, init);
  }
  return res;
}

// send() that resolves to the JSON answer and throws a refusal as an Error (.status, .body); `init` as fetch's (a raw body, a signal).
export async function call(path, init) {
  const res = await send(path, init);
  const body = await res.json().catch(() => null);
  if (!res.ok) throw Object.assign(new Error(body?.error || `HTTP ${res.status}`), { status: res.status, body });
  return body;
}

export const api = {
  base: '',
  get: path => call(path),
  post: (path, body) => call(path, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body ?? {}) }),
  // Resolves to the file's saved path on the PC.
  upload: async file => (await call('/api/upload', {
    method: 'POST', body: file,
    headers: { 'Content-Type': file.type || 'application/octet-stream', 'X-File-Name': encodeURIComponent(file.name || 'photo') },
  })).path,
  // Dictation: 16 kHz mono 16-bit PCM (an Int16Array) to the PC, which answers { text }.
  dictate: pcm => call('/api/dictate', { method: 'POST', body: pcm, headers: { 'Content-Type': 'application/octet-stream' } }),
  // Live events for a conversation; reconnects with a 1 to 15 s backoff (each connection starts with the server's hello). Returns stop().
  // onDrop(n): the n-th failure in a row (EventSource cannot tell a 403/404 from a drop; the caller can ask the API).
  // Watchdog: a connection with no frame for WATCHDOG ms (half-open after a network switch) is dropped and reopened. EventSource
  // hides SSE comments, so the server's keepalive is a {"e":"ping"} event (every 15 s): it feeds the watchdog and goes no further.
  events(id, onEvent, onDrop) {
    let es, timer, dog, wait = 1000, stopped = false, drops = 0;
    const drop = () => {
      clearTimeout(dog);
      es.close();
      if (!stopped) { timer = setTimeout(open, wait); wait = nextWait(wait); onDrop?.(++drops); }
    };
    const fed = () => { clearTimeout(dog); dog = setTimeout(drop, WATCHDOG); };
    const open = () => {
      timer = 0;
      es = new EventSource(apiUrl('/api/conversation/' + encodeURIComponent(id) + '/events'));
      fed();
      es.onopen = () => { wait = 1000; drops = 0; fed(); };
      es.onmessage = m => { fed(); try { const ev = JSON.parse(m.data); if (ev?.e !== 'ping') onEvent(ev); } catch { /* not JSON: skipped */ } };
      es.onerror = drop;
    };
    // Signed in again: a stream the lock ended (waiting to retry) reopens now, with the new token.
    const now = () => { if (!stopped && timer) { clearTimeout(timer); wait = 1000; open(); } };
    onToken.add(now);
    open();
    return () => { stopped = true; onToken.delete(now); clearTimeout(timer); clearTimeout(dog); es?.close(); };
  },
};
