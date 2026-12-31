// The Chat screen: a conversation's messages and its live reply (GET /api/conversation/{id} and its events), Stop, the queue
// chip, the approval card and the context ring with its popover. The composer (send, the + sheet) is Part 7b's.
// applyEvent, emptyLive and ringColor are pure (Node tests them); the DOM part loads only in a page.
import { api, apiUrl } from './api.js';
import { h, icon } from './h.js';
import { renderMarkdown } from './markdown.js';
import { ago, longPress, todoFromTool, todoShown, todoRows, videoSrc, deleteText } from './util.js';
import { speakButton, stopSpeech, autoSpeak } from './speak.js';

/* ---------- the live reply: pure ---------- */
// parts, in order: {t:'text'|'thinking', text}, {t:'tool', name, args, result}, {t:'image', src}, {t:'stage', title}.
// The engine's deltas carry no section breaks: a text delta after a tool row (or anything not text) starts a new section.
// refetch: load the conversation again. reopen: close the stream and open it again (a fresh hello replaces the parts).
// suggestion: the last reply's suggested next message (the chip above the box), '' when none; a turn running clears it.
export const emptyLive = () => ({ busy: false, queued: 0, queue: [], prompt: null, status: '', parts: [], context: null, refetch: false, reopen: false, turn: 0, epoch: 0, suggestion: '' });

const picture = path => '/api/file?path=' + encodeURIComponent(path);
// Whether `src` is one of the pictures in `shown` (the reply's own, generate_image's): the same file, whatever its slashes or case.
const picKey = src => decodeURIComponent(String(src)).replace(/\//g, '\\').toLowerCase();
export const seenPicture = (shown, src) => [...shown].some(s => picKey(s) === picKey(src));
// The PC path of a generated picture's URL (one in an images folder), which a long press may delete; null for the user's photos
// (pasted), screenshots or anything else. The server checks it is in the PC's own images folder.
export const deletablePicture = src => {
  if (!src.startsWith('/api/file?path=')) return null;
  const path = decodeURIComponent(src.slice('/api/file?path='.length));
  return /[\\/]images[\\/]/i.test(path) && !/[\\/](pasted|screenshots)[\\/]/i.test(path) ? path : null;
};
// A saved reply's pictures: the browser screenshots its steps took (the PC's screenshots folder; a reopened reply folds them away,
// as the desktop shows them small) and the rest (generated pictures, shown full).
export function splitShots(images) {
  const shots = [], pictures = [];
  for (const src of images || []) (/[\\/]screenshots[\\/]/i.test(decodeURIComponent(String(src))) ? shots : pictures).push(String(src));
  return { shots, pictures };
}
const SAVED = /\bSaved: ([^\r\n]+?)\. Prompt: /g; // generate_image's line (ImageGen.ChatResult) names the saved picture

// A reply's picture lines (ImageGen.ChatResult: "Image generated and shown to the user. Model: m. Size: WxH. Seed: n. Saved: path.
// Prompt: ..."), as the desktop shows them (ImageGen.ResultCaption): each becomes its picture and a short caption ("m · WxH · seed n");
// the rest of the text stays. text: what is left; pictures: [{path|null, caption}] in order.
const RESULT = /^Image generated and shown to the user\. Model: (.+?)\. Size: (\d+x\d+)\.(?: Seed: (\d+)\.)?(?: Saved: ([^\r\n]+?)\.)? Prompt: .*$/;
export function pictureLines(text) {
  const pictures = [], rest = [];
  for (const line of String(text ?? '').split('\n')) {
    const m = RESULT.exec(line.trim());
    if (m) pictures.push({ path: m[4] || null, caption: `${m[1]} · ${m[2]}` + (m[3] ? ` · seed ${m[3]}` : '') });
    else rest.push(line);
  }
  return { text: pictures.length ? rest.join('\n').trim() : String(text ?? ''), pictures };
}
// A reply's video lines (VideoGen.ChatResult: "Video generated and shown to the user. … Saved: path. Prompt: ..."): each becomes its
// video; the rest of the text stays. videos: the saved paths in order.
const VIDEO = /^Video generated and shown to the user\. .*? Saved: ([^\r\n]+?)\. Prompt: /;
export function videoLines(text) {
  const videos = [], rest = [];
  for (const line of String(text ?? '').split('\n')) {
    const m = VIDEO.exec(line.trim());
    if (m) videos.push(m[1]); else rest.push(line);
  }
  return { text: videos.length ? rest.join('\n').trim() : String(text ?? ''), videos };
}
// One element per key across redraws (a new element would reload, and a playing video would restart): the cached one unless this draw
// (gen) already used it (the same media twice in one draw gets its own) an errored one (dataset.failed: its swap detached it) or `fresh`; `make()`'s result is cached when `keep(el)`.
export function reuse(cache, key, gen, make, fresh = false, keep = () => true) {
  let el = cache.get(key);
  if (!el || String(el.dataset.gen) === String(gen) || el.dataset.failed || fresh) { el = make(); if (keep(el)) cache.set(key, el); }
  el.dataset.gen = gen;
  return el;
}
// The media a live reply shows by its own parts (pictures' src, videos' path): a text's picture or video line adds no second copy, which
// would be a new element on every redraw (reuse: the same key twice in one draw) and reload, flicker and jump the scroll each time.
export const mediaShown = parts => new Set(parts.flatMap(p => p.t === 'image' ? [p.src] : p.t === 'video' ? [p.path] : []));
// A text's videos not shown yet, each once; they join `shown`.
export const unshownVideos = (videos, shown) => videos.filter(v => !shown.has(v) && shown.add(v));
const pct = p => typeof p === 'number' ? p : null; // null: no percentage yet (Loading model…)
// A picture being made (the `picture` events, or hello's `picture`): its card until `done` makes it the picture, or `end` drops it.
// video: a chat video's card (generate_video), whose `done` makes it the video's player.
const card = c => ({ t: 'picture', width: c.width || 1, height: c.height || 1, text: c.text || '', progress: pct(c.progress), frame: c.frame || 0, open: true,
  ...(c.video ? { video: true } : {}) });

// The line of the engine's `tandem` event (Tandem.Line on the desktop says the same).
export function tandemLine({ phase, reason = '', model = '', partner = '' }) {
  if (phase === 'deep') return `Switching to ${model}: ${reason}`;
  if (phase === 'fast') return `Back to ${model}: ${reason}`;
  if (phase === 'suggest') return `${model} looks stuck: ${reason}. Use Next message${partner ? ': ' + partner : ''} in the options to hand it over.`;
  return `Both models got stuck on ${reason}`;
}

export function applyEvent(s, ev) {
  const last = s.parts[s.parts.length - 1];
  const tag = p => ({ ...p, turn: s.turn }); // every part belongs to a turn; `saved` closes the turn, so a closed turn's part never grows
  const append = (t, text) => last?.t === t && last.turn === s.turn
    ? { ...s, parts: [...s.parts.slice(0, -1), tag({ t, text: last.text + text })] }
    : { ...s, parts: [...s.parts, tag({ t, text })] };
  switch (ev.e) {
    case 'hello': { // refetch too: a turn saved between the first GET and the subscription is in neither, and no `saved` follows
      // the running turn's events so far (thinking, tools, text) when the PC kept them, else the reply's text alone
      const parts = ev.events?.length ? ev.events.reduce((r, e) => applyEvent(r, e), { ...emptyLive(), parts: [], turn: 0 }).parts
        : ev.reply?.text ? [{ t: 'text', text: ev.reply.text, turn: 0 }] : [];
      if (ev.picture) parts.push({ ...card(ev.picture), turn: 0 }); // a picture in progress: its card at once
      return { ...s, refetch: true, busy: !!ev.busy, queued: ev.queued || 0, queue: ev.queue || [], prompt: ev.prompt || null, status: ev.reply?.status || '', parts, turn: 0, epoch: s.epoch + 1,
        suggestion: ev.busy ? '' : s.suggestion };
    }
    case 'state':
      return { ...s, busy: !!ev.busy, queued: ev.queued || 0, queue: ev.queue || [], prompt: ev.prompt || null, status: ev.status || '', suggestion: ev.busy ? '' : s.suggestion };
    case 'suggestion': // after the reply (MainWindow.Chat.cs SuggestionLine): one, until the next turn
      return { ...s, suggestion: String(ev.text || '').trim() };
    case 'delta':
      return ev.kind === 'text' || ev.kind === 'thinking' ? append(ev.kind, ev.text || '') : s; // 'tool': a call's arguments streaming
    case 'picture': {
      if (ev.state === 'start') return { ...s, parts: [...s.parts, tag(card(ev))] };
      const i = s.parts.findLastIndex(p => p.t === 'picture' && p.open), p = s.parts[i];
      if (!p) return s; // no open card (a saved load dropped it): the tool result or the saved message shows the picture
      const put = q => ({ ...s, parts: s.parts.map((x, j) => j === i ? q : x) });
      if (ev.state === 'progress') return put({ ...p, text: ev.text || '', progress: pct(ev.progress) });
      if (ev.state === 'preview') return put({ ...p, frame: Math.max(p.frame || 0, ev.frame || 0) }); // never back to none
      if (ev.state === 'done' && p.video) return put({ t: 'video', path: ev.path, turn: p.turn });
      if (ev.state === 'done') return put({ t: 'image', src: picture(ev.path), turn: p.turn, ar: p.height / p.width, frame: p.frame });
      if (ev.state === 'end') return { ...s, parts: s.parts.filter((_, j) => j !== i) }; // failed or cancelled: a done card is a picture already
      return s;
    }
    case 'tool': { // a picture or video `done` showed already is not shown again
      const { text: noVideos, videos } = videoLines(ev.result || '');
      const pics = [...noVideos.matchAll(SAVED)].map(m => ({ t: 'image', src: picture(m[1]) }))
        .filter(m => !s.parts.some(p => p.t === 'image' && p.src === m.src))
        .concat(videos.filter(v => !s.parts.some(p => p.t === 'video' && p.path === v)).map(path => ({ t: 'video', path })));
      const args = typeof ev.args === 'string' ? ev.args : JSON.stringify(ev.args ?? '');
      return { ...s, parts: [...s.parts, tag({ t: 'tool', name: ev.name || '', args, result: ev.result || '' }), ...pics.map(tag)] };
    }
    case 'chat_stage':
      return ev.stage === 'delegate' ? { ...s, parts: [...s.parts, tag({ t: 'stage', title: ev.title || ev.role || '' })] } : s;
    case 'context': {
      const nCtx = ev.n_ctx > 0 ? ev.n_ctx : null, used = (ev.prompt_tokens || 0) + (ev.completion_tokens || 0);
      return { ...s, context: { nCtx, used, fraction: nCtx ? Math.min(1, used / nCtx) : 0, parts: ev.parts || {} } };
    }
    case 'tandem': // Tandem mode's hand-overs and hints: a line in the reply
      return { ...s, parts: [...s.parts, tag({ t: 'note', text: tandemLine(ev) })] };
    case 'tool_rerun': // a grant stopped the turn: its partial reply is dropped and the PC runs the message again (a late done/usage changes nothing)
      return { ...s, parts: s.parts.filter(p => p.turn !== s.turn) };
    case 'saved':
      return { ...s, refetch: true, turn: s.turn + 1 };
    case 'resync': // the server dropped events (the reply has a hole): reopen, so the new connection's hello replaces the parts
      return { ...s, refetch: true, reopen: true };
    default:
      return s;
  }
}

// A `saved` event makes a cut: the turn it closed, in the connection (epoch) it happened in. The load it triggers lands it with landSaved.
export const cutOf = (s, ev) => ev.e === 'saved' ? { turn: s.turn - 1, epoch: s.epoch } : null;
// The loaded messages hold every closed turn's reply: drop those parts. A cut from before a reconnect (hello) drops nothing.
export const landSaved = (s, cut) => cut.epoch !== s.epoch ? s : { ...s, parts: s.parts.filter(p => p.turn > cut.turn) };
// Loads can land out of order: only a response newer than the last applied one may replace the messages.
export const freshLoad = (applied, seq) => seq > applied;
// What a landed load changes (null: it was outrun, so it writes nothing, title included).
export const landLoad = (applied, seq, conv, context) => !freshLoad(applied, seq) ? null : {
  messages: conv.messages, context: conv.context ?? context, title: conv.title || 'Chat',
  sub: conv.worker ? `${conv.kind === 'code' ? 'Code' : 'Chat'} · to ${conv.worker}` : '' };
// The suggestion chip shows the suggestion while the box is empty and no turn runs (null: hidden); typing hides it, emptying
// the box shows it again.
export const suggestionShown = (s, boxText) => !s.busy && !boxText && s.suggestion ? s.suggestion : null;
// A tap on the chip fills the box (not sent), caret at the end; the input event lets the composer and the chip follow.
export function takeSuggestion(s, box) {
  const text = suggestionShown(s, box.value);
  if (!text) return;
  box.value = text;
  box.focus();
  box.setSelectionRange?.(text.length, text.length);
  box.dispatchEvent(new Event('input'));
}
// The approval card the user answered stays done across redraws, until a new prompt (new nonce) arrives.
export const approvalDone = (answered, prompt) => answered != null && answered === prompt.nonce;

// The ring's colour: blue under 50%, amber from 50%, red from 90%.
export const ringColor = f => f >= 0.9 ? 'red' : f >= 0.5 ? 'amber' : 'blue';
const RING = { blue: '#6EA8FF', amber: '#F7C873', red: '#FF6B6B' };
// The context cards, as the desktop stacks them: the API's `contexts` (the Lead's, then the Partner's) while the Partner has a
// measured call in its own context; else the single card of `context`. The server sends no unmeasured Partner; one is still one card.
export const contextCards = (contexts, context) => {
  const [lead, partner] = contexts || [];
  return lead && partner?.context ? [lead, partner].map(c => ({ title: c.title, context: c.context ?? null })) : [{ title: 'Main Context', context }];
};
// The popover's rows, in bar order (ContextSnapshot.Categories); reply = what the parts leave of `used`.
const PARTS = [['system', 'System prompt', '#C88705'], ['tools', 'Tools', '#DD6122'], ['skills', 'Skills', '#8E8E8E'],
  ['messages', 'Messages', '#3085E2'], ['tool_results', 'Tool results', '#00A082'], ['reply', 'Reply', '#595959']];

/* ---------- View thinking: pure ---------- */
// Off (the ✦ toggle in the header, as on the desktop): each run of a reply's working steps folds into one WORKED row.
export const isWork = p => p.t === 'thinking' || p.t === 'tool' || p.t === 'stage';
// "2 thoughts · read 3 files · ran 1 command": a run's steps by kind (MainWindow.Thinking.cs WorkSummary).
const TOOL_KIND = { read: 'read', read_file: 'read', search_files: 'searched', grep: 'searched', find: 'searched', list_files: 'searched',
  ls: 'searched', edit: 'edited', replace_text: 'edited', write: 'wrote', write_file: 'wrote', run_command: 'ran', run_checks: 'ran',
  bash: 'ran', browser: 'browser', computer: 'computer', web_search: 'web', fetch_page: 'web' };
const N = (n, one, many) => `${n} ${n === 1 ? one : many}`;
const SAY = { thought: n => N(n, 'thought', 'thoughts'), read: n => 'read ' + N(n, 'file', 'files'), searched: n => 'searched ' + N(n, 'time', 'times'),
  edited: n => 'edited ' + N(n, 'file', 'files'), wrote: n => 'wrote ' + N(n, 'file', 'files'), ran: n => 'ran ' + N(n, 'command', 'commands'),
  browser: n => 'used the browser ' + N(n, 'time', 'times'), computer: n => 'used the computer ' + N(n, 'time', 'times'),
  web: n => 'searched the web ' + N(n, 'time', 'times'), step: n => N(n, 'other step', 'other steps') };
// The live reply's parts with their keys: epoch, turn and place in its turn (landSaved drops whole turns from the front).
export function keyed(live) {
  const n = {};
  return live.parts.map(p => [p, `${live.epoch}.${p.turn}.${n[p.turn] = (n[p.turn] ?? -1) + 1}`]);
}
// On, the newest thinking section opens and the older ones shut (an earlier turn's too); off, they all shut. It acts only when
// the newest changes (a new section, or the toggle), so between those the user's taps stand; tool calls are never touched.
// open: the open folds' keys (changed in place); keys: the thinking parts' keys in order; auto: what it last opened. Returns that.
export function foldThinking(open, keys, auto, view) {
  const latest = view ? keys.at(-1) ?? null : null;
  if (latest === auto) return auto;
  keys.forEach(k => open.delete(k));
  if (latest) open.add(latest);
  return latest;
}
export function workSummary(run) {
  const counts = new Map();
  for (const p of run) {
    const k = p.t === 'tool' ? TOOL_KIND[p.name.toLowerCase()] || 'step' : 'thought'; // a stage (a worker's turn) counts as a thought
    counts.set(k, (counts.get(k) || 0) + 1);
  }
  return [...counts].map(([k, n]) => SAY[k](n)).join(' · ') || 'working';
}

/* ---------- the chat menu: pure ---------- */
// What the ⋯ menu needs about chat `id` from GET /api/conversations: its kind, the project it is in (null: none), whether it is
// archived, the Archive item's label and the projects it may move to (the other projects of its kind; a project without a kind
// takes either kind, as on the desktop). null when the list does not have it.
export function chatMenu(list, id) {
  const { projects = [], recents = [], projectChats = [], archived = [] } = list || {};
  const home = projects.find(p => p.items.some(c => c.id === id));
  const chat = home?.items.find(c => c.id === id) || recents.find(c => c.id === id) || projectChats.find(c => c.id === id) || archived.find(c => c.id === id);
  if (!chat) return null;
  const kind = chat.kind || 'chat', isArchived = archived.some(c => c.id === id);
  return { kind, project: home ? { id: home.id, name: home.name } : null, archived: isArchived,
    archiveLabel: isArchived ? 'Unarchive' : 'Archive',
    targets: chat.project ? [] : projects.filter(p => p !== home && (!p.kind || p.kind === kind)).map(p => ({ id: p.id, name: p.name })) };
}
// The text of the last reply (not the user's) in a conversation's messages; '' when there is none.
export const lastReply = messages => [...(messages || [])].reverse().find(m => m.role !== 'user' && m.text)?.text || '';

/* ---------- the screen ---------- */
export let chatId = null; // the open chat (null: a new one), for the composer
let replaceScreen = () => {};
// A new chat's first send made it: the Chat screen's history entry becomes that chat, shown.
export const follow = id => replaceScreen('chat', { id });
// The Code screen (code.js) draws its conversation with this screen's code: showIn(its view, {id}) draws there instead, and
// tapEvents(fn) hands it every event of the open conversation's stream, with the live state after it (fn(ev, live)).
let tap = null;
export const tapEvents = fn => { tap = fn; };
export let showIn = () => {};
// The composer's send (composer.js): outgoing(id, text, paths) shows the message at once; sent(ok, queued, notice) settles it
// (notice: a slash command's answer, a muted line until the chat is drawn again; never history).
export let outgoing = () => {}, sent = () => {};

if (typeof document !== 'undefined') {
  const { registerScreen, fail, toast, replace, confirmSheet, deletesForGood, askDeleteChat, closeOverlays, askName, openSheet, chatsChanged } = await import('./main.js');
  const { openViewer, viewerRemove } = await import('./viewer.js');
  replaceScreen = replace;
  const $ = s => document.querySelector(s);
  const clone = id => document.getElementById(id).content.firstElementChild.cloneNode(true);
  let view = $('#view-chat'), msgs = view.querySelector('.msgs');
  const pop = $('#ctxpop'), use = v => { view = v; msgs = v.querySelector('.msgs'); };
  let outbox = null; // a message just sent from here: shown until a load's messages hold it ({message, after: messages then})
  let todo = null; // the model's last todo list: the load's conv.todo, then each `todo` tool event
  let id = null, live = emptyLive(), saved = [], liveEls = [], context = null, contexts = null, stopEvents = () => {}, gen = 0, frame = 0, loadSeq = 0, applied = 0, answered = null;

  const fmt = n => n.toLocaleString('en-US');
  const deleted = new Set(); // pictures deleted from here: redraws show them deleted
  const missing = text => h('span', { class: 'pic-missing' }, text);
  // A tap opens the chat's pictures in the viewer (viewer.js), Delete for a generated one; a long press deletes too.
  const askDelete = async (src, path, done) => confirmSheet('Delete picture',
    deleteText('picture', $('[data-pc-name]').textContent, await deletesForGood()), async () => {
      try { await api.post('/api/picture/delete', { path }); } catch (err) { fail(err); return; }
      deleted.add(src);
      for (const el of msgs.querySelectorAll('img.pic')) if (el.dataset.src === src) el.replaceWith(missing('Picture deleted'));
      done?.();
    });
  const viewPictures = el => {
    const all = [...msgs.querySelectorAll('img.pic')];
    openViewer(all.map(x => ({ src: apiUrl(x.dataset.src), raw: x.dataset.src, path: deletablePicture(x.dataset.src) })), all.indexOf(el), { actions: [
      { label: 'Delete', icon: 'trash', run: x => x.path ? askDelete(x.raw, x.path, () => viewerRemove(x.src)) : toast("Only the PC's generated pictures can be deleted") },
    ] });
  };
  // One element per picture, reused by every redraw (live events, state polls, the saved load at the end): a new <img> would
  // load and decode again and the picture would flash. A picture shown twice in one draw gets a second element.
  const pics = new Map();
  let drawGen = 0;
  const steady = (src, alt = '') => {
    return reuse(pics, src, drawGen, () => img(src, alt), deleted.has(src), el => el.tagName === 'IMG');
  };
  const vids = new Map(); // the same, for a chat's videos (a playing one survives the redraws of a reply still streaming)
  const steadyVideo = path => reuse(vids, path, drawGen, () => h('div', { class: 'vidwrap' },
    h('video', { class: 'pic vid', controls: true, playsinline: true, preload: 'metadata', src: apiUrl(videoSrc(path)),
      onerror: e => { const w = e.currentTarget.parentElement; w.dataset.failed = '1'; w.replaceWith(missing('video missing')); } }),
    h('a', { class: 'btn ghost tight viddl', href: apiUrl(videoSrc(path) + '&download=1'), download: '' }, icon('download', 'ic sm'), 'Download')),
    false, el => el.classList.contains('vidwrap'));
  // A text's picture lines: the pictures (unless this reply shows them already) with their captions; the rest as Markdown.
  const withPictures = (text, shown = new Set()) => {
    const { text: noVideos, videos } = videoLines(text);
    const { text: rest, pictures } = pictureLines(noVideos);
    const out = rest ? [md(rest, shown)] : [];
    for (const v of unshownVideos(videos, shown)) out.push(steadyVideo(v));
    for (const p of pictures) {
      const src = p.path && picture(p.path);
      if (src && !shown.has(src)) { out.push(steady(src)); shown.add(src); }
      out.push(h('p', { class: 'piccap' }, p.caption));
    }
    return out;
  };
  const img = (src, alt = '') => {
    if (deleted.has(src)) return missing('Picture deleted');
    const path = deletablePicture(src);
    const small = src.startsWith('/api/file?') ? src + '&w=1280' : src; // the chat's copy; the viewer opens the file itself
    const el = h('img', { class: path ? 'pic del' : 'pic', src: apiUrl(small), alt, dataset: { src }, // a path on the PC the app talks to
      onerror: e => e.currentTarget.replaceWith(missing('Picture not available')), onclick: e => viewPictures(e.currentTarget) });
    if (path) longPress(el, () => askDelete(src, path));
    return el;
  };
  // a reply's ![alt](C:\…) in place, unless the reply showed that picture already (shown: generate_image's)
  const md = (text, shown) => renderMarkdown(text, { picture: (path, alt) => shown && seenPicture(shown, picture(path)) ? null : steady(picture(path), alt) });
  let viewThinking = true, autoThink = null; // the thinking fold foldThinking last opened
  try { viewThinking = localStorage.getItem('viewThinking') !== '0'; } catch {}
  const thinkBtns = document.querySelectorAll('[data-thinking]');
  const syncThinking = () => thinkBtns.forEach(b => b.setAttribute('aria-pressed', viewThinking));
  syncThinking();
  thinkBtns.forEach(b => b.addEventListener('click', () => {
    viewThinking = !viewThinking;
    try { localStorage.setItem('viewThinking', viewThinking ? '1' : '0'); } catch {}
    syncThinking();
    draw(false); // a new draw (drawGen): drawLive alone reused this draw's media keys, so every picture and video was made anew
  }));
  // A fold's row opens on the tap's release, found again by its key: live redraws replace the reply's nodes every frame, so the
  // node a tap went down on can be gone by its click (the browser then fires the click on neither). A scroll cancels the pointer.
  const row = e => e.target.closest?.('.msgs details[data-key] > summary')?.parentElement;
  let downKey = null;
  document.addEventListener('pointerdown', e => { downKey = e.button === 0 ? row(e)?.dataset.key ?? null : null; });
  document.addEventListener('pointerup', e => {
    const d = row(e);
    if (d && downKey === d.dataset.key) d.open = !d.open;
    downKey = null;
  });
  document.addEventListener('click', e => { if (e.detail && row(e)) e.preventDefault(); }); // the release did it; a keyboard click (detail 0) toggles as usual
  // Copy: the icon turns to a check ("Copied") for a moment.
  const copyBtn = (el, text) => {
    const b = el.querySelector('[data-copy]');
    b.addEventListener('click', () => navigator.clipboard.writeText(text).then(() => {
      b.classList.add('done'); b.setAttribute('aria-label', 'Copied'); b.replaceChildren(icon('check', 'ic sm'));
      setTimeout(() => { b.classList.remove('done'); b.setAttribute('aria-label', 'Copy'); b.replaceChildren(icon('copy', 'ic sm')); }, 1400);
    }, () => toast('Could not copy')));
  };

  function message(m) {
    const user = m.role === 'user', el = clone(user ? 'tpl-msg-user' : 'tpl-msg-reply');
    const body = el.querySelector(user ? '.bubble' : '.md');
    const shown = new Set((m.images || []).map(String));
    if (user) body.textContent = m.text; else body.append(...withPictures(m.text || '', shown));
    const { shots, pictures } = user ? { shots: [], pictures: (m.images || []).map(String) } : splitShots(m.images);
    body.after(...pictures.map(src => steady(src)), ...(shots.length ? [h('details', { class: 'shots' },
      h('summary', null, `${shots.length} screenshot${shots.length === 1 ? '' : 's'} from its steps`),
      h('div', { class: 'shotrow' }, ...shots.map(src => { const t = img(src); if (t.tagName === 'IMG') t.loading = 'lazy'; return t; })))] : []));
    if (!user) { const who = el.querySelector('.who'); who.textContent = (m.worker || '').toUpperCase(); who.hidden = !m.worker; }
    el.querySelector('.when').textContent = [m.time && ago(m.time), m.stats].filter(Boolean).join(' · ');
    copyBtn(el, m.text || '');
    if (!user) { const read = speakButton(m); if (read) el.querySelector('.msgacts').append(read); } // speak.js
    return el;
  }

  // A picture being made: dots with drifting glows, "Making a picture…", the step and the percentage, then the latest step preview
  // over the dots. Its node is kept across live redraws (a new node would refetch the no-store preview); only what changed is set.
  const cards = new Map(); // part key → card
  const frameUrl = n => apiUrl('/api/conversation/' + encodeURIComponent(id) + '/picture?frame=' + n);
  function pictureCard(p, key) {
    let el = cards.get(key);
    if (!el) {
      el = h('div', { class: 'pcard' }, h('div', { class: 'pcard-dots' }, h('i', { class: 'pcard-glow a' }), h('i', { class: 'pcard-glow b' })),
        h('img', { class: 'pcard-img', alt: '', hidden: true, onload: () => el.classList.add('shot') }), // shown: the dots stop under it
        h('span', { class: 'pcard-status' }, '', h('i', { class: 'pcard-ell' }, '...')), h('span', { class: 'pcard-step' }),
        h('span', { class: 'pcard-pct', hidden: true }));
      cards.set(key, el);
    }
    el.style.setProperty('--ar', p.height / p.width); // every time: a node kept for the same key may belong to a new picture
    const [, shot, status, step, pill] = el.children, making = p.video ? 'Making a video' : 'Making a picture';
    if (status.firstChild.nodeValue !== making) status.firstChild.nodeValue = making;
    const pc = p.progress == null ? '' : Math.round(Math.min(1, Math.max(0, p.progress)) * 100) + '%';
    if (step.textContent !== p.text) step.textContent = p.text;
    if (pill.textContent !== pc) { pill.textContent = pc; pill.hidden = !pc; }
    if (el.dataset.frame !== String(p.frame)) { // a new preview: the only time src is set; the old frame shows until the new one loads
      el.dataset.frame = p.frame;
      if (p.frame) {
        const next = new Image(), url = frameUrl(p.frame);
        next.onload = () => { if (el.dataset.frame === String(p.frame)) { shot.src = url; shot.hidden = false; } };
        next.src = url;
      }
    }
    return el;
  }

  // A redraw reuses an unchanged part's node: applyEvent keeps every part object but the one that grew, so a frame builds only that
  // one (rebuilding a long run's thinking, tool output and Markdown every frame kept a phone too busy to take a tap).
  const built = new WeakMap();
  function part(p, key, shown) {
    if (p.t === 'image' || p.t === 'picture' || p.t === 'video') return buildPart(p, key, shown); // kept by steady(), steadyVideo() and cards
    let el = built.get(p);
    if (!el) built.set(p, el = buildPart(p, key, shown));
    return el;
  }
  function buildPart(p, key, shown = new Set()) {
    if (p.t === 'text') return h('div', { class: 'md' }, withPictures(p.text, shown));
    if (p.t === 'image') {
      const el = steady(p.src);
      if (el.tagName === 'IMG' && p.ar && !el.complete && !el.dataset.held) { // until it loads: the card's shape, its last preview behind
        el.dataset.held = '1';
        el.style.aspectRatio = String(1 / p.ar);
        el.style.width = '100%'; // an image still loading has no width of its own: without one the shape held no space
        if (p.frame) el.style.backgroundImage = `url("${frameUrl(p.frame)}")`;
        el.addEventListener('load', () => { el.style.aspectRatio = ''; el.style.width = ''; el.style.backgroundImage = ''; }, { once: true });
      }
      return el;
    }
    if (p.t === 'picture') return pictureCard(p, key);
    if (p.t === 'video') return steadyVideo(p.path);
    if (p.t === 'thinking') {
      const el = clone('tpl-thinking');
      el.dataset.key = key; // which part this fold is, so an opened fold stays open across live redraws
      el.querySelector('.fold-text').textContent = p.text.trim().split('\n')[0];
      el.querySelector('.fold-body').append(md(p.text, shown)); // a picture the reply shows already: not again
      return el;
    }
    if (p.t === 'tool') {
      const el = clone('tpl-tool');
      el.dataset.key = key;
      el.querySelector('.tool-name').textContent = p.name;
      el.querySelector('code').textContent = p.args;
      el.querySelector('.tool-out').textContent = [p.args, p.result].filter(Boolean).join('\n\n');
      el.querySelector('.tool-ok').hidden = p.result.startsWith('ERROR');
      return el;
    }
    if (p.t === 'note') return h('p', { class: 'muted' }, p.text);
    const el = clone('tpl-delegate'); // stage: a worker's turn
    el.querySelector('.who').textContent = p.title;
    return el;
  }

  function approval(p) {
    const el = clone('tpl-approval');
    el.classList.toggle('done', approvalDone(answered, p));
    el.querySelector('.approval-title').textContent = p.title;
    el.querySelector('p').textContent = p.message;
    el.querySelector('.approval-actions').replaceChildren(...p.choices.map((c, i) =>
      h('button', { class: i === p.choices.length - 1 ? 'btn' : 'btn ghost', onclick: async () => {
        el.classList.add('done');
        answered = p.nonce;
        try { await api.post('/api/answer', { id, nonce: p.nonce, choice: c.value }); } catch (err) { answered = null; el.classList.remove('done'); fail(err); }
      } }, c.label)));
    return el;
  }

  // With View thinking off, a run of working steps goes into one WORKED row, keyed by its first step (which a growing run keeps).
  function worked(run) {
    const el = clone('tpl-thinking'), body = el.querySelector('.fold-body');
    el.classList.add('worked');
    el.dataset.key = run[0][1] + 'w';
    el.querySelector('.fold-tag').textContent = '✦ Worked';
    el.querySelector('.fold-text').textContent = workSummary(run.map(([p]) => p));
    body.classList.remove('md');
    body.append(...run.map(([p, key]) => part(p, key)));
    return el;
  }

  function liveNodes() {
    const out = outbox ? [message(outbox.message)] : [];
    if (live.parts.length) {
      const el = clone('tpl-msg-reply');
      const items = keyed(live), nodes = [];
      const shown = mediaShown(live.parts);
      for (let i = 0; i < items.length; i++) {
        if (viewThinking || !isWork(items[i][0])) { nodes.push(part(...items[i], shown)); continue; }
        let j = i;
        while (j < items.length && isWork(items[j][0])) j++;
        nodes.push(worked(items.slice(i, j)));
        i = j - 1;
      }
      el.querySelector('.md').replaceWith(...nodes);
      el.querySelector('.stamp').remove();
      el.querySelector('.msgacts').remove();
      out.push(el);
    }
    if (live.busy && live.status) out.push(h('p', { class: 'livestatus' }, live.status)); // the desktop's status line under its reply
    if (live.prompt) out.push(approval(live.prompt));
    return out;
  }

  function ring(el, f) {
    const pct = Math.round(f * 100);
    el.style.setProperty('--ctx', pct);
    el.style.setProperty('--ctxc', RING[ringColor(f)]);
    el.querySelector('span').textContent = pct + '%';
  }

  // One card of the popover: its title and ring, used of the window, the bar and a row per part.
  function contextCard({ title, context: c }) {
    const f = c?.fraction || 0, mini = h('i', { class: 'ctxring mini' }, h('span'));
    ring(mini, f);
    const sum = Object.values(c?.parts || {}).reduce((a, b) => a + b, 0);
    const rows = c ? PARTS.map(([k, name, color]) => [name, color, k === 'reply' ? Math.max(0, c.used - sum) : c.parts[k] || 0]).filter(r => r[2] > 0) : [];
    if (c?.nCtx) rows.push(['Free space', '', Math.max(0, c.nCtx - c.used)]);
    const share = n => c?.nCtx ? Math.round(n / c.nCtx * 100) + '%' : '';
    const swatch = color => { const i = h('i'); if (color) i.style.background = color; return i; };
    return h('div', { class: 'ctxcard' },
      h('div', { class: 'ctxpop-head' }, h('b', null, title), h('span', { class: 'ctxpop-pct' }, mini)),
      h('div', { class: 'ctxpop-used' },
        h('span', null, c ? (c.nCtx ? `${fmt(c.used)} / ${fmt(c.nCtx)}` : `${fmt(c.used)} tokens (context size unknown)`) : 'Nothing measured yet'),
        h('span', null, c?.nCtx ? `${Math.round(f * 100)}% used` : '')),
      h('div', { class: 'ctxbar', 'aria-hidden': 'true' }, rows.filter(r => r[1] && c.nCtx).map(([, color, n]) => {
        const i = swatch(color); i.style.width = n / c.nCtx * 100 + '%'; return i;
      })),
      h('ul', { class: 'ctxrows' }, rows.map(([name, color, n]) =>
        h('li', { class: color ? null : 'free' }, swatch(color), h('span', null, name), h('b', null, fmt(n)), h('small', null, share(n))))));
  }

  // The header's rings (the Chat screen has a second, for the Partner) and the popover, a card each (contextCards).
  function drawContext() {
    const cards = contextCards(contexts, context);
    view.querySelectorAll('.vhead .ctxring').forEach((el, i) => {
      el.hidden = i >= cards.length;
      ring(el, cards[i]?.context?.fraction || 0);
      el.setAttribute('aria-label', cards.length > 1 && cards[i] ? `${cards[i].title} used` : 'Context used');
    });
    pop.replaceChildren(...cards.map(contextCard));
  }

  function drawSuggestion() { // the Chat screen's chip (the Code screen has none)
    const chip = view.querySelector('[data-suggest]'), text = chip && suggestionShown(live, $('#chatbox').value);
    if (!chip) return;
    chip.classList.toggle('hidden', !text);
    if (text && chip.textContent !== text) chip.textContent = text;
  }

  // The to-do card over the box: rebuilt only when its rows change (a redraw mid-slide would cut the slide); folded (the grab bar,
  // remembered on this phone) it shows the current item alone with its place. Hidden once every item is done: when the shown
  // list's last item gets its check, the check shows a moment, then the card slides shut (.closing); a list loaded done stays hidden.
  const folded = () => localStorage.getItem('todoFolded') === '1';
  function drawTodo() {
    const card = view.querySelector('.composer .todo'), rows = todoRows(todoShown(todo, live.busy)), key = JSON.stringify(rows);
    const finished = rows.length > 0 && rows.every(r => r.state === 'done'), closing = card.classList.contains('closing');
    const same = card.dataset.conv === String(id);
    card.dataset.conv = id;
    if (!finished || !same) card.classList.remove('closing');
    if (finished && same && !card.hidden && !closing && !matchMedia('(prefers-reduced-motion: reduce)').matches) {
      card.style.setProperty('--h', card.offsetHeight + 'px'); // shrink from its own height, not a guess
      card.classList.add('closing');
      const shut = e => { // the card's own slide, not a row's animation bubbling up
        if (e.target !== card) return;
        card.removeEventListener('animationend', shut);
        if (card.classList.contains('closing')) { card.hidden = true; card.classList.remove('closing'); }
      };
      card.addEventListener('animationend', shut);
    } else if (!(finished && same && closing)) card.hidden = !rows.length || finished;
    card.classList.toggle('folded', folded());
    card.querySelector('.grab').ariaLabel = folded() ? 'Unfold the to-do list' : 'Fold the to-do list';
    if (card.dataset.key === key) return;
    card.dataset.key = key;
    card.querySelector('ol').replaceChildren(...rows.map(r => h('li', { class: [r.state, r.cur && 'cur'].filter(Boolean).join(' ') || null },
      h('span', { class: 'box' }, r.state === 'done' ? '\u2713' : ''), h('span', { class: 'txt' }, r.text), r.cnt && h('span', { class: 'cnt' }, r.cnt))));
  }
  document.addEventListener('click', e => {
    if (!e.target.closest('.todo .grab')) return;
    localStorage.setItem('todoFolded', folded() ? '0' : '1');
    for (const card of document.querySelectorAll('.composer .todo')) {
      card.classList.toggle('folded', folded());
      card.querySelector('.grab').ariaLabel = folded() ? 'Unfold the to-do list' : 'Fold the to-do list';
    }
  });

  function drawState() {
    drawSuggestion();
    drawTodo();
    view.querySelector('[data-stop]').classList.toggle('hidden', !live.busy);
    const n = live.queued, queue = view.querySelector('.queue');
    queue.classList.toggle('hidden', !n);
    // one row per queued message (the PC's rows): Queued or Steering…, its text, and Send now while the running reply takes it
    queue.replaceChildren(...(live.queue.length ? live.queue.map((m, index) => h('div', { class: 'qrow' },
      h('span', { class: 'dot live' }), h('small', {}, m.steering ? 'Steering…' : 'Queued'),
      h('span', { class: 'qtext' }, (m.text || '(attachments)') + (m.files ? ` · ${m.files} attachment${m.files === 1 ? '' : 's'}` : '')),
      m.canSteer && h('button', { class: 'btn ghost tight', onclick: e => {
        e.currentTarget.disabled = true;
        post('steer', { index }).catch(fail);
      } }, 'Send now')))
      : [h('span', { class: 'dot live' }), ` ${n} message${n === 1 ? '' : 's'} queued`]));
  }

  // Per frame only the live reply's nodes are replaced; the saved messages' nodes are built when a load lands (`all`).
  function drawLive() {
    const open = new Set(liveEls.flatMap(el => [...el.querySelectorAll('details[open]')].map(d => d.dataset.key)));
    autoThink = foldThinking(open, keyed(live).filter(([p]) => p.t === 'thinking').map(([, k]) => k), autoThink, viewThinking);
    liveEls.forEach(el => el.remove());
    liveEls = liveNodes();
    liveEls.forEach(el => el.querySelectorAll('details[data-key]').forEach(d => { d.open = open.has(d.dataset.key); })); // reused folds too
    msgs.append(...liveEls);
    // A kept card still moved into the new reply node, and a moved node restarts its CSS animations: pin them to the page's clock
    // so the glow and the counting dots run on unbroken (real elements, not pseudo-elements: every engine lists their animations).
    // A card no longer drawn is let go.
    cards.forEach((el, k) => el.isConnected
      ? el.querySelectorAll('.pcard-glow, .pcard-ell').forEach(n => n.getAnimations?.().forEach(a => { a.startTime = 0; }))
      : cards.delete(k));
  }

  function draw(toEnd, all = false) {
    cancelAnimationFrame(frame);
    drawGen++;
    const stick = toEnd || msgs.scrollHeight - msgs.scrollTop - msgs.clientHeight < 80;
    if (all) { msgs.replaceChildren(...saved.map(message)); liveEls = []; }
    drawLive();
    drawState();
    drawContext();
    if (stick) msgs.scrollTop = msgs.scrollHeight;
    if (view.id === 'view-chat') view.classList.toggle('fresh', !id && !msgs.childElementCount); // a new chat: centred on a large screen
  }
  const drawSoon = () => { cancelAnimationFrame(frame); frame = requestAnimationFrame(() => draw(false)); };

  const notFound = () => { stopEvents(); msgs.replaceChildren(h('div', { class: 'card empty' }, 'This chat is not on this PC any more.')); };

  // The conversation's messages, title and context; after `saved` the live reply is in the messages, so it goes.
  async function load(mine, cut = null, refetch = false) {
    const seq = ++loadSeq;
    let conv;
    try { conv = await api.get('/api/conversation/' + encodeURIComponent(id)); }
    catch (err) { if (mine === gen) { if (err.status === 404) notFound(); else fail(err); } return false; }
    if (mine !== gen) return false;
    const r = landLoad(applied, seq, conv, context);
    const changed = !!r && JSON.stringify(r.messages) !== JSON.stringify(saved); // hello refetches on every connection
    if (r) {
      applied = seq;
      saved = r.messages;
      if (outbox && saved.length > outbox.after) outbox = null; // the PC has it now
      context = r.context;
      contexts = conv.contexts ?? null;
      todo = conv.todo || null;
      view.querySelector('.vtitle').textContent = r.title;
      if (view.id === 'view-chat') view.querySelector('.vsub').textContent = r.sub; // the Code screen's shows the folder
    }
    if (cut) live = landSaved(live, cut); // even an outrun load: the newer one's messages hold the reply too
    draw(!refetch, changed); // a refetch keeps the scroll where it is
    if (cut && r) autoSpeak(saved.at(-1), msgs); // a finished reply: Read replies aloud (speak.js)
    return true;
  }

  // EventSource cannot tell a refusal from a drop: after a few failures in a row, ask the API; a 403 or 404 ends the retries.
  async function dropped(mine, n) {
    if (n < 3 || mine !== gen) return;
    try { await api.get('/api/conversation/' + encodeURIComponent(id)); }
    catch (err) {
      if (mine !== gen) return;
      if (err.status === 404) notFound();
      else if (err.status === 403) { stopEvents(); fail(err); }
    }
  }

  function onEvent(mine, ev) {
    if (mine !== gen) return;
    const wasBusy = live.busy;
    live = applyEvent(live, ev);
    if (live.busy !== wasBusy) chatsChanged(); // the panel's replying dot comes and goes with the reply
    todo = todoFromTool(ev) || todo;
    tap?.(ev, live);
    if (ev.e === 'context') { // a card of two follows its worker's calls; the second card itself comes with the next load
      context = live.context;
      contexts = contexts?.map(c => c.role === ev.role ? { ...c, context: live.context } : c) ?? null;
    }
    if (live.refetch) { live = { ...live, refetch: false }; load(mine, cutOf(live, ev), true); }
    if (live.reopen) { live = { ...live, reopen: false }; listen(mine); }
    drawSoon();
  }

  const listen = mine => { stopEvents(); stopEvents = api.events(id, ev => onEvent(mine, ev), n => dropped(mine, n)); };

  async function show(params) {
    const mine = ++gen;
    stopSpeech(); // another conversation (or the same one again)
    stopEvents();
    stopEvents = () => {};
    chatId = id = params?.id ?? null;
    live = emptyLive();
    todo = null;
    autoThink = null; // another conversation's keys can repeat this one's
    answered = null;
    outbox = null;
    saved = [];
    context = contexts = null;
    pop.hidden = true;
    view.querySelector('.vtitle').textContent = id ? '' : 'New chat';
    view.querySelector('.vsub').textContent = '';
    draw(true, true);
    if (!id || !await load(mine)) return; // a new chat stays empty until the composer sends
    listen(mine);
  }

  outgoing = (to, text, paths) => {
    stopSpeech(); // a new send
    live = { ...live, suggestion: '' }; // sent: the box empties next, and the old suggestion stays gone
    drawSuggestion();
    if (!to || to !== id) return; // a new chat: the follow to it loads the message
    outbox = { message: { role: 'user', text, time: new Date().toISOString(), images: paths.map(picture) }, after: saved.length };
    draw(true);
  };
  sent = (ok, queued, notice) => {
    if (outbox && (!ok || queued || notice)) { outbox = null; draw(false); } // failed (the text stays in the box) or queued (the queue chip says it)
    if (notice) { msgs.append(h('p', { class: 'cmdnotice' }, notice)); msgs.scrollTop = msgs.scrollHeight; } // a new chat has no outbox, the notice still shows
    if (!outbox || !ok || queued || notice) return;
    load(gen, null, true);
  };

  // Another PC (main.js usePc): this chat's stream and any load on its way are the old PC's.
  document.addEventListener('ao:pc', () => { gen++; stopEvents(); stopEvents = () => {}; });

  // The ⋯ menu: its state from the conversations list, fetched as it opens (the Archive label follows it).
  let menu = null;
  const post = (verb, body) => api.post('/api/conversation/' + encodeURIComponent(id) + '/' + verb, body);
  async function readMenu() {
    if (!id) return null;
    const mine = gen;
    let list;
    try { list = await api.get('/api/conversations'); } catch (err) { fail(err); return null; }
    if (mine !== gen) return null;
    menu = chatMenu(list, id);
    $('#chatarchive span').textContent = menu?.archiveLabel || 'Archive';
    return menu;
  }
  const act = fn => async () => { if (!id) { closeOverlays(); return; } await fn(); };
  const rename = act(() => { const was = view.querySelector('.vtitle').textContent; askName('RENAME CHAT', was, async title => {
    if (title === was) return; // unchanged: a derived title stays derived, as on the desktop
    try { await post('rename', { title }); } catch (err) { fail(err); return; }
    chatsChanged();
    load(gen, null, true);
  }); });
  const moveTo = async (project, name) => {
    closeOverlays();
    try { await post('move', { project }); } catch (err) { fail(err); return; }
    chatsChanged();
    toast(project ? 'Moved to ' + name : 'Removed from the project');
  };
  const move = act(async () => {
    const m = menu || await readMenu();
    if (!m) return;
    if (m.archived) { closeOverlays(); toast('Unarchive it first'); return; }
    const row = (text, ic, onclick) => h('button', { class: 'drawer-item', onclick }, icon(ic, 'ic sm'), ' ' + text);
    $('#moveList').replaceChildren(...m.targets.map(p => row(p.name, 'folder', () => moveTo(p.id, p.name))),
      row('New project…', 'plus', () => askName('NEW PROJECT', '', async name => {
        if (!name) return;
        let made;
        try { made = await api.post('/api/projects', { name, kind: m.kind }); } catch (err) { fail(err); return; }
        moveTo(made.id, name);
      }, 'Create and move')),
      m.project && row('Remove from ' + m.project.name, 'back', () => moveTo(null)));
    openSheet('sheet-move');
  });
  const archive = act(async () => {
    const m = menu || await readMenu();
    closeOverlays();
    if (!m) return;
    try { await post('archive', { archived: !m.archived }); } catch (err) { fail(err); return; }
    chatsChanged();
    menu = null;
    toast(m.archived ? 'Unarchived' : 'Archived');
  });
  const copyReply = () => {
    closeOverlays();
    const text = lastReply(saved);
    if (!text) { toast('No reply to copy'); return; }
    navigator.clipboard.writeText(text).then(() => toast('Copied'), () => toast('Could not copy'));
  };

  // Bound once at load, not in the Chat screen's mount: the Code screen shares these buttons and may be visited first.
  document.querySelectorAll('[data-stop]').forEach(b => b.addEventListener('click', () => api.post('/api/stop', { id }).catch(fail)));
  const chatBox = $('#chatbox');
  chatBox.addEventListener('input', drawSuggestion);
  $('[data-suggest]').addEventListener('click', () => takeSuggestion(live, chatBox));
  document.querySelectorAll('.ctxring[data-ctx]').forEach(b => b.addEventListener('click', e => { e.stopPropagation(); pop.hidden = !pop.hidden; }));
  document.addEventListener('click', e => { if (!pop.hidden && !pop.contains(e.target)) pop.hidden = true; });

  // a regular chat's Browser (the header's globe): the Code tab's Browser pane, moved here while it shows
  registerScreen('browser', { show: async () => (await import('./tools.js')).mountBrowser(document.getElementById('browserhost')) });
  registerScreen('chat', {
    mount() {
      $('#view-chat [data-sheet="sheet-chatmenu"]').addEventListener('click', () => { menu = null; readMenu(); });
      $('#chatrename').addEventListener('click', rename);
      $('#chatmove').addEventListener('click', move);
      $('#chatarchive').addEventListener('click', archive);
      $('#chatcopy').addEventListener('click', copyReply);
      $('#chatdelete').addEventListener('click', () => id ? askDeleteChat(id, view.querySelector('.vtitle').textContent) : closeOverlays());
    },
    show: params => { use($('#view-chat')); import('./tools.js').then(t => t.mountWs($('#view-chat'), 'chat')); return show(params); },
  });
  showIn = (v, params) => { use(v); return show(params); };
}
