// The full-screen picture viewer, shared by the Images tab and a chat's pictures: the picture follows the finger and settles on
// the next or previous one (or back), pinch zooms (1-5x) and pans while zoomed, a double tap zooms in or back out, arrow keys and
// Escape on a keyboard. The bar: Close, then the caller's actions (Use these settings, Delete). settle/clampPan are pure (Node tests).

export const MAX_ZOOM = 5;

// Where a released swipe goes: 1 = next, -1 = previous, 0 = back. A quarter of the width, or a flick (px/ms) the same way.
export function settle(dx, vx, width) {
  if (Math.abs(dx) > width / 4 || Math.abs(vx) > 0.35 && Math.sign(vx) === Math.sign(dx) && Math.abs(dx) > 10) return dx < 0 ? 1 : -1;
  return 0;
}

// A zoomed picture's pan kept so its edges never come inside the frame (w, h: the frame; the picture fills it at scale 1).
export function clampPan(x, y, scale, w, h) {
  const mx = w * (scale - 1) / 2, my = h * (scale - 1) / 2;
  return [Math.max(-mx, Math.min(mx, x)), Math.max(-my, Math.min(my, y))];
}

let open = () => {}, remove = () => {}, shut = () => {};
// openViewer(items, index, { actions: [{ label, icon?, run(item) }] }): items are { src } (src: the full URL).
export const openViewer = (items, index, options) => open(items, index, options);
// The item with this path (or src) is gone (deleted): the viewer shows the next one, or closes when none is left.
export const viewerRemove = src => remove(src);
export const closeViewer = () => shut();

if (typeof document !== 'undefined') {
  const el = document.getElementById('viewer'), track = el.querySelector('.vtrack'), bar = el.querySelector('.viewer-bar');
  const slides = [...track.children].map(s => s.querySelector('img'));
  let items = [], at = 0, actions = [];
  let scale = 1, pan = [0, 0], dx = 0;
  const pts = new Map();
  let gesture = null, lastTap = 0, sliding = false;

  const width = () => el.clientWidth, height = () => track.clientHeight;
  const place = (animate = false) => {
    track.style.transition = animate ? 'transform .3s cubic-bezier(.2, .8, .2, 1)' : 'none';
    track.style.transform = `translate3d(${-width() + dx}px, 0, 0)`;
  };
  const zoom = (animate = false) => {
    const img = slides[1];
    img.style.transition = animate ? 'transform .22s ease' : 'none';
    img.style.transform = `translate3d(${pan[0]}px, ${pan[1]}px, 0) scale(${scale})`;
  };
  const resetZoom = () => { scale = 1; pan = [0, 0]; zoom(); };
  function draw() {
    for (let k = -1; k <= 1; k++) {
      const item = items[at + k], img = slides[k + 1];
      if (item) { if (img.getAttribute('src') !== item.src) img.src = item.src; img.hidden = false; }
      else { img.removeAttribute('src'); img.hidden = true; }
    }
    resetZoom();
    dx = 0;
    place();
    bar.replaceChildren(button('Close', null, close), ...actions.map(a => button(a.label, a.icon, () => a.run(items[at]))));
  }
  function button(label, icon, onclick) {
    const b = document.createElement('button');
    b.className = 'btn ghost tight';
    if (icon) b.innerHTML = `<svg class="ic sm"><use href="#i-${icon}"/></svg> `;
    b.append(label);
    b.addEventListener('click', onclick);
    return b;
  }
  open = (list, index, options = {}) => {
    if (!list.length) return;
    items = list;
    at = Math.max(0, Math.min(list.length - 1, index));
    actions = options.actions || [];
    el.hidden = false;
    draw();
  };
  const close = () => { el.hidden = true; items = []; };
  shut = close;
  remove = src => {
    const i = items.findIndex(x => x.path === src || x.src === src);
    if (i < 0) return;
    items = items.filter((_, j) => j !== i);
    if (!items.length) { close(); return; }
    if (at >= items.length) at = items.length - 1;
    draw();
  };

  // Slides to the next (1) or previous (-1) picture, or back (0), from where the finger left it.
  function go(dir) {
    if (dir && !items[at + dir]) dir = 0;
    sliding = true;
    dx = -dir * width();
    place(true);
    const done = () => { track.removeEventListener('transitionend', done); clearTimeout(t); sliding = false; at += dir; draw(); };
    const t = setTimeout(done, 400); // transitionend may not come (no movement, a hidden page)
    track.addEventListener('transitionend', done);
  }

  const mid = () => { const [a, b] = [...pts.values()]; return [(a.x + b.x) / 2, (a.y + b.y) / 2, Math.hypot(a.x - b.x, a.y - b.y)]; };
  const begin = () => {
    if (pts.size >= 2) { const [mx, my, d] = mid(); gesture = { kind: 'pinch', mx, my, d, scale, pan: [...pan] }; return; }
    const [p] = [...pts.values()];
    gesture = { kind: scale > 1 ? 'pan' : 'swipe', x: p.x, y: p.y, pan: [...pan], t: performance.now(), lastX: p.x, lastT: performance.now(), vx: 0, moved: false };
  };
  el.addEventListener('pointerdown', e => {
    if (e.target.closest('.viewer-bar') || sliding) return;
    el.setPointerCapture(e.pointerId);
    pts.set(e.pointerId, { x: e.clientX, y: e.clientY });
    begin();
  });
  el.addEventListener('pointermove', e => {
    if (!pts.has(e.pointerId) || !gesture) return;
    pts.set(e.pointerId, { x: e.clientX, y: e.clientY });
    if (gesture.kind === 'pinch' && pts.size >= 2) {
      const [mx, my, d] = mid();
      scale = Math.max(1, Math.min(MAX_ZOOM, gesture.scale * d / gesture.d));
      pan = clampPan(gesture.pan[0] + mx - gesture.mx, gesture.pan[1] + my - gesture.my, scale, width(), height());
      zoom();
      return;
    }
    const p = pts.get(e.pointerId), mx = p.x - gesture.x, my = p.y - gesture.y;
    if (Math.hypot(mx, my) > 8) gesture.moved = true;
    if (gesture.kind === 'pan') { pan = clampPan(gesture.pan[0] + mx, gesture.pan[1] + my, scale, width(), height()); zoom(); return; }
    const now = performance.now();
    if (now > gesture.lastT) { gesture.vx = (p.x - gesture.lastX) / (now - gesture.lastT); gesture.lastX = p.x; gesture.lastT = now; }
    dx = items[at + (mx < 0 ? 1 : -1)] ? mx : mx / 3; // no picture that way: it gives a little, then comes back
    place();
  });
  const end = e => {
    if (!pts.delete(e.pointerId) || !gesture) return;
    const g = gesture;
    if (pts.size) { begin(); return; } // one finger of a pinch lifted: the other pans or swipes on from here
    gesture = null;
    if (g.kind === 'pinch') { if (scale < 1.05) { scale = 1; pan = [0, 0]; zoom(true); } return; }
    if (!g.moved && performance.now() - g.t < 300) { // a tap; two close together zoom in, or back out
      const now = performance.now();
      if (now - lastTap < 300) {
        lastTap = 0;
        if (scale > 1) { scale = 1; pan = [0, 0]; }
        else { scale = 2.5; pan = clampPan((width() / 2 - g.x) * 1.5, (el.getBoundingClientRect().top + height() / 2 - g.y) * 1.5, scale, width(), height()); }
        zoom(true);
      } else lastTap = now;
      if (g.kind === 'swipe') { dx = 0; place(); }
      return;
    }
    if (g.kind === 'swipe') go(settle(dx, g.vx, width()));
  };
  el.addEventListener('pointerup', end);
  el.addEventListener('pointercancel', end);
  addEventListener('resize', () => { if (!el.hidden) { resetZoom(); dx = 0; place(); } });
  document.addEventListener('keydown', e => {
    if (el.hidden) return;
    if (e.key === 'ArrowRight') go(1);
    else if (e.key === 'ArrowLeft') go(-1);
    else if (e.key === 'Escape') close();
  });
}
