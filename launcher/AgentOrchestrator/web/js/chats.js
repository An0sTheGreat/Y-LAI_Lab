// The left panel's conversations (the desktop sidebar's lists): CHAT and CODE (each kind's groups, then its chats in no group),
// PROJECTS, ARCHIVED, the search sheet, the group menu, the foldable section headings and the foot's lifetime tokens.

// The foot's lifetime tokens, short (1.1B, 12.3K). Pure: Node tests it.
export const lifetimeTokens = n => new Intl.NumberFormat('en-US', { notation: 'compact', maximumFractionDigits: 1 }).format(n);

// /api/conversations' groups and recents split by kind: a group shows in the section of its kind or of any chat it holds (only
// that kind's chats under it); an empty group with no kind shows in both. Pure: Node tests it.
export function sections({ projects = [], recents = [] } = {}) {
  const part = kind => ({
    groups: projects.filter(p => p.kind === kind || p.items.some(c => c.kind === kind) || (!p.kind && !p.items.length))
      .map(p => ({ ...p, items: p.items.filter(c => c.kind === kind) })),
    loose: recents.filter(c => c.kind === kind),
  });
  return { chat: part('chat'), code: part('code') };
}

if (typeof document !== 'undefined') {
  const { api } = await import('./api.js');
  const { openRoot, current, go, fail, askDeleteChat, askName, confirmSheet, openSheet, closeOverlays } = await import('./main.js');
  const { h, icon } = await import('./h.js');
  const { longPress } = await import('./util.js');

  const $ = s => document.querySelector(s);
  let data = { projects: [], recents: [], projectChats: [], archived: [] }, loads = 0;
  const openChat = c => openRoot(c.kind === 'code' ? 'code' : 'chat', { id: c.id });

  function chatRow(c, indent) {
    const el = h('button', { class: 'drawer-item navchat' + (indent ? ' indent' : ''), dataset: { id: c.id }, onclick: () => openChat(c) },
      icon(c.kind === 'code' ? 'code' : 'chat', 'ic sm'), h('span', { class: 'navtitle' }, c.title),
      c.busy && h('span', { class: 'dot live', 'aria-label': 'replying' }));
    longPress(el, () => askDeleteChat(c.id, c.title));
    return el;
  }

  // A group's heading (long press: its menu) and its chats; its + starts a chat of the section's kind (a code one in the group).
  function groupRows(p, kind) {
    const plus = h('button', { class: 'iconbtn sm', 'aria-label': 'New chat in group',
      ...(kind === 'code' ? { 'data-newcode': true, 'data-project': p.id } : { 'data-newchat': true }) }, icon('plus', 'ic sm'));
    const head = h('div', { class: 'drawer-item navgroup' }, icon('folder', 'ic sm'), h('span', { class: 'navtitle' }, p.name), plus);
    longPress(head, () => projectMenu(p));
    return [head, ...p.items.map(c => chatRow(c, true))];
  }

  // A group's menu (long press on its heading): Rename, Delete group (its chats move out of it). The list reloads after each.
  let project = null;
  function projectMenu(p) {
    project = p;
    $('#sheet-projmenu .secthead').textContent = p.name.toUpperCase();
    openSheet('sheet-projmenu');
  }
  const projectPost = (verb, body) => api.post('/api/project/' + encodeURIComponent(project.id) + '/' + verb, body);
  function renameProject() {
    askName('RENAME PROJECT', project.name, async name => {
      if (!name) return;
      try { await projectPost('rename', { name }); } catch (err) { fail(err); return; }
      load();
    });
  }
  function deleteProject() {
    closeOverlays();
    confirmSheet('Delete group', `Delete "${project.name}"? Its chats are kept and move out of the group.`, async () => {
      try { await projectPost('delete'); } catch (err) { fail(err); return; }
      load();
    });
  }

  // The open conversation lit in the list.
  function mark() {
    const id = current().params?.id;
    document.querySelectorAll('#drawer .navchat').forEach(el => el.classList.toggle('on', !!id && el.dataset.id === id));
  }

  function draw() {
    const { chat, code } = sections(data), projectChats = data.projectChats || [], archived = data.archived || [];
    const rows = (part, kind) => [...part.groups.flatMap(p => groupRows(p, kind)), ...part.loose.map(c => chatRow(c))];
    $('#chatlist').replaceChildren(...rows(chat, 'chat'));
    $('#codelist').replaceChildren(...rows(code, 'code'));
    $('#projectchats').replaceChildren(...(projectChats.length ? projectChats.map(c => chatRow(c)) : [h('p', { class: 'navempty' }, 'No projects yet')]));
    $('#archived').replaceChildren(...archived.map(c => chatRow(c)));
    $('#drawer .archive-row .count').textContent = archived.length;
    $('#drawer .archive-row').hidden = !archived.length;
    mark();
    search();
  }

  // Titles containing the query; with no query, the three latest chats as SUGGESTED (the concept's sheet).
  function search() {
    const q = $('#sheet-search input').value.trim().toLowerCase();
    const all = [...data.projects.flatMap(p => p.items), ...data.recents, ...(data.projectChats || []), ...(q ? data.archived : [])];
    const hits = q ? all.filter(c => c.title.toLowerCase().includes(q))
      : all.sort((a, b) => new Date(b.updated) - new Date(a.updated)).slice(0, 3);
    $('#searchResults').replaceChildren(
      h('p', { class: 'secthead' }, q ? (hits.length ? 'RESULTS' : 'NO MATCHES') : 'SUGGESTED'),
      ...hits.map(c => h('button', { class: 'drawer-item', onclick: () => openChat(c) },
        icon(c.kind === 'code' ? 'code' : 'chat', 'ic sm'), ' ' + c.title)));
  }

  async function load() {
    const mine = ++loads;
    let d;
    try { d = await api.get('/api/conversations'); } catch (err) { fail(err); return; }
    if (mine !== loads) return; // a later load is on its way
    data = d;
    draw();
    // PROJECTS shows while Settings has Projects on (the list leaves project conversations out when it is off)
    api.get('/api/settings').then(s => { $('#projectsec').hidden = s.general?.projects === false; }, () => {});
  }
  // The foot's lifetime tokens: all the owner's PCs, as the Usage page's LIFETIME.
  const tokens = () => api.get('/api/usage').then(u => {
    $('#meTokens').textContent = `${lifetimeTokens(u.combined ?? u.lifetime ?? 0)} lifetime tokens`; // the desktop's "1.1B lifetime tokens"
  }, () => {});

  // The section headings fold (each kept on this device).
  const FOLD = 'ao.fold.';
  document.querySelectorAll('#drawer .navsec').forEach(sec => {
    try { sec.classList.toggle('folded', localStorage.getItem(FOLD + sec.dataset.sec) === '1'); } catch {}
  });
  document.addEventListener('click', e => {
    const head = e.target.closest('#drawer [data-fold]');
    if (head) {
      const sec = head.closest('.navsec'), folded = sec.classList.toggle('folded');
      try { localStorage.setItem(FOLD + sec.dataset.sec, folded ? '1' : '0'); } catch {}
      return;
    }
    // CODE's + and a code group's +: a new Code conversation (code.js picks its folder), in the group when it has one.
    const b = e.target.closest('#drawer [data-newcode]');
    if (b) go('code', b.dataset.project ? { project: b.dataset.project } : {});
  });
  $('#sheet-search input').addEventListener('input', search);
  $('#projrename').addEventListener('click', renameProject);
  $('#projdelete').addEventListener('click', deleteProject);
  // Reloads on every screen change (a chat opened, made, renamed, moved, archived or deleted: main.js chatsChanged), when the
  // page is shown again and after a (re)connect.
  document.addEventListener('ao:chats', load);
  document.addEventListener('ao:hello', () => { load(); tokens(); });
  document.addEventListener('visibilitychange', () => { if (!document.hidden) { load(); tokens(); } });
  load(); // main.js may have shown the first screen (and said hello) before this module ran
  tokens();
}
