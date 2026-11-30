// The Text to Speech tab (tts.html) inside the desktop app's WebView2. It talks to C# (TtsBridge.cs) over chrome.webview:
//   call(cmd, args) -> Promise: sends { id, cmd, args }; resolves with the reply's result, rejects with its error text.
//   on(evt, fn): fn(data) for every { event, data } C# pushes ("theme": the window's colours).
// The sub-tab is the hash: #studio, #voices, #reading, #dictation.
'use strict';

const pending = new Map();
const listeners = {};
let lastId = 0;

function call(cmd, args = {}) {
  return new Promise((resolve, reject) => {
    const id = ++lastId;
    pending.set(id, { resolve, reject });
    chrome.webview.postMessage({ id, cmd, args });
  });
}

function on(evt, fn) {
  (listeners[evt] ||= []).push(fn);
}

chrome.webview.addEventListener('message', e => {
  const m = e.data;
  if (m.event !== undefined) {
    for (const fn of listeners[m.event] || []) fn(m.data);
    return;
  }
  const p = pending.get(m.id);
  if (!p) return;
  pending.delete(m.id);
  if (m.ok) p.resolve(m.result);
  else p.reject(m.error);
});

on('theme', t => {
  const root = document.documentElement;
  for (const [k, v] of Object.entries(t)) if (k !== 'dark') root.style.setProperty('--' + k, v);
  root.style.colorScheme = t.dark ? 'dark' : 'light';
  document.body.classList.add('themed');
});

// Sub-tabs, bound to the hash
const TABS = ['studio', 'voices', 'reading', 'dictation'];
function showTab() {
  const t = TABS.includes(location.hash.slice(1)) ? location.hash.slice(1) : 'studio';
  document.querySelectorAll('#ttabs button').forEach(b => b.classList.toggle('on', b.dataset.t === t));
  document.querySelectorAll('.tpanel').forEach(p => { p.hidden = p.id !== 't-' + t; });
}
document.getElementById('ttabs').onclick = e => {
  const b = e.target.closest('button');
  if (b) location.hash = b.dataset.t;
};
addEventListener('hashchange', showTab);
showTab();
