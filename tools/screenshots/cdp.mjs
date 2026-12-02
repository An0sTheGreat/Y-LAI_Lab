// A tiny Chrome DevTools Protocol client for headless Edge (no dependencies; Node 22+ for the global WebSocket).
import { spawn } from 'node:child_process';
import fs from 'node:fs';

export const sleep = ms => new Promise(r => setTimeout(r, ms));
export const EDGE = process.env.EDGE || 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe';

// fn() until it returns something truthy (errors count as not yet), at most `ms`.
export async function until(fn, ms = 30000) {
  for (const end = Date.now() + ms; ; await sleep(300)) {
    try { const v = await fn(); if (v) return v; } catch { /* not yet */ }
    if (Date.now() > end) throw new Error('timed out');
  }
}

async function connect(url) {
  const ws = new WebSocket(url);
  await new Promise((ok, no) => { ws.onopen = ok; ws.onerror = no; });
  let id = 0;
  const pending = new Map(), handlers = new Map();
  ws.onmessage = e => {
    const m = JSON.parse(e.data);
    if (m.id) { pending.get(m.id)?.(m); pending.delete(m.id); } else handlers.get(m.method)?.(m.params);
  };
  const send = (method, params = {}) => new Promise((ok, no) => {
    const i = ++id;
    pending.set(i, m => m.error ? no(new Error(`${method}: ${m.error.message}`)) : ok(m.result));
    ws.send(JSON.stringify({ id: i, method, params }));
  });
  return { ws, send, on: (method, fn) => handlers.set(method, fn) };
}

// Headless Edge on `port` with its own profile folder. page() opens a tab; close() shuts the browser down.
export async function edge(port, profile) {
  const proc = spawn(EDGE, ['--headless=new', `--remote-debugging-port=${port}`, `--user-data-dir=${profile}`, '--no-first-run',
    '--no-default-browser-check', '--hide-scrollbars', '--allow-file-access-from-files', 'about:blank'], { stdio: 'ignore' });
  const { webSocketDebuggerUrl } = await until(() => fetch(`http://127.0.0.1:${port}/json/version`).then(r => r.json()));
  const browser = await connect(webSocketDebuggerUrl);
  return {
    async page() {
      const t = await (await fetch(`http://127.0.0.1:${port}/json/new?about:blank`, { method: 'PUT' })).json();
      const c = await connect(t.webSocketDebuggerUrl);
      return {
        ...c,
        ev: async x => (await c.send('Runtime.evaluate', { expression: x, awaitPromise: true, returnByValue: true })).result?.value,
        size: (width, height, deviceScaleFactor = 2) =>
          c.send('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor, mobile: false }),
        go: async (url, wait = 3000) => { await c.send('Page.navigate', { url }); await sleep(wait); },
        shot: async file => fs.writeFileSync(file, Buffer.from((await c.send('Page.captureScreenshot', { format: 'png' })).data, 'base64')),
      };
    },
    async close() {
      browser.ws.send(JSON.stringify({ id: 1e9, method: 'Browser.close' })); // no answer comes: the browser is gone
      await until(() => proc.exitCode !== null, 15000).catch(() => proc.kill());
    },
  };
}
