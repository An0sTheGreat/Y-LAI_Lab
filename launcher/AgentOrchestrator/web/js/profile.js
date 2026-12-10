// The Profile (the drawer foot's picture and name open it): the desktop's Profile window from GET /api/profile: the picture and
// name (POST /api/profile, /api/profile/picture), the OpenRouter credit, six usage figures, the token activity and the PCs. On a
// large screen a window over the app, as Settings'; on a phone a card that rises from the drawer's profile row. Connect now and
// Sign out stay on the PC. The heatmap levels and the formats are pure (Node tests them); the DOM part loads only in a page.
import { api, call } from './api.js';
import { h, icon } from './h.js';
import { lifetimeTokens } from './chats.js';

/* ---------- pure ---------- */
// The heatmap's cells, a column of 7 per week (Sunday first), the last column this week's, from activity.tokens (every day from a
// Sunday to today): 1-4 by the share of the busiest day shown (any use is at least 1), 0 for none, null for the days still to come.
export function heatLevels(tokens = [], weeks = 52) {
  const all = [...tokens, ...Array((7 - tokens.length % 7) % 7).fill(null)];
  const cells = [...Array(Math.max(0, weeks * 7 - all.length)).fill(0), ...all].slice(-weeks * 7);
  const max = Math.max(0, ...cells.filter(t => t != null));
  return cells.map(t => t == null ? null : t > 0 ? Math.min(4, Math.ceil(4 * t / max)) : 0);
}
// The desktop's UsageStats.Duration: "8h 13m", "4m 05s", "12s".
export function duration(sec) {
  const t = Math.max(0, Math.round(sec || 0)), hh = Math.floor(t / 3600), mm = Math.floor(t % 3600 / 60), ss = t % 60;
  return hh ? `${hh}h ${mm}m` : mm ? `${mm}m ${String(ss).padStart(2, '0')}s` : `${ss}s`;
}
// RemoteCatalog.CreditText's figure: the sign before the $ ("-$0.43").
export const money = n => (n < 0 ? '-$' : '$') + Math.abs(n).toFixed(2);
export const days = n => n === 1 ? '1 day' : `${n} days`;

/* ---------- the screen ---------- */
if (typeof document !== 'undefined') {
  const { fail, toast, closeOverlays } = await import('./main.js');
  const $ = s => document.querySelector(s);
  const win = $('#profwin'), dlg = win.querySelector('.profdlg'), nameBox = win.querySelector('.profname'), file = win.querySelector('[data-proffile]');
  const large = matchMedia('(min-width: 768px) and (min-height: 561px)'); // styles.css's large-screen block
  let data = null, opener = null;

  // The picture (GET /api/profile/picture?v=stamp, as main.js's foot) or the name's initial.
  const face = (stamp, name) => stamp ? h('img', { src: `${api.base}/api/profile/picture?v=${stamp}`, alt: '' }) : (name || '?')[0].toUpperCase();
  const section = (cap, ...body) => [h('div', { class: 'profrule' }), typeof cap === 'string' ? h('p', { class: 'profcap' }, cap) : cap, ...body];

  function draw() {
    if (!data) return;
    const d = data, wide = large.matches, weeks = wide ? 52 : 12;
    win.querySelector('[data-profav]').replaceChildren(face(d.picture, d.name));
    if (document.activeElement !== nameBox) nameBox.value = d.name || '';
    const credit = win.querySelector('[data-profcredit]');
    credit.hidden = d.credit == null;
    if (d.credit != null) credit.querySelector('.amt').textContent = money(d.credit);
    const stats = [[lifetimeTokens(d.lifetime || 0), 'Lifetime tokens'], [lifetimeTokens(d.peak || 0), 'Peak tokens'],
      [duration(d.longestTask), 'Longest task'], [days(d.longestStreak || 0), 'Longest streak'], [days(d.currentStreak || 0), 'Current streak'],
      [String(d.activeDays || 0), 'Active days']];
    const t = d.tailnet;
    win.querySelector('[data-profbody]').replaceChildren(
      ...section('Usage', h('div', { class: 'profstats' }, stats.map(([v, l]) => h('div', {}, h('b', {}, v), h('span', {}, l))))),
      ...section(h('p', { class: 'profcap mid' }, wide ? `Token activity · last 52 weeks · ${d.pcCount || 1} PC${d.pcCount === 1 ? '' : 's'}` : 'Last 12 weeks'),
        h('div', { class: 'heat' }, heatLevels(d.activity?.tokens, weeks).map(l => h('i', { 'data-l': l }))),
        h('div', { class: 'heatlegend' }, 'Less', [0, 1, 2, 3, 4].map(l => h('i', { 'data-l': l })), 'More')),
      ...(t ? section('PCs', h('div', { class: 'profpcs' }, h('h4', {}, 'Connect your PCs · Tailscale'),
        t.login && h('div', { class: 'sub' }, 'Signed in as ' + t.login),
        [{ name: t.self?.name, ip: t.self?.ip, online: true, note: 'this PC' }, ...(t.pcs || [])].map(p =>
          h('div', { class: 'pc' }, h('span', { class: 'st' + (p.online ? '' : ' off') }), h('b', {}, p.name),
            p.ip && h('span', { class: 'ip' }, p.ip), p.note && h('span', { class: 'ip' }, '· ' + p.note))))) : []));
  }
  const load = () => api.get('/api/profile').then(d => { data = d; draw(); }, fail);

  function open() {
    if (!win.hidden) return;
    if (large.matches) closeOverlays(); // the drawer (an iPad in portrait) and any sheet would sit over the window; a phone's card rises from the open drawer
    opener = document.activeElement;
    win.hidden = false;
    $('#app').inert = $('#drawer').inert = true; // Tab stays in the Profile
    dlg.focus();
    draw();
    load();
  }
  function close() {
    if (win.hidden) return;
    nameBox.blur(); // saves a changed name
    win.hidden = true;
    $('#app').inert = $('#drawer').inert = false;
    opener?.focus?.();
  }

  // The name: saved on Enter or on leaving the box, when it changed; the PC answers with the name it keeps (blank: the Windows user's).
  async function saveName() {
    const name = nameBox.value.trim();
    if (!data || name === data.name) return;
    let r;
    try { r = await api.post('/api/profile', { name }); } catch (err) { fail(err); return; }
    data.name = nameBox.value = r.name;
    $('#meName').textContent = r.name;
    draw();
  }
  nameBox.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); nameBox.blur(); } });
  nameBox.addEventListener('blur', saveName);

  // The picture: a chosen file as the body with its type; an empty body removes it. Then the new stamp (hello's) for both avatars.
  const TOO_BIG = 'That picture is too big (5 MB at most)';
  async function setPicture(body, type) {
    try { await call('/api/profile/picture', { method: 'POST', body, headers: type ? { 'Content-Type': type } : {} }); }
    catch (err) { if (err.status === 413) toast(TOO_BIG); else if (err.status === 400) toast("That isn't a picture the PC can read"); else fail(err); return; }
    let me;
    try { me = await api.get('/api/hello'); } catch (err) { fail(err); return; }
    if (data) { data.picture = me.picture; draw(); }
    $('#meAvatar').replaceChildren(face(me.picture, me.profile || me.user));
  }
  file.addEventListener('change', () => {
    const f = file.files[0];
    file.value = '';
    if (f) f.size > 5 << 20 ? toast(TOO_BIG) : setPicture(f, f.type);
  });

  $('#meProfile').addEventListener('click', open);
  win.addEventListener('click', e => {
    if (e.target === win || e.target.closest('[data-profclose]')) close(); // the backdrop, ×, or the card's Close
    else if (e.target.closest('[data-profpic]')) file.click();
    else if (e.target.closest('[data-profremove]')) setPicture(new Blob([]));
  });
  addEventListener('keydown', e => { if (e.key === 'Escape' && !win.hidden) { e.stopPropagation(); close(); } }, true);
  large.addEventListener('change', draw); // 52 weeks or 12
}
