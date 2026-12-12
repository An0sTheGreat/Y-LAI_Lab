// Frames shoot.mjs's raw shots with phone-frame.html / ipad-frame.html into the README's pictures.
// Usage: node tools/screenshots/frame.mjs <raw folder> <output folder, e.g. docs/images>
import fs from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { edge } from './cdp.mjs';

const [raw, out] = process.argv.slice(2).map(p => p && path.resolve(p));
if (!raw || !out) { console.error('usage: node frame.mjs <raw folder> <output folder>'); process.exit(2); }
const work = path.resolve(import.meta.dirname, '../../.scratch/screenshots-frame'); // gitignored; deleted at the end
const file = name => pathToFileURL(path.join(import.meta.dirname, name)).href + '?';
const PHONE = file('phone-frame.html'), IPAD = file('ipad-frame.html'), HERO = file('hero-frame.html');
const img = (key, n) => `&${key}=` + encodeURIComponent(pathToFileURL(path.join(raw, n + '.png')).href);
// the README's opening picture also needs the desktop app's hero-desktop.png (its --screenshots run) copied into the raw folder
const hero = fs.existsSync(path.join(raw, 'hero-desktop.png')) ? [['hero', 1600, 900, HERO + img('desk', 'hero-desktop') + img('ipad', 't-hero') + img('phone', 'p-hero')]] : [];
// [picture, window width, height, frame page + params]: the window is the screen plus 2 x (60 padding + bezel).
const jobs = [
  ['phone-chats', 540, 990, PHONE + img('img', 'p-chats')],
  ['phone-chat', 540, 990, PHONE + img('img', 'p-chat')],
  ['phone-drawer', 540, 990, PHONE + img('img', 'p-drawer')],
  ['phone-strata', 540, 990, PHONE + img('img', 'p-strata')],
  ['phone-system', 540, 990, PHONE + img('img', 'p-system')],
  ['phone-code', 540, 990, PHONE + img('img', 'p-code-run')],
  ['phone-settings', 540, 990, PHONE + img('img', 'p-settings')],
  ['phone-model-settings', 540, 990, PHONE + img('img', 'p-model-settings')],
  ['phone-memory', 540, 990, PHONE + img('img', 'p-memory')],
  ['phone-landscape-chat', 990, 540, PHONE + 'orient=landscape' + img('img', 'l-chat')],
  ['phone-landscape-code', 990, 540, PHONE + 'orient=landscape' + img('img', 'l-code-run')],
  ['phone-hero', 1500, 1010, PHONE + 'orient=both' + img('img', 'p-chat') + img('img2', 'l-code-run')],
  ['ipad-hero', 1530, 1186, IPAD + 'orient=landscape' + img('img', 't-chat')],
  ['ipad-landscape-code', 1530, 1186, IPAD + 'orient=landscape' + img('img', 't-code')],
  ['ipad-portrait-chat', 1186, 1530, IPAD + 'orient=portrait' + img('img', 't-portrait-chat')],
  ['ipad-model-settings', 1186, 1530, IPAD + 'orient=portrait' + img('img', 't-model-settings')],
  ...hero,
];
const browser = await edge(9334, work);
try {
  const page = await browser.page();
  for (const [name, w, h, url] of jobs) {
    await page.size(w, h);
    await page.go(url, 1500);
    await page.shot(path.join(out, name + '.png'));
  }
  console.log(jobs.length, 'pictures in', out);
} finally {
  await browser.close();
  fs.rmSync(work, { recursive: true, force: true, maxRetries: 10, retryDelay: 500 });
}
