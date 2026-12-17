import test from 'node:test';
import assert from 'node:assert/strict';
import { withFt, apiUrl, setToken, api } from '../js/api.js';
import { pinDigits, lockBox, lockPcs } from '../js/lock.js';
import { readFileSync } from 'node:fs';

test('index.html has the sign-in screen lock.js wires, hidden until the lock asks', () => {
  const html = readFileSync(new URL('../index.html', import.meta.url), 'utf8');
  assert.match(html, /<div class="lock" id="lock" hidden>/);
  for (const id of ['lockinitial', 'lockimg', 'lockhello', 'lockpc', 'lockform', 'lockinput', 'lockgo', 'lockmsg', 'lockopts', 'lockunset', 'i-go'])
    assert.match(html, new RegExp(`id="${id}"`), id);
});

test('the token goes on every /api/ URL, after ? or &, encoded', () => {
  assert.equal(withFt('/api/settings', 't'), '/api/settings?ft=t');
  assert.equal(withFt('/api/file?path=a.png', 't'), '/api/file?path=a.png&ft=t');
  assert.equal(withFt('https://laptop.tail0000.ts.net/api/images/preview?frame=3', 'a+b/c'),
    'https://laptop.tail0000.ts.net/api/images/preview?frame=3&ft=a%2Bb%2Fc');
});

test('no token, or a URL not under /api/, is left alone', () => {
  assert.equal(withFt('/api/settings', ''), '/api/settings');
  for (const url of ['/styles.css', 'blob:https://pc/1', 'data:image/png;base64,x', '/apiary', 'https://pc/x/api/y'])
    assert.equal(withFt(url, 't'), url);
});

test("apiUrl: the PC's base, then the path with the token held in memory", () => {
  try {
    api.base = 'https://laptop.tail0000.ts.net';
    setToken('tok');
    assert.equal(apiUrl('/api/file?path=x'), 'https://laptop.tail0000.ts.net/api/file?path=x&ft=tok');
    setToken('');
    assert.equal(apiUrl('/api/file?path=x'), 'https://laptop.tail0000.ts.net/api/file?path=x');
  } finally { api.base = ''; setToken(''); }
});

test('a 401 Locked asks for the sign-in, then sends again with the new token', async () => {
  const urls = [];
  const was = globalThis.fetch;
  globalThis.fetch = async url => {
    urls.push(url);
    return url.includes('ft=new')
      ? new Response('{"ok":true}', { status: 200 })
      : new Response('{"error":"Locked"}', { status: 401 });
  };
  let asked = 0;
  api.onLocked = async () => { asked++; setToken('new'); };
  try {
    assert.deepEqual(await api.get('/api/settings'), { ok: true });
    assert.equal(asked, 1);
    assert.deepEqual(urls, ['/api/settings', '/api/settings?ft=new']);
  } finally { globalThis.fetch = was; api.onLocked = null; setToken(''); }
});

test('a wrong password (401, not Locked) is an error, no sign-in loop', async () => {
  const was = globalThis.fetch;
  globalThis.fetch = async () => new Response('{"error":"WrongPassword"}', { status: 401 });
  let asked = 0;
  api.onLocked = async () => { asked++; };
  try {
    await assert.rejects(api.post('/api/unlock', { password: 'x' }), err => err.status === 401 && err.message === 'WrongPassword');
    assert.equal(asked, 0);
  } finally { globalThis.fetch = was; api.onLocked = null; }
});

test('the PIN box keeps digits only, at most 8', () => {
  assert.equal(pinDigits('12a3 4'), '1234');
  assert.equal(pinDigits('1234567890'), '12345678');
  assert.equal(pinDigits('abc'), '');
});

test('which box the sign-in shows', () => {
  assert.equal(lockBox({ locked: false, passwordSet: true, pin: true, password: true }), null); // lock off: no screen
  assert.equal(lockBox(null), null);
  assert.equal(lockBox({ locked: true, signedIn: true, passwordSet: true, pin: true, password: true }), null); // a kept token still live: no screen
  assert.equal(lockBox({ locked: true, passwordSet: false, pin: false, password: false }), 'unset'); // a hand-edited settings file
  assert.equal(lockBox({ locked: true, passwordSet: true, pin: true, password: false }), 'pin');
  assert.equal(lockBox({ locked: true, passwordSet: true, pin: false, password: true }), 'password');
  assert.equal(lockBox({ locked: true, passwordSet: true, pin: true, password: true }), 'pin'); // the PIN first
  assert.equal(lockBox({ locked: true, passwordSet: true, pin: true, password: true }, 'password'), 'password'); // Sign-in options
  assert.equal(lockBox({ locked: true, passwordSet: true, pin: true, password: false }, 'password'), 'pin'); // only the set one
});

test('a stream the lock ended reopens at once on sign-in, with the new token', () => {
  const made = [];
  globalThis.EventSource = class { constructor(url) { this.url = url; made.push(this); } close() {} };
  try {
    const stop = api.events('c1', () => {});
    made[0].onerror(); // the token was revoked: the stream ends and waits to retry
    setToken('fresh');
    assert.equal(made.length, 2);
    assert.equal(made[1].url, '/api/conversation/c1/events?ft=fresh');
    stop();
  } finally { delete globalThis.EventSource; setToken(''); }
});

test('a late 401 from an old token does not bring the sign-in back: one resend with the new token', async () => {
  const was = globalThis.fetch;
  const urls = [];
  let release;
  const gate = new Promise(r => { release = r; });
  globalThis.fetch = async url => {
    urls.push(url);
    if (url.includes('ft=new')) return new Response('{"ok":true}', { status: 200 });
    await gate;
    return new Response('{"error":"Locked"}', { status: 401 });
  };
  let asked = 0;
  api.onLocked = async () => { asked++; };
  try {
    setToken('old');
    const p = api.get('/api/settings');
    setToken('new'); // signed in while the request was in flight
    release();
    assert.deepEqual(await p, { ok: true });
    assert.equal(asked, 0);
    assert.deepEqual(urls, ['/api/settings?ft=old', '/api/settings?ft=new']);
  } finally { globalThis.fetch = was; api.onLocked = null; setToken(''); }
});

test('a sign-in that sets no token is not followed by a resend: the 401 comes back', async () => {
  const was = globalThis.fetch;
  let sent = 0;
  globalThis.fetch = async () => { sent++; return new Response('{"error":"Locked"}', { status: 401 }); };
  api.onLocked = async () => {};
  try {
    await assert.rejects(api.get('/api/settings'), err => err.status === 401 && err.message === 'Locked');
    assert.equal(sent, 1);
  } finally { globalThis.fetch = was; api.onLocked = null; setToken(''); }
});

test('the PIN box takes a paste whole: no maxLength cutting it before pinDigits', () => {
  assert.equal(pinDigits('1234-5678'), '12345678');
  assert.doesNotMatch(readFileSync(new URL('../js/lock.js', import.meta.url), 'utf8'), /maxLength\s*=\s*8/);
});

test('lockPcs: the kept PCs with a DNS name, each with its API base, the one the app talks to marked', () => {
  const kept = [{ pc: 'DESK', dnsName: 'desk.tail.ts.net.', self: true }, { pc: 'LAP', dnsName: 'lap.tail.ts.net' }, { pc: 'OLD' }];
  assert.deepEqual(lockPcs(kept, 'https://lap.tail.ts.net', 'desk.tail.ts.net'), [
    { pc: 'DESK', dnsName: 'desk.tail.ts.net.', base: '', current: false },
    { pc: 'LAP', dnsName: 'lap.tail.ts.net', base: 'https://lap.tail.ts.net', current: true }]);
  assert.deepEqual(lockPcs(null, '', 'x'), []);
});
