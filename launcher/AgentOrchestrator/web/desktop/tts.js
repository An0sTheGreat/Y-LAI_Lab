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

// ---- Studio: type, hear it in a voice (studio.speak plays the take as it is made), export it as an MP3 ----
// The take lives in C# (MainWindow.TtsStudio.cs); the page shows its progress (studio.progress), its playing position and
// sentence (studio.playing) for the read-along, its waveform (studio.peaks), and Chatterbox's fallback (studio.note).
// Bridge errors (ok:false) show in --danger: the status's error line, the name's, the export row's, the Voice card's note.
const $ = id => document.getElementById(id);
const fmt = s => `${Math.floor(s / 60)}:${String(Math.floor(s % 60)).padStart(2, '0')}`;
const PLAY = 'M4 2.5v11l9-5.5z', PAUSE = 'M4 2.5h3v11H4zM9 2.5h3v11H9z';
const BARS = 90;
const SLIDERS = {
  kokoro: [['speed', 'Speed', 0.5, 2, '×']],
  chatterbox: [['ex', 'Exaggeration', 0.25, 2, ''], ['cfg', 'CFG / pace', 0, 1, ''], ['temp', 'Temperature', 0.05, 2, '']],
};
let engine = 'kokoro', voices = [], cur = {};
let running = false, exporting = false, hasTake = false, playing = false, dur = 0, playI = -1, made = 0;
let nameTouched = false, nameTimer = 0, defaultFolder = '';

const say = t => { $('status').textContent = t; };
const err = t => { $('err').textContent = t || ''; };
const words = () => { const t = $('text').value.trim(); return t ? t.split(/\s+/).length : 0; };
// The reader's sentences (the take's own split is SpeechText.Sentences; a different count only shifts the highlight)
const sentences = t => (t.match(/[^.!?]*(?:[.!?]+|$)\s*/g) || []).filter(s => s.trim());

function sync() {
  const text = $('text').value.trim();
  $('speakLbl').textContent = running ? 'Stop' : hasTake ? 'Speak again' : 'Speak';
  $('speak').disabled = !running && (!text || exporting);
  $('export').disabled = running || exporting || !text;
  $('export').textContent = exporting ? 'Exporting…' : 'Export MP3';
  $('play').disabled = !hasTake && !running;
  $('playIcon').setAttribute('d', playing ? PAUSE : PLAY);
}

// The voice card
function voiceArgs() {
  const a = { voice: $('voice').value, engine };
  for (const [k] of SLIDERS[engine]) a[k] = cur[k];
  return a;
}
function vnote(t, bad = false) { $('vnote').textContent = t; $('vnote').classList.toggle('bad', bad); }
async function loadVoices() {
  try { voices = await call('studio.voices', { engine }); } catch (e) { voices = []; vnote(e, true); }
  $('voice').replaceChildren(...voices.map(v => new Option(v.name, v.id)));
  loadVoice();
}
function loadVoice() {
  cur = { ...(voices.find(v => v.id === $('voice').value) || {}) };
  $('sliders').replaceChildren(...SLIDERS[engine].map(([k, label, min, max, unit]) => {
    const d = document.createElement('div');
    d.className = 'slider';
    d.innerHTML = `<div class="row"><span>${label}</span><b></b></div><input type="range" min="${min}" max="${max}" step="0.05">`;
    const b = d.querySelector('b'), r = d.querySelector('input');
    r.value = cur[k] ?? 1;
    const show = () => { cur[k] = +r.value; b.textContent = (+r.value).toFixed(2) + unit; stats(); };
    r.oninput = show;
    show();
    return d;
  }));
  vnote(engine === 'kokoro' ? 'Kokoro is quick: fine for long text.' : 'Chatterbox speaks in your cloned voice. Slower; long text is read sentence by sentence.');
  $('saveV').textContent = engine === 'kokoro' ? 'Save as the reading speed' : 'Save to this voice';
}
$('engine').onclick = e => {
  const b = e.target.closest('button');
  if (!b || b.dataset.e === engine) return;
  engine = b.dataset.e;
  $('engine').querySelectorAll('button').forEach(x => x.classList.toggle('on', x === b));
  loadVoices();
};
$('voice').onchange = loadVoice;
$('resetV').onclick = loadVoice;
$('saveV').onclick = async () => {
  try {
    const a = voiceArgs();
    await call('studio.saveVoice', a);
    for (const v of voices) if (engine === 'kokoro' || v.id === a.voice) for (const [k] of SLIDERS[engine]) v[k] = a[k]; // Kokoro's speed is every Kokoro voice's
    vnote(engine === 'kokoro' ? 'Saved as the reading speed. Replies and calls read at it too.' : 'Saved to this voice. Replies and calls will use these settings too.');
  } catch (e) { vnote(e, true); }
};

// The composer: counts and the estimate (2.6 words a second at speed 1); the default name follows the text
function stats() {
  const n = words(), chars = $('text').value.trim().length;
  $('count').textContent = `${n} word${n === 1 ? '' : 's'} · ${chars} character${chars === 1 ? '' : 's'}`;
  $('est').textContent = '≈ ' + fmt(Math.round(n / 2.6 / (engine === 'kokoro' ? cur.speed || 1 : 1)));
  sync();
}
function edited() { stats(); clearTimeout(nameTimer); nameTimer = setTimeout(defaultName, 300); }
$('text').oninput = edited;
$('text').addEventListener('keydown', e => { if (e.ctrlKey && e.key === 'Enter') { e.preventDefault(); if (!running && !$('speak').disabled) speak(); } });
$('clear').onclick = () => { $('text').value = ''; showReader(false); edited(); };
$('openTxt').onclick = async () => {
  try {
    const t = await call('studio.openText');
    if (t != null) { $('text').value = t; showReader(false); edited(); }
  } catch (e) { err(e); }
};

// The read-along: the sentences as spans; "now" is the one playing (before any plays, the one being made)
function showReader(on) { $('reader').hidden = !on; $('text').hidden = on; }
function mark(now, upTo) {
  [...$('reader').children].forEach((s, k) => { s.className = k === now ? 'now' : k < now ? 'done' : k >= upTo ? 'todo' : ''; });
}
$('reader').onclick = () => {
  if (running) return;
  if (playing) call('studio.pause').catch(err);
  showReader(false);
  say('Editing. Speak again to make it again.');
  $('text').focus();
};

async function speak() {
  const text = $('text').value.trim();
  if (!text) return;
  running = true; hasTake = false; playing = false; playI = -1; made = 0; dur = 0;
  err('');
  const sents = sentences(text);
  $('reader').replaceChildren(...sents.map(s => Object.assign(document.createElement('span'), { textContent: s })));
  showReader(true);
  drawWave([]);
  drawPos(0);
  say(`Generating sentence 1 of ${sents.length} with ${$('voice').selectedOptions[0]?.text || 'the main voice'}…`);
  sync();
  try {
    const r = await call('studio.speak', { text, ...voiceArgs() });
    if (r.stopped) { // a halt (a call, a chat read-aloud) can leave the part made, which Play plays
      hasTake = !!r.kept;
      say(r.kept ? 'Stopped. The part made so far can be played.' : 'Stopped.');
      showReader(false);
      if (r.kept) await call('studio.peaks', { bars: BARS }).then(drawWave, () => {}); // the take stays playable if the waveform fails
    }
    else {
      hasTake = true; dur = r.seconds;
      say(`Ready: ${fmt(dur)} of speech.${playing ? ' Playing…' : ''}`);
      drawWave(await call('studio.peaks', { bars: BARS }));
    }
  } catch (e) { err(e); say(''); showReader(false); }
  finally { running = false; sync(); }
}
$('speak').onclick = () => running ? call('studio.stop').catch(err) : speak();

on('studio.progress', ({ i, n }) => {
  if (running) {
    made = i;
    if (i < n) say(`Generating sentence ${i + 1} of ${n}…`);
    mark(playI >= 0 ? playI : Math.min(i, n - 1), i);
  } else if (exporting && i < n) $('expMsg').textContent = `Making sentence ${i + 1} of ${n} for the export…`;
});
on('studio.note', d => err(d.text));

// The player: the waveform (studio.peaks), the position (studio.playing), click to seek
$('wave').replaceChildren(...Array.from({ length: BARS }, () => document.createElement('i')));
function drawWave(peaks) {
  const top = Math.max(...peaks, 1e-6);
  [...$('wave').children].forEach((b, k) => { b.style.height = (8 + 92 * (peaks[k] || 0) / top) + '%'; });
}
function drawPos(pos) {
  const f = dur ? pos / dur : 0;
  [...$('wave').children].forEach((b, k) => b.classList.toggle('p', k / BARS < f));
  $('time').textContent = `${fmt(pos)} / ${fmt(dur)}`;
}
on('studio.playing', d => {
  playing = d.playing;
  dur = d.dur;
  drawPos(d.pos);
  if (d.playing) { playI = d.i; if (!$('reader').hidden) mark(d.i, running ? made : Infinity); }
  if (!d.playing && !running && hasTake && d.pos >= d.dur - 0.05) { // the take played to its end
    say('Finished. Export it, or edit the text and speak again.');
    showReader(false);
    drawPos(0);
  }
  sync();
});
$('play').onclick = () => call(playing ? 'studio.pause' : 'studio.play').catch(err);
$('wave').onclick = e => {
  if (!hasTake) return;
  const r = $('wave').getBoundingClientRect(), pos = dur * Math.min(1, Math.max(0, (e.clientX - r.left) / r.width));
  call('studio.seek', { pos }).then(() => drawPos(pos), err);
};

// Export: the name (the live default until edited; cleared, the default again), the folder, the quality, after saving
async function defaultName() {
  if (nameTouched) return;
  try {
    const n = await call('studio.defaultName', { text: $('text').value });
    if (nameTouched) return; // typed meanwhile
    $('name').value = n;
  } catch (e) { err(e); }
  checkName();
}
async function checkName() {
  const name = $('name').value.trim();
  let bad = null;
  try { bad = await call('studio.nameError', { name }); } catch (e) { bad = String(e); }
  if ($('name').value.trim() !== name) return; // typed on meanwhile
  $('nameErr').textContent = bad || '';
  $('nameBox').classList.toggle('bad', !!bad);
  $('where').textContent = `${$('folder').value.trim() || defaultFolder}\\${name}.mp3`;
}
$('name').oninput = () => { nameTouched = $('name').value.trim() !== ''; nameTouched ? checkName() : defaultName(); };
function setFolder(s) { defaultFolder = s.defaultFolder; $('folder').value = s.folder || s.defaultFolder; checkName(); }
function expMsg(t, bad) { $('expMsg').textContent = t; $('expMsg').classList.toggle('bad', bad); }
const settings = a => call('studio.setSettings', a).then(setFolder, e => expMsg(e, true));
$('folder').oninput = checkName;
$('folder').onchange = () => settings({ folder: $('folder').value.trim() === defaultFolder ? '' : $('folder').value.trim() });
$('browse').onclick = async e => {
  e.preventDefault(); // the button sits in a label
  try { if (await call('studio.browse') != null) setFolder(await call('studio.settings')); } catch (x) { expMsg(x, true); }
};
$('resetFolder').onclick = e => { e.preventDefault(); settings({ folder: '' }); };
$('kbps').onchange = () => settings({ kbps: +$('kbps').value });
$('after').onchange = () => settings({ openAfter: $('after').value === '1' });

$('export').onclick = async () => {
  expMsg('', false);
  exporting = true; sync();
  try {
    const r = await call('studio.export', { text: $('text').value.trim(), name: nameTouched ? $('name').value.trim() : '', folder: $('folder').value.trim(),
      kbps: +$('kbps').value, openAfter: $('after').value === '1', ...voiceArgs() });
    expMsg(`Saved ${r.path.split('\\').pop()} · ${$('kbps').value} kbps`, false);
    nameTouched = false;
    defaultName();
    drawRecent();
    hasTake = true; dur = r.seconds; // the export made the take (or reused it), which Play plays
    try { drawWave(await call('studio.peaks', { bars: BARS })); drawPos(0); } catch (e) { err(e); } // the file is saved: not the export's failure
  } catch (e) { expMsg(e, true); }
  finally { exporting = false; sync(); }
};

// Recent exports
async function drawRecent() {
  let list = [];
  try { list = await call('studio.recent'); } catch (e) { err(e); }
  $('hist').replaceChildren(...list.map(h => {
    const d = document.createElement('div');
    d.className = 'item';
    d.innerHTML = `<button class="mini" title="Play"><svg viewBox="0 0 16 16"><path d="${PLAY}"/></svg></button><span class="n"></span><small></small>`;
    const n = d.querySelector('.n');
    n.textContent = n.title = h.name + '.mp3';
    d.querySelector('small').textContent = fmt(h.seconds);
    d.querySelector('button').onclick = () => call('studio.playFile', { path: h.path }).catch(e => { err(e); drawRecent(); });
    return d;
  }));
  if (!list.length) $('hist').innerHTML = '<div class="note">Nothing exported yet.</div>';
}
$('openFolder').onclick = () => call('studio.openFolder').catch(err);

addEventListener('hashchange', () => { if (location.hash !== '#studio' && playing) call('studio.pause').catch(err); });

(async () => {
  try {
    const s = await call('studio.settings');
    $('kbps').value = String(s.kbps);
    $('after').value = s.openAfter ? '1' : '0';
    engine = s.engine;
    $('engine').querySelectorAll('button').forEach(x => x.classList.toggle('on', x.dataset.e === engine));
    setFolder(s);
  } catch (e) { err(e); }
  await loadVoices();
  say(`Ready. ${engine === 'kokoro' ? 'Kokoro' : 'Chatterbox'} · ${$('voice').selectedOptions[0]?.text || 'no voice'}.`);
  stats();
  defaultName();
  drawRecent();
})();

// ---- Reading & playback (reading.*) and Dictation (dictation.*): the old Settings › Voice rows ----
// render() and renderDict() only set values (setting .value fires no event), so a reading.changed or dictation.progress never
// echoes back as a reading.set. Names (voices, speakers, workers, microphones) go in with textContent; errors show in --danger.
let reading = null, dictState = null, confirming = false;
const RANGES = [['rSpeed', 'speed', v => (+v).toFixed(2) + '×'], ['rVolume', 'volume', v => Math.round(v * 100) + '%'], ['rPause', 'pauseMs', v => v + ' ms']];
const READING = '#t-reading input, #t-reading select, #t-reading button:not(#rEngine button)'; // the engine switch works without a model

function fill(sel, list, value) {
  sel.replaceChildren(...list.map(o => { const e = document.createElement('option'); e.value = o.id; e.textContent = o.name; return e; }));
  sel.value = value;
}

function render(s, push = false) {
  reading = s;
  $('rEngineHint').textContent = s.hints.engine;
  $('rHint').textContent = s.hints.disabled;
  $('rHint').hidden = s.enabled;
  $('rAutoHint').textContent = s.hints.autoRead;
  $('rBargeHint').textContent = s.hints.callBargeIn;
  $('rWorkersHint').textContent = s.hints.workers;
  $('rEngine').querySelectorAll('button').forEach(b => b.classList.toggle('on', b.dataset.e === s.engine));
  // a push (not a reply to the user's own change) never resets the control in use (focused or being dragged)
  const idle = e => !push || e !== document.activeElement;
  if (idle($('rVoice'))) fill($('rVoice'), s.voices, s.voice);
  if (idle($('rDevice'))) fill($('rDevice'), s.speakers, s.device);
  for (const [id, f, label] of RANGES) {
    const r = $(id), g = s.ranges[f];
    Object.assign(r, { min: g.min, max: g.max, step: g.step });
    if (idle(r)) r.value = s[f];
    $(id + 'V').textContent = label(r.value);
  }
  document.querySelectorAll('#t-reading .sw').forEach(c => { if (idle(c)) c.checked = s[c.dataset.f]; });
  if (idle($('rMax'))) $('rMax').value = s.maxChars;
  if (!push || !$('rWorkers').contains(document.activeElement)) $('rWorkers').replaceChildren(...s.workers.map(w => {
    const row = document.createElement('div');
    row.className = 'srow';
    row.innerHTML = '<span></span><span class="inp w240"><select></select></span>';
    row.firstChild.textContent = w.label;
    const sel = row.querySelector('select');
    sel.dataset.role = w.role;
    sel.setAttribute('aria-label', w.label);
    fill(sel, s.workerChoices, w.voice);
    return row;
  }));
  if (!s.workers.length) $('rWorkers').innerHTML = '<div class="note">No workers to choose a voice for.</div>';
  document.querySelectorAll(READING).forEach(e => { e.disabled = !s.enabled; });
}

async function setReading(field, value, errEl = $('rErr')) {
  try {
    render(await call('reading.set', { field, value }));
    errEl.textContent = '';
  } catch (e) {
    errEl.textContent = e;
    if (reading) render(reading); // back to the saved value, as the old box reverted
  }
  $('rMaxBox').classList.toggle('bad', $('rMaxErr').textContent !== '');
}

const loadReading = () => call('reading.get').then(render, e => { $('rErr').textContent = e; });

$('rEngine').onclick = e => {
  const b = e.target.closest('button');
  if (b && !b.classList.contains('on')) setReading('engine', b.dataset.e);
};
$('t-reading').addEventListener('input', e => {
  const r = RANGES.find(x => x[0] === e.target.id);
  if (r) $(r[0] + 'V').textContent = r[2](e.target.value);
});
$('t-reading').addEventListener('change', e => {
  const t = e.target;
  if (t.dataset.role !== undefined) setReading('worker', { role: t.dataset.role, voice: t.value });
  else if (t.id === 'rMax') setReading('maxChars', t.value, $('rMaxErr'));
  else if (t.dataset.f) setReading(t.dataset.f, t.type === 'checkbox' ? t.checked : t.type === 'range' ? +t.value : t.value);
});
$('rPlay').onclick = () => call('reading.test', { text: $('rTest').value }).then(() => { $('rErr').textContent = ''; }, e => { $('rErr').textContent = e; });
// The speakers are listed afresh as the list opens (one plugged in since shows up)
const freshSpeakers = () => call('reading.get').then(s => fill($('rDevice'), s.speakers, $('rDevice').value), () => {});
$('rDevice').addEventListener('mousedown', freshSpeakers);
$('rDevice').addEventListener('focus', freshSpeakers);
on('reading.changed', s => render(s, true));

// Dictation: the speech model's row (Download / Cancel with its progress, Delete after a confirm) and the microphone
let dActsKey = '', dMicKey = '';
function renderDict(s) {
  dictState = s;
  $('dStatus').textContent = s.model.status;
  // A progress push (once per MB) changes only the status: the links and the microphone list are rebuilt only when what they
  // show changes, so a click never lands on a node just removed and an open list stays open.
  const actsKey = JSON.stringify([s.model.downloading, s.model.ready, confirming]), micKey = JSON.stringify([s.mics, s.mic]);
  if (actsKey === dActsKey && micKey === dMicKey) return;
  const a = (act, text, cls = '') => { const e = document.createElement('a'); e.dataset.a = act; e.textContent = text; e.className = cls; return e; };
  const ask = document.createElement('span');
  ask.textContent = 'Delete the speech model?';
  if (actsKey !== dActsKey) $('dActs').replaceChildren(...(s.model.downloading ? [a('cancel', 'Cancel')]
    : !s.model.ready ? [a('download', 'Download')]
    : confirming ? [ask, a('confirm', 'Delete', 'danger'), a('keep', 'Keep it')]
    : [a('delete', 'Delete')]));
  if (micKey !== dMicKey) fill($('dMic'), s.mics, s.mic);
  dActsKey = actsKey;
  dMicKey = micKey;
}

async function dict(cmd, args) {
  try {
    renderDict(await call(cmd, args));
    $('dErr').textContent = '';
  } catch (e) {
    $('dErr').textContent = e;
    dActsKey = dMicKey = ''; // redrawn from the saved state (a refused microphone choice goes back)
    if (dictState) renderDict(dictState);
  }
}

$('dActs').onclick = e => {
  const act = e.target.closest('a')?.dataset.a;
  if (!act) return;
  if (act === 'delete' || act === 'keep') {
    confirming = act === 'delete';
    renderDict(dictState);
    return;
  }
  confirming = false;
  if (act === 'confirm') dict('dictation.delete', { confirmed: true });
  else dict('dictation.' + act);
};
$('dMic').onchange = () => dict('dictation.setMic', { name: $('dMic').value });
const freshMics = () => call('dictation.get').then(s => fill($('dMic'), s.mics, $('dMic').value), () => {});
$('dMic').addEventListener('mousedown', freshMics);
$('dMic').addEventListener('focus', freshMics);
const loadDict = () => dict('dictation.get');
on('dictation.progress', renderDict);

addEventListener('hashchange', () => {
  if (location.hash === '#reading') loadReading();
  if (location.hash === '#dictation') loadDict();
});
loadReading();
loadDict();
