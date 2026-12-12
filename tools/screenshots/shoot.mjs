// Raw screenshots of the phone/tablet web app, from a throwaway `--webapp-dev` app (its own temp data, never your profile).
// Usage: node tools/screenshots/shoot.mjs <path to Y-LAI Lab.exe> <raw output folder>
// The app's API answers are rewritten on the way to the page (CDP Fetch): demo PCs, a demo account and tailnet, a fake Strata
// state (the real one is never asked or started) and this PC's name, user and home folder swapped out of every answer.
import { spawn } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { edge, sleep, until } from './cdp.mjs';

const [exe, out] = process.argv.slice(2);
if (!exe || !out) { console.error('usage: node shoot.mjs <Y-LAI Lab.exe> <raw output folder>'); process.exit(2); }
const APP = 48761, CDP = 9333, BASE = `http://127.0.0.1:${APP}/`;
const work = path.resolve(import.meta.dirname, '../../.scratch/screenshots'); // gitignored; deleted at the end
fs.mkdirSync(path.join(work, 'tmp'), { recursive: true });
fs.mkdirSync(out, { recursive: true });

/* ---------- the demo values ---------- */
const esc = s => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
const SCRUB = [ // [pattern, replacement], applied to every API answer and to the page's text
  ...[os.hostname(), process.env.COMPUTERNAME].filter(Boolean).map(n => [esc(n) + '[\\w-]*', 'Studio-PC']), // DNS and NetBIOS names
  [esc(os.homedir()), '~'],
  ['\\b' + esc(os.userInfo().username) + '\\b', 'you'],
  ['C:\\\\+dev\\\\+', '~/projects/'],
  ['home\\.tail0000\\.ts\\.net', 'studio-pc.lab.example.ts.net'],
  ['tail0000\\.ts\\.net', 'lab.example.ts.net'],
  ['dev@example\\.com', 'you@example.com'],
];
const scrub = s => SCRUB.reduce((t, [p, r]) => t.replace(new RegExp(p, 'gi'), r), s);
const pc = (name, online, self = false) => ({ pc: name, dnsName: name.toLowerCase() + '.lab.example.ts.net', online, self });
let round = 0;
const GB = 2 ** 30, wave = (base, amp, k) => Math.max(1, Math.min(99, base + amp * Math.sin(round / 2 + k) + 4 * Math.sin(round * 1.7 + k)));
const FAKE = { // path -> the answer the page gets (`body`: the app's own, parsed)
  '/api/pcs': () => [pc('Studio-PC', true, true), pc('Laptop', true), pc('Media-PC', false)],
  '/api/system': () => (round++, { pcs: [
    { key: 'self', name: 'Studio-PC', self: true, status: 'ok', now: { cpuPct: wave(38, 14, 0), ramUsed: 41.6 * GB, ramTotal: 64 * GB,
      gpuPct: wave(72, 18, 1), vramUsed: 13.9 * GB, vramTotal: 16 * GB, gpuTempC: 64, model: 'Qwen3-14B-Q4_K_M', busy: true } },
    { key: 'laptop', name: 'Laptop', self: false, status: 'ok', now: { cpuPct: wave(14, 6, 2), ramUsed: 9.2 * GB, ramTotal: 16 * GB,
      gpuPct: null, vramUsed: null, vramTotal: null, gpuTempC: null, model: null, busy: false } },
    { key: 'media', name: 'Media-PC', self: false, status: 'offline' }] }),
  '/api/strata': () => ({ state: 'off', seconds: 0, vision: true, projection: false, contexts: [32768, 65536, 131072], context: 65536 }),
  '/api/memory': () => ({ enabled: true, readOnly: false, kinds: ['fact', 'preference', 'decision', 'wording'], items: [ // newest first
    memo(4, 'decision', 'Uses Open-Meteo for forecasts', 'free and needs no API key'),
    memo(3, 'preference', 'Likes short answers with a code example'),
    memo(2, 'fact', 'Uses a dark theme in every editor', '', true),
    memo(1, 'preference', 'Prefers Python for scripts')] }),
};
function memo(id, kind, text, reason = '', off = false) {
  const created = Date.now() / 1000 - (5 - id) * 3 * 86400;
  return { id, kind, text, reason, created, updated: created, off };
}
// The agent pages start with Basalt (Strata's way: never asked or started): a 35B pack, its settings and the Model row's list.
const PACK = 'D:\\Models\\Qwen4-35B-A3B_basalt\\Qwen4-35B-A3B.basalt';
const EDIT = { // path pattern -> the app's own answer, parsed, changed
  '^/api/worker/[^/]+$': b => ({ ...b, startWith: { ...b.startWith, kind: 'basalt', preset: '', deleted: false,
    basalt: { pack: PACK, context: 131072, kv: 'int8', spec: 4, vision: false, uncensored: false, oneAtATime: true, ramReserve: 8192,
      kvResident: 0, residentGib: 0, vramReserve: 1024, pleIo: 'direct', drafter: '', learnPlacement: false, relaxedDrafting: false },
    packs: [{ path: PACK, name: 'Qwen4-35B-A3B', kv: ['int8', 'fp8'], refusal: false, defaults: null, drafters: [], takesTableIo: false,
      takesDrafter: false, vision: false, flashNext: false, missing: false }], engine: true } }),
  '^/api/basalt$': b => ({ ...b, state: 'off', error: null, since: 0 }), // never this PC's own Basalt state
};
const edit = (p, text) => Object.entries(EDIT).reduce((t, [re, fn]) => new RegExp(re).test(p) ? JSON.stringify(fn(JSON.parse(t))) : t, text);

/* ---------- the app and the browser ---------- */
const app = spawn(exe, ['--webapp-dev', String(APP)], { stdio: 'ignore', env: { ...process.env, TEMP: path.join(work, 'tmp'), TMP: path.join(work, 'tmp'),
  AO_DEMO_PICTURE: path.join(import.meta.dirname, 'demo-splash.jpg') } }); // the hero's picture chat
let browser;
try {
  await until(() => fetch(BASE + 'api/hello').then(r => r.ok), 60000);
  browser = await edge(CDP, path.join(work, 'edge'));
  const page = await browser.page();
  await page.send('Network.enable');
  await page.send('Network.setBypassServiceWorker', { bypass: true });
  await page.send('Page.enable');
  page.on('Fetch.requestPaused', async e => {
    const id = e.requestId, p = new URL(e.request.url).pathname;
    const reply = (body, headers = [{ name: 'Content-Type', value: 'application/json; charset=utf-8' }]) =>
      page.send('Fetch.fulfillRequest', { requestId: id, responseCode: 200, responseHeaders: headers, body: Buffer.from(body).toString('base64') });
    try {
      if (FAKE[p]) return await reply(JSON.stringify(FAKE[p]()));
      const type = e.responseHeaders?.find(h => h.name.toLowerCase() === 'content-type')?.value || '';
      if (e.responseStatusCode == null || !type.includes('json')) return await page.send('Fetch.continueRequest', { requestId: id });
      const { body, base64Encoded } = await page.send('Fetch.getResponseBody', { requestId: id });
      await page.send('Fetch.fulfillRequest', { requestId: id, responseCode: e.responseStatusCode,
        responseHeaders: e.responseHeaders.filter(h => h.name.toLowerCase() !== 'content-length'),
        body: Buffer.from(edit(p, scrub(base64Encoded ? Buffer.from(body, 'base64').toString() : body))).toString('base64') });
    } catch (err) { if (!p.endsWith('/events')) console.error(p, err.message); } // an event stream ends with its page
  });
  // Faked paths stop at the request (Strata's never reach the app); the rest are rewritten in their answer. Event streams pass.
  await page.send('Fetch.enable', { patterns: [...Object.keys(FAKE).map(p => ({ urlPattern: `*${p}*`, requestStage: 'Request' })),
    { urlPattern: '*/api/*', requestStage: 'Response' }] });
  await page.send('Page.addScriptToEvaluateOnNewDocument', { source: `(() => {
    const S = ${JSON.stringify(SCRUB)}.map(([p, r]) => [new RegExp(p, 'gi'), r]);
    const fix = () => { const w = document.createTreeWalker(document, NodeFilter.SHOW_TEXT); let n;
      while ((n = w.nextNode())) { const t = S.reduce((t, [p, r]) => t.replace(p, r), n.data); if (t !== n.data) n.data = t; } };
    new MutationObserver(fix).observe(document, { subtree: true, childList: true, characterData: true });
  })();` });

  const click = text => page.ev(`[...document.querySelectorAll('.view.on *, .tab, #drawer *, aside *, nav *')].filter(e => e.children.length < 4 &&
    e.textContent.trim().startsWith(${JSON.stringify(text)})).sort((a, b) => a.textContent.length - b.textContent.length)[0]?.click()`);
  const tap = sel => page.ev(`document.querySelector(${JSON.stringify(sel)}).click()`);
  const fresh = async (w, h) => { await page.size(w, h); await page.go(BASE); await sleep(500); };
  const shot = name => page.shot(path.join(out, name + '.png'));

  // Phone, portrait (the frame's status bar leaves the page 390x800) and landscape (844x390).
  await fresh(390, 800); await shot('p-chats');
  await tap('[data-drawer]'); await sleep(1500); await shot('p-drawer');
  await tap('#strata'); await sleep(1200); await shot('p-strata');
  await fresh(390, 800); await tap('[data-drawer]'); await sleep(800); await tap('[data-open="view-system"]');
  await sleep(21000); await shot('p-system'); // ten 2 s rounds: the sparklines fill in
  await fresh(390, 800); await click('Plan a weather'); await sleep(1500); await shot('p-chat');
  await fresh(390, 800); await click('Add the 7-day'); await sleep(1500); await click('Run'); await sleep(1000); await shot('p-code-run');
  await fresh(390, 800); await click('Settings'); await sleep(1200); await shot('p-settings');
  await fresh(844, 390); await click('Plan a weather'); await sleep(1500); await shot('l-chat');
  await fresh(844, 390); await click('Add the 7-day'); await sleep(1500); await click('Run'); await sleep(1000); await shot('l-code-run');
  // iPad Pro 13" (the frame's 24 px status bar leaves 1376x1008 landscape, 1032x1352 portrait): the drawer is pinned as a sidebar,
  // whose PC list pcs.js draws on a [data-drawer] click (its scrim then closed).
  const tablet = async (w, h, text, name) => {
    await fresh(w, h); await click(text); await sleep(1500); await tap('[data-drawer]'); await sleep(1200); await tap('#scrim'); await sleep(600); await shot(name);
  };
  await tablet(1376, 1008, 'Plan a weather', 't-chat');
  await tablet(1376, 1008, 'Add the 7-day', 't-code');
  await tablet(1032, 1352, 'Plan a weather', 't-portrait-chat');
  // Settings > Models & Agents > the first agent, on Basalt (EDIT); the phone's scrolled to START WITH and BASALT SETTINGS.
  const agent = async (w, h) => {
    await fresh(w, h); await click('Settings'); await sleep(1200); await click(w > 900 ? 'Models & Agents' : 'Agents'); await sleep(1500);
    await tap('#workerlist .item-text'); await sleep(2500);
  };
  await agent(390, 800);
  await page.ev(`document.querySelector('#view-agent .vbody').scrollTop = document.querySelector('.startwithcard').offsetTop - 12`);
  await sleep(500); await shot('p-model-settings');
  await agent(1032, 1352); await shot('t-model-settings');
  await fresh(390, 800); await tap('[data-drawer]'); await sleep(800); await tap('[data-open="view-memory"]'); await sleep(1500); await shot('p-memory');
  // the README's hero (hero-frame.html): the picture chat on the phone and the iPad
  await fresh(390, 800); await click('Make splash art'); await sleep(2500); await shot('p-hero');
  await tablet(1376, 1008, 'Make splash art', 't-hero');
  console.log('raw shots in', out);
} finally {
  await browser?.close();
  app.kill();
  await until(() => app.exitCode !== null || app.signalCode !== null, 10000).catch(() => {});
  fs.rmSync(work, { recursive: true, force: true, maxRetries: 10, retryDelay: 500 });
}
