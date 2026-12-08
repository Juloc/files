// ViewPage.js: the viewer with script (decision 16). An image gets zoom, fit, 1:1, drag to move and the previous and next image of the folder; video and sound play in the browser's own player, a PDF in the browser's own reader
// (no library: CODE-02). Every file comes from the preview door, which sends only the fixed types with a strict policy. Plain module (CODE-06); no markup from text (SEC-05).
(() => {
  const root = document.getElementById('vw');
  if (!root || root.dataset.vw !== '1') return;
  const TEXTS = {};
  for (const a of root.attributes) if (a.name.startsWith('data-t-')) TEXTS[a.name.slice(7)] = a.value;
  const t = (key, ...args) => (TEXTS[key.replace(/[._]/g, '-')] ?? key).replace(/\{(\d)\}/g, (_, i) => String(args[i] ?? ''));
  const { place, back, icons } = root.dataset;
  let { path, name, kind, src, download } = root.dataset;
  const isRoot = root.dataset.root === '1';
  const SVG = 'http://www.w3.org/2000/svg';
  const collator = new Intl.Collator(document.documentElement.lang || 'en', { numeric: true, sensitivity: 'base' });

  const el = (tag, attrs, ...kids) => {
    const n = document.createElement(tag);
    for (const [k, v] of Object.entries(attrs || {})) {
      if (v === false || v == null) continue;
      if (k === 'text') n.textContent = v; else if (k === 'class') n.className = v; else if (k.startsWith('on')) n.addEventListener(k.slice(2), v); else n.setAttribute(k, v === true ? '' : v);
    }
    for (const kid of kids.flat()) if (kid != null && kid !== false) n.append(kid);
    return n;
  };
  const icon = (nm) => { const s = document.createElementNS(SVG, 'svg'); s.setAttribute('class', 'icon'); s.setAttribute('aria-hidden', 'true'); const u = document.createElementNS(SVG, 'use'); u.setAttribute('href', `${icons}#${nm}`); s.append(u); return s; };
  const btn = (nm, label, onclick) => el('button', { type: 'button', class: 'btn ghost icon-only', title: label, 'aria-label': label, onclick }, icon(nm));
  const extOf = (n) => { const i = n.lastIndexOf('.'); return i > 0 ? n.slice(i + 1).toLowerCase() : ''; };
  const IMAGE = new Set(['png', 'jpg', 'jpeg', 'gif', 'webp', 'avif']), MEDIA = new Set(['mp4', 'webm', 'mp3', 'ogg', 'wav', 'flac', 'm4a', 'pdf']);
  const group = (n) => (IMAGE.has(extOf(n)) ? 'image' : MEDIA.has(extOf(n)) ? 'media' : '');
  const previewUrl = (p) => `/api/files/preview?place=${encodeURIComponent(place)}&path=${encodeURIComponent(p)}`;
  const downloadUrl = (p) => `/api/files/download?place=${encodeURIComponent(place)}&path=${encodeURIComponent(p)}`;
  const parent = (p) => (p.lastIndexOf('/') <= 0 ? '/' : p.slice(0, p.lastIndexOf('/')));

  // ---------- the parts ----------
  const stage = el('div', { class: 'vw-stage', tabindex: '0' });
  const title = el('span', { class: 'vw-title' });
  const pos = el('span', { class: 'vw-pos' });
  const zoomLabel = el('span', { class: 'vw-zoom', 'aria-live': 'polite' });
  const bPrev = btn('left', t('files.vw.prev'), () => go(-1));
  const bNext = btn('right', t('files.vw.next'), () => go(1));
  const bIn = btn('plus', t('files.vw.zoom_in'), () => zoomBy(1.25));
  const bOut = btn('minus', t('files.vw.zoom_out'), () => zoomBy(0.8));
  const bFit = btn('arrows', t('files.vw.fit'), () => fit());
  const bActual = el('button', { type: 'button', class: 'btn ghost', title: t('files.vw.actual'), text: '1:1', onclick: () => actual() });
  const bDownload = el('a', { class: 'btn ghost icon-only', title: t('files.vw.download'), 'aria-label': t('files.vw.download') }, icon('download'));
  const bTab = el('a', { class: 'btn ghost icon-only', target: '_blank', rel: 'noopener', title: t('files.vw.open_tab'), 'aria-label': t('files.vw.open_tab') }, icon('external'));
  const zoomTools = el('div', { class: 'vw-zoomtools' }, bOut, zoomLabel, bIn, bFit, bActual);
  const bar = el('div', { class: 'vw-bar' }, el('a', { class: 'btn ghost icon-only', href: back, title: t('files.vw.back'), 'aria-label': t('files.vw.back') }, icon('left')),
    el('div', { class: 'vw-name' }, title, pos), el('div', { class: 'vw-tools' }, bPrev, bNext, zoomTools, bDownload, bTab));
  root.replaceChildren(el('div', { class: 'vw-view' }, bar, stage));
  root.classList.add('vw-on');

  // ---------- the neighbours: the files of the same kind in the folder, in the explorer's order ----------
  let siblings = [path];
  (async () => {
    try {
      const r = await fetch(`/api/files/list?place=${encodeURIComponent(place)}&path=${encodeURIComponent(parent(path))}`, { credentials: 'same-origin' });
      if (!r.ok) return;
      const d = await r.json();
      const mine = group(name);
      siblings = d.entries.filter((e) => !e.openable && group(e.name) === mine).sort((a, b) => collator.compare(a.name, b.name)).map((e) => e.path);
      paintPos();
    } catch { /* no neighbours: one file is shown */ }
  })();
  const index = () => siblings.indexOf(path);
  function paintPos() {
    const i = index();
    pos.textContent = siblings.length > 1 && i >= 0 ? t('files.vw.n_of', i + 1, siblings.length) : '';
    bPrev.hidden = bNext.hidden = siblings.length < 2 || isRoot;
  }
  function go(step) {
    const i = index();
    if (i < 0 || siblings.length < 2) return;
    path = siblings[(i + step + siblings.length) % siblings.length];
    name = path.slice(path.lastIndexOf('/') + 1);
    src = previewUrl(path); download = downloadUrl(path);
    history.replaceState(null, '', `/files/view?place=${encodeURIComponent(place)}&path=${encodeURIComponent(path)}`);
    show();
  }

  // ---------- an image: fit, zoom, move ----------
  let scale = 1, fitScale = 1, x = 0, y = 0, img = null, mode = 'fit';
  function apply() {
    if (!img) return;
    img.style.transform = `translate(${x}px, ${y}px) scale(${scale})`;
    zoomLabel.textContent = `${Math.round(scale * 100)}%`;
  }
  function fit() {
    if (!img || !img.naturalWidth) return;
    mode = 'fit';
    const w = stage.clientWidth, h = stage.clientHeight;
    fitScale = Math.min(w / img.naturalWidth, h / img.naturalHeight, 1);
    scale = fitScale; x = (w - img.naturalWidth * scale) / 2; y = (h - img.naturalHeight * scale) / 2;
    apply();
  }
  function actual() { zoomAt(1, stage.clientWidth / 2, stage.clientHeight / 2); mode = 'actual'; }
  function zoomAt(next, cx, cy) {
    if (!img) return;
    next = Math.max(0.05, Math.min(16, next));
    x = cx - ((cx - x) / scale) * next; y = cy - ((cy - y) / scale) * next; scale = next; mode = 'free';
    apply();
  }
  const zoomBy = (f) => zoomAt(scale * f, stage.clientWidth / 2, stage.clientHeight / 2);

  function showImage() {
    img = el('img', { class: 'vw-img', alt: name, draggable: 'false', src });
    img.addEventListener('load', () => fit());
    img.addEventListener('error', () => stage.replaceChildren(el('p', { class: 'vw-error', text: t('files.vw.broken') })));
    stage.replaceChildren(img);
    stage.addEventListener('wheel', onWheel, { passive: false });
  }
  function onWheel(ev) {
    if (!img) return;
    ev.preventDefault();
    const r = stage.getBoundingClientRect();
    zoomAt(scale * (ev.deltaY < 0 ? 1.15 : 1 / 1.15), ev.clientX - r.left, ev.clientY - r.top);
  }
  // dragging moves the picture; two fingers zoom
  const pointers = new Map();
  let pinch = 0;
  stage.addEventListener('pointerdown', (ev) => { if (!img) return; stage.setPointerCapture(ev.pointerId); pointers.set(ev.pointerId, [ev.clientX, ev.clientY]); pinch = 0; });
  stage.addEventListener('pointermove', (ev) => {
    if (!img || !pointers.has(ev.pointerId)) return;
    const [px, py] = pointers.get(ev.pointerId);
    pointers.set(ev.pointerId, [ev.clientX, ev.clientY]);
    if (pointers.size === 2) {
      const [a, b] = [...pointers.values()], d = Math.hypot(a[0] - b[0], a[1] - b[1]);
      if (pinch) { const r = stage.getBoundingClientRect(); zoomAt(scale * (d / pinch), (a[0] + b[0]) / 2 - r.left, (a[1] + b[1]) / 2 - r.top); }
      pinch = d;
    } else { x += ev.clientX - px; y += ev.clientY - py; apply(); }
  });
  for (const n of ['pointerup', 'pointercancel']) stage.addEventListener(n, (ev) => { pointers.delete(ev.pointerId); pinch = 0; });
  stage.addEventListener('dblclick', () => (mode === 'fit' ? actual() : fit()));
  addEventListener('resize', () => { if (mode === 'fit') fit(); });

  // ---------- the others: the browser's own player and reader ----------
  function show() {
    img = null;
    title.textContent = name;
    document.title = name;
    bDownload.href = download; bTab.href = src;
    zoomTools.hidden = group(name) !== 'image';
    paintPos();
    stage.removeEventListener('wheel', onWheel);
    const ext = extOf(name);
    if (IMAGE.has(ext)) showImage();
    else if (['mp4', 'webm'].includes(ext)) stage.replaceChildren(el('video', { class: 'vw-media', src, controls: true, preload: 'metadata', 'aria-label': t('files.vw.video_label') }));
    else if (['mp3', 'ogg', 'wav', 'flac', 'm4a'].includes(ext)) stage.replaceChildren(el('audio', { class: 'vw-audio', src, controls: true, preload: 'metadata', 'aria-label': t('files.vw.audio_label') }));
    else if (ext === 'pdf') stage.replaceChildren(el('iframe', { class: 'vw-pdf', src, title: name }), el('p', { class: 'vw-hint' }, el('a', { href: src, target: '_blank', rel: 'noopener', text: t('files.vw.no_pdf') })));
    else stage.replaceChildren(el('p', { class: 'vw-error', text: t('files.vw.broken') }));
  }

  document.addEventListener('keydown', (ev) => {
    if (ev.ctrlKey || ev.metaKey || ev.altKey) return;
    if (ev.key === 'ArrowLeft') go(-1);
    else if (ev.key === 'ArrowRight') go(1);
    else if (ev.key === '+' || ev.key === '=') zoomBy(1.25);
    else if (ev.key === '-') zoomBy(0.8);
    else if (ev.key === '0') fit();
    else if (ev.key === '1') actual();
    else if (ev.key === 'Escape') location.assign(back);
  });
  show();
})();
