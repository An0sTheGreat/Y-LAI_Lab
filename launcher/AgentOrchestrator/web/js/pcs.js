// The panel's PC list: this PC first and ticked, then the owner's other PCs with their online state; tap one to switch.
import { api } from './api.js';
import { h } from './h.js';
import { fail, toast, closeOverlays, usePc, rememberPcs, pcAlias, setPcAlias, showPcName } from './main.js';

const label = pc => pcAlias(pc.dnsName) || pc.pc; // the name given it on this device, else its own

export const list = () => api.get('/api/pcs').then(rememberPcs);

// Switches in place (main.js usePc); the PC the app talks to now (self) just closes the drawer.
export function switchTo(pc) {
  if (pc.self) { closeOverlays(); return; }
  if (!pc.online) { toast(`${label(pc)} is offline`); return; }
  usePc(pc.dnsName, pc.pc);
}

async function draw() {
  let pcs;
  try { pcs = await list(); } catch (err) { fail(err); return; }
  const tpl = document.getElementById('tpl-pc').content.firstElementChild;
  document.getElementById('pcList').replaceChildren(...pcs.sort((a, b) => b.self - a.self).map(pc => {
    const el = tpl.cloneNode(true);
    el.querySelector('.pc-name').replaceChildren((pc.primary ? '★ ' : '') + label(pc), pcAlias(pc.dnsName) ? h('small', null, pc.pc) : '');
    el.querySelector('.pc-self').toggleAttribute('hidden', !pc.self); // an <svg>: no .hidden property
    el.querySelector('.dot').classList.toggle('off', !pc.online);
    const go = el.querySelector('.pc');
    go.setAttribute('aria-label', `${label(pc)}, ${pc.self ? 'this PC' : pc.online ? 'online' : 'offline'}`);
    go.addEventListener('click', () => switchTo(pc));
    el.querySelector('.pc-edit').setAttribute('aria-label', 'Rename ' + label(pc));
    el.querySelector('.pc-edit').addEventListener('click', () => rename(el, pc));
    return el;
  }));
}

// The pencil: the row becomes a name box. Enter (or leaving it) keeps the name, Escape leaves it as it was; blank, or the
// PC's own name, goes back to its own. The name is for this device only.
function rename(row, pc) {
  const input = h('input', { class: 'pc-rename', value: label(pc), placeholder: pc.pc, enterkeyhint: 'done', 'aria-label': 'Name for ' + pc.pc });
  let done = false;
  const finish = keep => {
    if (done) return;
    done = true;
    if (keep) { const v = input.value.trim(); setPcAlias(pc.dnsName, v === pc.pc ? '' : v); if (pc.self) showPcName(); }
    draw();
  };
  input.addEventListener('keydown', e => { e.stopPropagation(); if (e.key === 'Enter') finish(true); else if (e.key === 'Escape') finish(false); });
  input.addEventListener('blur', () => finish(true));
  row.replaceChildren(input);
  input.focus();
  input.select();
}

// Fresh online states each time the drawer opens or the panel's PC switcher unfolds.
document.addEventListener('click', e => { if (e.target.closest('[data-drawer],[data-disclose="pcList"]')) draw(); });
document.addEventListener('ao:hello', draw); // after a switch: the new PC ticked, the first one a tap away again
