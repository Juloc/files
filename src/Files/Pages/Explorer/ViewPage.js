// ViewPage.js: the viewer with script (decision 16). An image gets zoom, fit, 1:1, drag to move and the previous and next image of the folder (also by a swipe, decision 30); video and sound play in the browser's own player.
// The look is the owner's draft 3C (decision 88): a black stage; name, position and the viewer's tools stand in base's top bar; Share and Download are in base's pill on a computer and in the top bar on a phone, the rest behind base's "⋮";
// a swipe to the sides goes to the neighbour, a swipe up (or "Details") opens base's sheet with the facts and the links of the file. Sharing hands the file to the phone's share sheet, or makes a link (decision 30).
// A PDF (pdf.js: pages on canvases, zoom, page by page), a Word file (docx-preview, cleaned, shown in the page) and a spreadsheet or csv (read-excel-file, a table per sheet) are drawn by libraries of someone else (decision 23, base
// decision 420): copied into Vendor/, loaded here only when such a file is opened, nothing from another server. Every file comes from the preview door, which sends only the fixed types with a strict policy. Module (CODE-06); no markup from text (SEC-05).
import { LIMITS, zipStats, zipRefusal, parseCsv, decodeText, cutTable, colName, fmtCell, dropTag, keepAttr, cleanCss, cssLengthPx } from './ViewOffice.js';
import { bellRoom, gearLines, headBack, placeBar, setLines } from './BarKeys.js';

(() => {
  const root = document.getElementById('vw');
  if (!root || root.dataset.vw !== '1') return;
  const TEXTS = {};
  for (const a of root.attributes) if (a.name.startsWith('data-t-')) TEXTS[a.name.slice(7)] = a.value;
  const t = (key, ...args) => (TEXTS[key.replace(/[._]/g, '-')] ?? key).replace(/\{(\d)\}/g, (_, i) => String(args[i] ?? ''));
  const { place, back, icons } = root.dataset;
  const { path, name, src, download } = root.dataset;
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
  const IMAGE = new Set(['png', 'jpg', 'jpeg', 'gif', 'webp', 'avif']), MEDIA = new Set(['mp4', 'webm', 'mp3', 'ogg', 'wav', 'flac', 'm4a']), DOC = new Set(['pdf', 'docx', 'xlsx', 'csv']);
  const group = (n) => (IMAGE.has(extOf(n)) ? 'image' : MEDIA.has(extOf(n)) ? 'media' : DOC.has(extOf(n)) ? 'doc' : '');
  const previewUrl = (p) => `/api/files/preview?place=${encodeURIComponent(place)}&path=${encodeURIComponent(p)}`;
  const viewUrl = (p) => `/files/view?place=${encodeURIComponent(place)}&path=${encodeURIComponent(p)}`;
  const parent = (p) => (p.lastIndexOf('/') <= 0 ? '/' : p.slice(0, p.lastIndexOf('/')));

  // ---------- the parts (draft 3C): the stage with the file; name and tools in base's top bar; the actions in base's pill (a computer) and in the bar and its "⋮" (a phone); the details in base's sheet ----------
  const stage = el('div', { class: 'vw-stage', tabindex: '0' });
  const title = el('span', { class: 'rn' });
  const pos = el('span', { class: 'rm' });
  const zoomLabel = el('span', { class: 'rm', 'aria-live': 'polite' });
  // the neighbours are plain links: each file is a page of its own, and Back leads to the one before
  const link = (nm, label) => el('a', { class: 'btn ghost icon-only', title: label, 'aria-label': label, hidden: true }, icon(nm));
  const bPrev = link('left', t('files.vw.prev'));
  const bNext = link('right', t('files.vw.next'));
  const bIn = btn('plus', t('files.vw.zoom_in'), () => zoomBy(1.25));
  const bOut = btn('minus', t('files.vw.zoom_out'), () => zoomBy(0.8));
  const bFit = btn('arrows', t('files.vw.fit'), () => fit());
  const pageLabel = el('span', { class: 'rm', 'aria-live': 'polite' });
  const bPgUp = btn('up', t('files.vw.page_prev'), () => pageBy(-1));
  const bPgDown = btn('down', t('files.vw.page_next'), () => pageBy(1));
  const pageTools = el('div', { class: 'line' }, bPgUp, pageLabel, bPgDown);
  const bActual = el('button', { type: 'button', class: 'btn ghost', title: t('files.vw.actual'), text: '1:1', onclick: () => actual() });
  const zoomTools = el('div', { class: 'line' }, bOut, zoomLabel, bIn, bFit, bActual);
  // the whole screen for the stage alone (the owner, 22 Dec: the bar stays, full screen by a button); the arrows and the zoom go on there, Escape leaves it. Not offered where the browser or a window around the app does not allow it
  const full = () => (document.fullscreenElement ? document.exitFullscreen() : stage.requestFullscreen()).catch(() => {});
  const bFull = document.fullscreenEnabled ? el('button', { type: 'button', class: 'btn ghost', title: t('files.vw.full'), text: t('files.vw.full'), onclick: full }) : null;
  const wideTools = el('div', { class: 'line' }, bPrev, bNext, pageTools, zoomTools, bFull);
  // Share and Download: in base's pill (drawn from 900 px); on a phone the first lines of base's "⋮", so the file's name has at least half of the bar (the owner, 22 Dec)
  const dLabel = (ic, label) => [icon(ic), el('span', { class: 'act-label', text: label })];
  const dShare = el('button', { type: 'button', class: 'btn go top-act dock-act top-main', title: t('files.vw.share'), onclick: () => share() }, dLabel('share', t('files.vw.share')));
  const dDown = el('a', { class: 'btn ghost top-act dock-act', title: t('files.vw.download') }, dLabel('download', t('files.vw.download')));
  const dDetails = el('a', { class: 'btn ghost top-act dock-act', href: '#details', title: t('files.vw.details') }, dLabel('info', t('files.vw.details')));
  const hasRest = !isRoot;
  /** base's menu as a popover at its button (above it when there is no room below); a line closes it first. */
  function popMenu(id, button, lines) {
    const menu = el('div', { class: 'menu', id, popover: '', role: 'menu' }, lines.map(([ic, label, run, danger]) => el('button', { type: 'button', class: 'menu-item' + (danger ? ' danger' : ''), role: 'menuitem', onclick: () => { menu.hidePopover(); run(); } }, icon(ic), el('span', { class: 'grow', text: label }))));
    button.setAttribute('popovertarget', id); button.setAttribute('aria-haspopup', 'menu');
    menu.addEventListener('toggle', (ev) => {
      if (ev.newState !== 'open') return;
      const b = button.getBoundingClientRect(), w = menu.offsetWidth, h = menu.offsetHeight;
      menu.style.right = menu.style.bottom = 'auto';
      menu.style.left = `${Math.max(8, Math.min(b.right - w, innerWidth - w - 8))}px`;
      menu.style.top = `${b.bottom + 6 + h > innerHeight - 8 ? Math.max(8, b.top - 6 - h) : b.bottom + 6}px`;
    });
    return menu;
  }
  const openTab = () => window.open(src, '_blank', 'noopener');
  const dMore = btn('more', t('files.vw.more'), null);
  dMore.classList.add('page-more-btn');
  const moreMenu = popMenu('vw-more', dMore, [...(hasRest ? [['edit', t('files.vw.rename'), () => renameDialog()]] : []), ['copy', t('files.fx.copy_to'), () => carry('copy')], ...(hasRest ? [['arrows', t('files.fx.move_to'), () => carry('cut')]] : []), ['external', t('files.vw.open_tab'), openTab], ...(hasRest ? [['trash', t('files.vw.delete'), () => remove(), true]] : [])]);
  const dock = el('div', { class: 'action-bar float-bar action-pill actions-dock', role: 'region', 'aria-label': t('files.vw.more') }, el('div', { class: 'dock-acts' }, dShare, dDown, dDetails, dMore), moreMenu);
  // the hint under the file on a phone, which is also the way there without a swipe
  const pull = el('a', { class: 'vw-tab4', href: '#details' }, icon('up'), el('span', { text: t('files.vw.swipe_hint') }));
  const narrow = matchMedia('(max-width: 899px)');
  const toasts = el('div', { class: 'toasts', 'aria-live': 'polite' });
  root.replaceChildren(el('div', { class: 'vw-view' }, stage, pull), toasts);
  document.body.append(dock);
  root.classList.add('vw-on');

  // base's top bar: name and "n of m · folder" in the page's slot, the tools of a wide screen beside them, Share and Download of a phone
  const slot = document.getElementById('vw-slot')?.parentElement;
  if (slot) slot.append(el('div', { class: 'g' }, title, pos), wideTools);
  // base's page head is the heading of a computer (decision 89) and names the file; its copy in the bar is for a phone, and base's own bar title stays empty there
  // (decision 130: in base's menu frame that heading is the title of its first row)
  const rowTitle = document.querySelector('.shell:not(.topbar) > .shell-body > .shell-head > .shell-title');
  if (!rowTitle) document.querySelector('.shell-title')?.replaceChildren();
  const pageHead = document.querySelector('.shell-main .page-head'), heading = rowTitle ?? pageHead?.querySelector('.page-title'), desk = matchMedia('(min-width: 900px)');
  const barBack = document.querySelector('.shell-head.has-back > a.icon-only');      // the head brings its own way back on a computer: one arrow, not two
  const paintWidth = () => { wideTools.hidden = narrow.matches; pull.hidden = !narrow.matches; title.hidden = desk.matches && !!heading; if (pageHead) pageHead.hidden = !!rowTitle || !desk.matches; if (heading && barBack && !rowTitle) barBack.style.display = desk.matches ? 'none' : ''; };
  if (rowTitle) headBack(narrow);
  narrow.addEventListener('change', paintWidth);
  desk.addEventListener('change', paintWidth);
  paintWidth();
  // the stage fills the window under whatever base draws above it (bar, head) and over what it keeps free below (the pill): measured, so the page never scrolls
  const frame = root.closest('.fx-page');
  function fitFrame() {
    if (!frame?.parentElement) return;
    const above = frame.getBoundingClientRect().top + scrollY, below = parseFloat(getComputedStyle(frame.parentElement).paddingBottom) || 0;
    frame.style.setProperty('--vw-h', `calc(100dvh - ${Math.ceil(above + below)}px)`);
  }
  fitFrame();
  addEventListener('resize', fitFrame);

  // the phone's "⋮" is base's: the lines of this page stand in it
  const headLines = () => [
    { icon: 'share', label: t('files.vw.share'), run: () => share() },
    { icon: 'download', label: t('files.vw.download'), run: () => dDown.click() },
    ...(bFull ? [{ icon: 'monitor', label: t('files.vw.full'), run: full }] : []),
    '-',
    { icon: 'info', label: t('files.vw.details'), run: () => openDetails() },
    ...(hasRest ? [{ icon: 'edit', label: t('files.vw.rename'), run: () => renameDialog() }] : []),
    { icon: 'copy', label: t('files.fx.copy_to'), run: () => carry('copy') },
    ...(hasRest ? [{ icon: 'arrows', label: t('files.fx.move_to'), run: () => carry('cut') }] : []),
    { icon: 'external', label: t('files.vw.open_tab'), run: openTab },
    // the settings and the administration of base's bar, for which a phone has no room beside a file's name
    ...[bellRoom(title, narrow)].filter(Boolean),
    ...gearLines(narrow),
    ...(hasRest ? ['-', { icon: 'trash', label: t('files.vw.delete'), danger: true, run: () => remove() }] : []),
  ];
  placeBar();
  const fitName = () => setLines(headLines());
  fitName();
  narrow.addEventListener('change', fitName);

  /** "Copy to" and "Move to" of the file on the stage: the explorer's page that asks where to takes it. */
  function carry(mode) {
    const form = document.getElementById('vw-carry');
    form.elements.do.value = mode === 'cut' ? 'move' : 'copy';
    form.elements.p.value = path;
    form.submit();
  }

  // ---------- the neighbours: the files of the same kind in the folder, in the explorer's order ----------
  let siblings = [path];
  const facts = new Map();         // path -> { size, modified } of the files of the folder, for the Info dialog
  async function loadSiblings() {
    try {
      const r = await fetch(`/api/files/list?place=${encodeURIComponent(place)}&path=${encodeURIComponent(parent(path))}`, { credentials: 'same-origin' });
      if (!r.ok) return;
      const d = await r.json();
      for (const e of d.entries) facts.set(e.path, { size: e.size, modified: e.modified });
      // every file of the folder the viewer can show (pictures, video and sound, documents)
      siblings = d.entries.filter((e) => !e.openable && group(e.name) !== '').sort((a, b) => collator.compare(a.name, b.name)).map((e) => e.path);
      paintPos();
      paintDetails();
    } catch { /* no neighbours: one file is shown */ }
  }
  loadSiblings();
  const index = () => siblings.indexOf(path);
  /** The name of the folder, or of an own place at its top. */
  const folderName = () => (parent(path) === '/' ? (place === 'mine' || place === 'shared' ? t('files.vw.place_' + place) : '') : parent(path).slice(parent(path).lastIndexOf('/') + 1));
  function paintPos() {
    const i = index();
    pos.textContent = [siblings.length > 1 && i >= 0 ? t('files.vw.n_of', i + 1, siblings.length) : '', folderName()].filter(Boolean).join(' · ');
    bPrev.hidden = bNext.hidden = i < 0 || siblings.length < 2 || isRoot;
    if (bPrev.hidden) return;
    bPrev.href = viewUrl(siblings[(i - 1 + siblings.length) % siblings.length]);
    bNext.href = viewUrl(siblings[(i + 1) % siblings.length]);
  }
  /** A swipe or an arrow key presses the link. */
  const go = (step) => { const a = step < 0 ? bPrev : bNext; if (!a.hidden && a.href) a.click(); };

  // every picture the viewer shows is noted as opened for the start page's "recent" (F23); a missing note changes nothing
  function noteOpened() {
    if (isRoot) return;
    fetch('/api/files/opened', { method: 'POST', credentials: 'same-origin', headers: { 'X-Base': '1', 'Content-Type': 'application/json' }, body: JSON.stringify({ place, path }) }).catch(() => {});
  }

  // ---------- an image: fit, zoom, move ----------
  let scale = 1, fitScale = 1, x = 0, y = 0, img = null, mode = 'fit';
  function apply() {
    if (!img) return;
    img.style.transform = `translate(${x}px, ${y}px) scale(${scale})`;
    zoomLabel.textContent = `${Math.round(scale * 100)}%`;
  }
  function fit() {
    if (doc) return doc.fit();
    if (!img || !img.naturalWidth) return;
    mode = 'fit';
    const w = stage.clientWidth, h = stage.clientHeight;
    fitScale = Math.min(w / img.naturalWidth, h / img.naturalHeight, 1);
    scale = fitScale; x = (w - img.naturalWidth * scale) / 2; y = (h - img.naturalHeight * scale) / 2;
    apply();
  }
  function actual() { if (doc) return; zoomAt(1, stage.clientWidth / 2, stage.clientHeight / 2); mode = 'actual'; }
  function zoomAt(next, cx, cy) {
    if (!img) return;
    next = Math.max(0.05, Math.min(16, next));
    x = cx - ((cx - x) / scale) * next; y = cy - ((cy - y) / scale) * next; scale = next; mode = 'free';
    apply();
  }
  const zoomBy = (f) => (doc ? doc.zoomBy(f) : zoomAt(scale * f, stage.clientWidth / 2, stage.clientHeight / 2));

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
    } else if (ev.pointerType !== 'touch' || scale > fitScale * 1.001) { x += ev.clientX - px; y += ev.clientY - py; apply(); }
  });
  for (const n of ['pointerup', 'pointercancel']) stage.addEventListener(n, (ev) => { pointers.delete(ev.pointerId); pinch = 0; });
  stage.addEventListener('dblclick', () => (mode === 'fit' ? actual() : fit()));
  // the stage itself is watched: full screen, a turned phone and the details change its size without the window's, or after it
  new ResizeObserver(() => { if (!doc && mode === 'fit') fit(); }).observe(stage);

  // ---------- the libraries of someone else (Vendor/, decision 23): each is loaded when the first file that needs it is opened ----------
  const LIBS = JSON.parse(root.dataset.libs || '{}');       // every file has an address of its own, so the server names them (decision 113)
  const libs = {};
  const lib = (key, load) => (libs[key] ||= load().catch((e) => { delete libs[key]; throw e; }));
  const loadScript = (p) => new Promise((ok, bad) => { const s = document.createElement('script'); s.src = LIBS[p]; s.onload = ok; s.onerror = bad; document.head.append(s); });
  // pdf.js and read-excel-file are ES modules; docx-preview (needs the global JSZip) and jszip are plain scripts that set a global
  const loadPdfjs = () => lib('pdf', async () => { const m = await import(LIBS.pdf); m.GlobalWorkerOptions.workerSrc = LIBS.pdfWorker; return m; });
  const loadDocx = () => lib('docx', async () => { await loadScript('zip'); await loadScript('docx'); return globalThis.docx; });
  const loadXlsx = () => lib('xlsx', async () => (await import(LIBS.xlsx)).readXlsx);

  // ---------- documents: what is shown now, and how it is let go ----------
  let seq = 0, ctl = null, cleanup = () => {}, doc = null;      // doc: { zoomBy(f), fit() } of the PDF or Word file on the stage, else null
  function release() { seq++; if (ctl) ctl.abort(); ctl = null; cleanup(); cleanup = () => {}; doc = null; pageBy = () => {}; }
  let pageBy = () => {};
  const fail = (key) => Object.assign(new Error(key), { key });
  const clamp = (z) => Math.min(16, Math.max(0.05, z));
  const stepZoom = (z, f) => clamp(Math.round(z * f * 1000) / 1000);
  const message = (text) => stage.replaceChildren(el('p', { class: 'vw-error', text }));
  const black = () => (root.classList.contains('vw-dark') ? ' vw-black' : '');
  const scroller = (cls) => { stage.className = `vw-stage vw-scroll ${cls}${black()}`; };

  async function fetchBytes(url, signal) {
    let r;
    try { r = await fetch(url, { credentials: 'same-origin', signal }); } catch (e) { if (e && e.name === 'AbortError') throw e; throw fail('files.vw.broken'); }
    if (!r.ok) throw fail('files.vw.broken');
    return new Uint8Array(await r.arrayBuffer());
  }

  // ---------- a PDF: pdf.js draws each page on a canvas of this page when it comes into view (no eval, no wasm, no scripting layer) ----------
  async function showPdf(bytes, stale) {
    const lib = await loadPdfjs();
    // isEvalSupported off (no code from the file), no wasm (the policy has none: pdf.js takes the small JS fallbacks), system fonts instead of font files
    const task = lib.getDocument({ data: bytes, isEvalSupported: false, useWasm: false, wasmUrl: new URL(LIBS.decoders, location.href).href, useSystemFonts: true, verbosity: 0 });
    cleanup = () => { task.destroy().catch(() => {}); };
    let pdf;
    try { pdf = await task.promise; } catch (e) { throw fail(e && e.name === 'PasswordException' ? 'files.vw.pdf_password' : 'files.vw.pdf_failed'); }
    if (stale()) return;
    const first = await pdf.getPage(1);
    const base = first.getViewport({ scale: 1 });
    const sizes = [{ w: base.width, h: base.height }];
    let zoom = 1, pageNo = 1, timer = 0;
    const holder = el('div', { class: 'vw-pages' });
    const pages = [];
    const cssWidth = () => Math.max(120, Math.min(stage.clientWidth - 24, 1100) * zoom);      // at "fit" a page is at most as wide as it reads well on a very wide screen
    const sizeOf = (i) => sizes[i] || sizes[0];
    const layout = () => {
      const w = cssWidth();
      pages.forEach((p, i) => { const s = sizeOf(i); p.el.style.width = `${Math.round(w)}px`; p.el.style.height = `${Math.round((w * s.h) / s.w)}px`; });
    };
    async function draw(p, i) {
      if (p.task || p.done === cssWidth()) return;
      const w = cssWidth(), gen = p.gen;
      try {
        const page = await pdf.getPage(i + 1);
        const v1 = page.getViewport({ scale: 1 });
        sizes[i] = { w: v1.width, h: v1.height };
        layout();
        let ratio = Math.max(1, Math.min(devicePixelRatio || 1, 3));
        const area = w * w * (v1.height / v1.width);
        if (area * ratio * ratio > 16e6) ratio = Math.max(1, Math.sqrt(16e6 / area));            // a canvas has at most 16 megapixels
        const vp = page.getViewport({ scale: (w / v1.width) * ratio });
        const canvas = document.createElement('canvas');
        canvas.width = Math.floor(vp.width); canvas.height = Math.floor(vp.height);
        canvas.className = 'vw-canvas';
        p.task = page.render({ canvas, viewport: vp });
        await p.task.promise;
        if (stale() || gen !== p.gen) return;
        p.el.replaceChildren(canvas); p.done = w;
      } catch (e) { if (!(e && e.name === 'RenderingCancelledException')) p.el.classList.add('vw-bad'); }
      finally { if (gen === p.gen) p.task = null; }
    }
    // let a page go (out of sight or a new width): stop drawing, free the canvas
    const drop = (p) => { p.gen++; if (p.task) p.task.cancel(); p.task = null; p.el.replaceChildren(); p.done = 0; };
    const io = new IntersectionObserver((list) => { for (const e of list) { const p = pages[e.target.dataset.i]; if (e.isIntersecting) draw(p, +e.target.dataset.i); else if (p.done) drop(p); } }, { root: stage, rootMargin: '150% 0px' });
    for (let i = 0; i < pdf.numPages; i++) {
      const pe = el('div', { class: 'vw-page', 'data-i': String(i), role: 'img', 'aria-label': t('files.vw.page', i + 1, pdf.numPages) });
      pages.push({ el: pe, task: null, done: 0, gen: 0 }); holder.append(pe);
    }
    const paint = () => { pageLabel.textContent = t('files.vw.page', pageNo, pdf.numPages); zoomLabel.textContent = `${Math.round(zoom * 100)}%`; };
    // a new width: size every page again, let drawn ones go; the observer draws the visible ones again at once (observe reports every page)
    const relayout = () => { layout(); for (const p of pages) if (p.done && p.done !== cssWidth()) drop(p); io.disconnect(); for (const p of pages) io.observe(p.el); paint(); };
    const setZoom = (k) => { zoom = clamp(k); relayout(); };
    pageBy = (d) => { const p = pages[Math.min(pdf.numPages, Math.max(1, pageNo + d)) - 1]; stage.scrollTop = p.el.offsetTop - 8; };
    doc = { zoomBy: (f) => setZoom(stepZoom(zoom, f)), fit: () => setZoom(1) };
    scroller('vw-pdfview');
    stage.replaceChildren(holder);
    layout(); paint();
    pages.forEach((p) => io.observe(p.el));
    const onScroll = () => {
      let n = 0;
      for (let i = 0; i < pages.length; i++) if (pages[i].el.offsetTop <= stage.scrollTop + stage.clientHeight / 3) n = i;
      if (n + 1 !== pageNo) { pageNo = n + 1; paint(); }
    };
    stage.addEventListener('scroll', onScroll, { passive: true });
    const ro = new ResizeObserver(() => { clearTimeout(timer); timer = setTimeout(relayout, 150); });
    ro.observe(stage);
    const wheel = (e) => { if (e.ctrlKey) { e.preventDefault(); setZoom(stepZoom(zoom, e.deltaY < 0 ? 1.25 : 0.8)); } };
    stage.addEventListener('wheel', wheel, { passive: false });
    const prev = cleanup;
    cleanup = () => { clearTimeout(timer); ro.disconnect(); io.disconnect(); stage.removeEventListener('scroll', onScroll); stage.removeEventListener('wheel', wheel); for (const p of pages) if (p.task) p.task.cancel(); holder.replaceChildren(); prev(); };
  }

  // ---------- a Word file: docx-preview builds the pages with DOM calls into a detached element; the tree is cleaned (ViewOffice.js: no script, no event, no address but an image of the file) and put into the page,
  // inside a box that holds its own layout (contain: paint). The styles of the file come as ONE style element with this page's nonce, and only rules of the file's own class (.docx...) are kept. Links are no links (the target is a hint).
  function sanitize(root) {
    for (const e of [...root.querySelectorAll('*')]) {
      if (!root.contains(e)) continue;                                    // it was inside an element already removed
      const tag = e.localName.toLowerCase();
      if (dropTag(tag)) { e.remove(); continue; }
      if (tag === 'style') e.textContent = cleanCss(e.textContent);
      if (tag === 'a') { const href = e.getAttribute('href') || ''; if (/^(https?:|mailto:)/i.test(href)) e.setAttribute('title', href.slice(0, 300)); }
      for (const a of [...e.attributes]) if (!keepAttr(a.name, a.value)) e.removeAttribute(a.name);
    }
  }
  async function showWord(bytes, stale) {
    const docx = await loadDocx();
    const bad = zipRefusal(zipStats(bytes), 'word');
    if (bad) throw fail(bad === 'unpacked' ? 'files.vw.unpacked' : 'files.vw.zip_invalid');
    if (stale()) return;
    const body = el('div'), styles = el('div');          // never in the document
    try { await docx.renderAsync(bytes, body, styles, { className: 'docx', inWrapper: true, ignoreFonts: true, useBase64URL: true, renderAltChunks: false, renderComments: false, renderChanges: false, breakPages: true, ignoreLastRenderedPageBreak: true }); }
    catch { throw fail('files.vw.docx_failed'); }
    if (stale()) return;
    sanitize(body); sanitize(styles);
    const sheet = el('style');
    sheet.nonce = document.querySelector('meta[name="style-nonce"]')?.content || '';
    sheet.textContent = cleanCss([...styles.querySelectorAll('style')].map((x) => x.textContent).join('\n'));
    document.head.append(sheet);
    for (let i = sheet.sheet.cssRules.length - 1; i >= 0; i--) {
      const r = sheet.sheet.cssRules[i];
      if (!(r instanceof CSSStyleRule) || !r.selectorText.split(',').every((x) => x.trim().startsWith('.docx'))) sheet.sheet.deleteRule(i);
    }
    const wrapper = body.querySelector('.docx-wrapper');
    const pageW = cssLengthPx(body.querySelector('section')?.style.width);
    let k = 1, fitted = true;
    const apply = () => { if (wrapper) wrapper.style.zoom = String(k); zoomLabel.textContent = `${Math.round(k * 100)}%`; };
    const fitWidth = () => Math.min(1, Math.max(0.1, (stage.clientWidth - 16) / (pageW + 60)));
    doc = { zoomBy: (f) => { k = stepZoom(fitted ? fitWidth() : k, f); fitted = false; apply(); }, fit: () => { fitted = true; k = fitWidth(); apply(); } };
    scroller('vw-word');
    stage.replaceChildren(...body.childNodes);
    doc.fit();
    const ro = new ResizeObserver(() => { if (fitted) doc.fit(); });
    ro.observe(stage);
    cleanup = () => { ro.disconnect(); sheet.remove(); };
  }

  // ---------- Excel and csv: only values (a formula shows its result), a tab per sheet, at most LIMITS.rows rows and LIMITS.cols columns, every cell through textContent ----------
  async function showSheet(bytes, isCsv, stale) {
    let sheets;
    if (isCsv) {
      const r = parseCsv(decodeText(bytes));
      sheets = [{ name: '', rows: r.rows, totalRows: r.totalRows, totalCols: r.totalCols, cut: r.totalRows > r.rows.length || r.totalCols > LIMITS.cols }];
    } else {
      const read = await loadXlsx();
      const bad = zipRefusal(zipStats(bytes), 'sheet');
      if (bad) throw fail(bad === 'unpacked' ? 'files.vw.unpacked' : 'files.vw.zip_invalid');
      let out;
      try { out = await read(bytes); } catch { throw fail('files.vw.xlsx_failed'); }
      sheets = (Array.isArray(out) ? out : []).map((s) => ({ name: String(s.sheet || ''), ...cutTable(s.data) }));
    }
    if (!sheets.length) throw fail('files.vw.xlsx_failed');
    if (stale()) return;
    const lang = document.documentElement.lang || 'en';
    let drawn = 0, current = -1;
    const tabs = el('div', { class: 'chips swipe', role: 'tablist', 'aria-label': t('files.vw.sheets') });
    const tabEls = sheets.map((s, i) => el('button', { type: 'button', class: 'chip', role: 'tab', 'aria-selected': 'false', 'aria-pressed': 'false', title: s.name, onclick: () => select(i) }, s.name || '1'));
    tabs.append(...tabEls);
    const info = el('p', { class: 'vw-note', role: 'status' });
    const wrap = el('div', { class: 'vw-tablewrap' });
    scroller('vw-sheet');
    stage.replaceChildren(...(sheets.length > 1 ? [el('div', { class: 'vw-note' }, tabs)] : []), info, wrap);
    function select(i) {
      if (i === current) return;
      current = i; const my = ++drawn, sh = sheets[i];
      tabEls.forEach((e, j) => { e.setAttribute('aria-selected', String(j === i)); e.setAttribute('aria-pressed', String(j === i)); });
      const cols = Math.min(sh.totalCols, LIMITS.cols);
      info.textContent = sh.cut ? t('files.vw.sheet_cut', sh.rows.length, sh.totalRows, cols, sh.totalCols) : t('files.vw.sheet_info', sh.totalRows, sh.totalCols);
      wrap.scrollTo(0, 0);
      if (!sh.totalRows || !cols) { wrap.replaceChildren(el('p', { class: 'vw-error', text: t('files.vw.sheet_empty') })); return; }
      const head = el('tr', {}, el('th', { class: 'vw-corner', scope: 'col' }));
      for (let c = 0; c < cols; c++) head.append(el('th', { scope: 'col', text: colName(c) }));
      const tbody = el('tbody');
      wrap.replaceChildren(el('table', { class: 'vw-table', 'aria-label': sh.name || name }, el('thead', {}, head), tbody));
      let at = 0;
      const chunk = () => {                                                   // 300 rows per frame: a full table (5000 x 50) does not block the page
        if (my !== drawn || stale()) return;
        for (const end = Math.min(sh.rows.length, at + 300); at < end; at++) {
          const tr = el('tr', {}, el('th', { scope: 'row', class: 'vw-rowno', text: String(at + 1) }));
          const row = sh.rows[at];
          for (let c = 0; c < cols; c++) { const v = row[c], text = fmtCell(v, lang); tr.append(el('td', { class: typeof v === 'number' ? 'num' : '', title: text.length > 40 ? text : undefined, text })); }
          tbody.append(tr);
        }
        if (at < sh.rows.length) requestAnimationFrame(chunk);
      };
      chunk();
    }
    select(0);
    cleanup = () => { drawn++; };
  }

  async function showDocument(ext) {
    const my = seq, stale = () => my !== seq;
    stage.className = 'vw-stage' + black();
    message(t('files.vw.loading'));
    ctl = new AbortController();
    try {
      const bytes = await fetchBytes(src, ctl.signal);
      if (stale()) return;
      if (ext === 'pdf') await showPdf(bytes, stale);
      else if (ext === 'docx') await showWord(bytes, stale);
      else await showSheet(bytes, ext === 'csv', stale);
      if (!stale()) stage.focus({ preventScroll: true });
    } catch (e) {
      if (stale() || (e && e.name === 'AbortError')) return;
      stage.className = 'vw-stage' + black();
      message(t(e && e.key ? e.key : 'files.vw.broken'));
    }
  }

  // ---------- the others: the browser's own player ----------
  function show() {
    release();
    img = null;
    title.textContent = name; title.title = name; fitName();
    if (heading) heading.textContent = heading.title = name;
    document.title = name;
    dDown.href = download;
    const g = group(name);
    zoomTools.hidden = g === 'media' || g === '' || ['xlsx', 'csv'].includes(extOf(name));
    bActual.hidden = g !== 'image';
    pageTools.hidden = extOf(name) !== 'pdf';
    paintPos();
    stage.removeEventListener('wheel', onWheel);
    // the stage is black in both themes (draft 3C); a table keeps its light room, its cells are written for it
    const dark = IMAGE.has(extOf(name)) || MEDIA.has(extOf(name)) || ['pdf', 'docx'].includes(extOf(name));
    stage.className = dark ? 'vw-stage vw-black' : 'vw-stage';
    root.classList.toggle('vw-dark', dark);
    zoomLabel.textContent = '';
    const ext = extOf(name);
    if (IMAGE.has(ext)) { noteOpened(); showImage(); }
    // base's player (MediaPlayer's markup; its classes), the browser's own controls; "vw-media" holds a tall video inside the stage, which base's class does not
    else if (['mp4', 'webm'].includes(ext)) stage.replaceChildren(el('video', { class: 'media-video vw-media', src, controls: true, playsinline: true, preload: 'metadata', 'aria-label': t('files.vw.video_label') }));
    else if (MEDIA.has(ext)) stage.replaceChildren(el('audio', { class: 'media-audio', src, controls: true, preload: 'metadata', 'aria-label': t('files.vw.audio_label') }));
    else if (DOC.has(ext)) showDocument(ext);
    else stage.replaceChildren(el('p', { class: 'vw-error', text: t('files.vw.broken') }));
    paintDetails();
  }

  // ---------- a swipe with one finger: left for the next file, right for the previous, up for the details; not while zoomed in or when the finger moves something that scrolls ----------
  const swipe = { x: 0, y: 0, at: 0, live: false };
  const scrollsSideways = (n) => { for (; n && n !== stage.parentNode; n = n.parentNode) { if (n.nodeType === 1 && n.scrollWidth > n.clientWidth + 1 && /auto|scroll/.test(getComputedStyle(n).overflowX)) return true; } return false; };
  const zoomedIn = () => (img ? scale > fitScale * 1.02 : false);
  stage.addEventListener('touchstart', (ev) => {
    // the lowest part of a video holds the player's controls, which keep the finger
    const video = ev.target.closest('video');
    swipe.live = ev.touches.length === 1 && !zoomedIn() && !ev.target.closest('audio, input, button, a') && !(video && ev.touches[0].clientY > video.getBoundingClientRect().bottom - 64) && !scrollsSideways(ev.target);
    if (swipe.live) { swipe.x = ev.touches[0].clientX; swipe.y = ev.touches[0].clientY; swipe.at = Date.now(); }
  }, { passive: true });
  stage.addEventListener('touchmove', (ev) => { if (ev.touches.length > 1) swipe.live = false; }, { passive: true });
  stage.addEventListener('touchcancel', () => { swipe.live = false; }, { passive: true });
  stage.addEventListener('touchend', (ev) => {
    if (!swipe.live || ev.touches.length) return;
    swipe.live = false;
    const c = ev.changedTouches[0], dx = c.clientX - swipe.x, dy = c.clientY - swipe.y;
    if (Date.now() - swipe.at >= 800) return;
    if (Math.abs(dx) >= 50 && Math.abs(dx) > Math.abs(dy) * 1.5) go(dx < 0 ? 1 : -1);
    else if (dy <= -60 && -dy > Math.abs(dx) * 1.5 && !stage.classList.contains('vw-scroll')) openDetails();      // a document scrolls up and down: its details open by "Details"
  }, { passive: true });

  // ---------- small things: a note at the bottom, the doors ----------
  /** base's note; an action is its text link. */
  function toast(text, kind = '', ms = 4500, action = null) {
    const n = el('div', { class: `toast ${kind}`.trim(), role: kind === 'danger' ? 'alert' : 'status' }, el('span', { class: 'toast-text', text }),
      action ? el('button', { type: 'button', class: 'btn toast-action', text: action.label, onclick: () => { n.remove(); action.run(); } }) : null);
    toasts.append(n);
    if (ms) setTimeout(() => n.remove(), ms);
    return n;
  }
  const errText = (e) => TEXTS['err-' + String(e.code || 'files.failed').replace(/[._]/g, '-')] ?? TEXTS['err-files-failed'] ?? e.code;
  async function api(door, body, method = 'POST') {
    let r;
    try { r = await fetch(door, { method, credentials: 'same-origin', headers: body === undefined ? { 'X-Base': '1' } : { 'X-Base': '1', 'Content-Type': 'application/json' }, body: body === undefined ? undefined : JSON.stringify(body) }); } catch { throw { code: 'files.connection_lost' }; }
    let data = null;
    try { data = await r.json(); } catch { /* an answer without JSON body */ }
    if (!r.ok) {
      const code = data?.error ?? 'files.failed';
      throw { code, status: r.status };
    }
    return data;
  }

  // ---------- details, rename, delete (decisions 54 and 88) ----------
  const hasBin = place === 'mine' || place === 'shared';          // the own places have a recycle bin, a machine has none
  const lang = document.documentElement.lang || 'en';
  const fmtBytes = (n) => { if (n < 0) return ''; if (n < 1000) return `${n} B`; const u = ['kB', 'MB', 'GB', 'TB']; let v = n / 1000, i = 0; while (v >= 1000 && i < u.length - 1) { v /= 1000; i++; } return `${v.toLocaleString(lang, { maximumFractionDigits: v < 10 ? 1 : 0 })} ${u[i]}`; };
  const fmtDate = (iso) => { const d = new Date(iso); return isNaN(d) || d.getFullYear() < 1980 ? '' : new Intl.DateTimeFormat(lang, { dateStyle: 'medium', timeStyle: 'short' }).format(d); };
  /** base's dialog (a sheet on a phone): title and close, body, the buttons at the foot. */
  function modal(titleText, body, actions) {
    const dlg = el('dialog', { class: 'sheet blocking size-s', 'aria-labelledby': 'vw-dlg-title' });
    const x = btn('x', t('files.vw.close'), () => dlg.close());
    dlg.append(el('div', { class: 'sheet-head' }, el('h2', { class: 'sheet-title', id: 'vw-dlg-title', text: titleText }), x), el('div', { class: 'sheet-body stack' }, body),
      el('div', { class: 'sheet-foot' }, el('div', { class: 'sheet-foot-end' }, actions(dlg))));
    dlg.addEventListener('close', () => dlg.remove());
    dlg.addEventListener('click', (ev) => { if (ev.target === dlg) dlg.close(); });
    root.append(dlg); dlg.showModal();
    return dlg;
  }
  const closeBtn = (dlg) => el('button', { type: 'button', class: 'btn', text: t('files.vw.close'), onclick: () => dlg.close() });

  // ---------- the details of the file, in base's sheet the server wrote: its facts and the links to it ----------
  const sheetBody = document.getElementById('vw-details');
  const linkBox = el('section', { class: 'stack' });
  function openDetails() { (narrow.matches ? pull : dDetails).click(); }
  function paintDetails() {
    if (!sheetBody) return;
    const f = facts.get(path);
    // Drive's "Shared with me" has a fixed name in a path (DriveShared.cs)
    const folders = parent(path).split('/').filter(Boolean).map((p, i) => (i === 0 && place === 'drive' && p === '~shared-with-me' ? t('files.drive.shared_with_me') : p));
    const where = [hasBin ? t('files.vw.place_' + place) : place, ...folders].join(' › ');
    const rows = [[t('files.vw.f_name'), name], [t('files.vw.f_type'), extOf(name).toUpperCase()], [t('files.vw.f_size'), f ? (f.size < 1024 ? fmtBytes(f.size) : `${fmtBytes(f.size)} (${f.size.toLocaleString(lang)} B)`) : ''],
      [t('files.vw.f_modified'), f ? fmtDate(f.modified) : ''], [t('files.vw.f_dims'), img && img.naturalWidth ? `${img.naturalWidth} × ${img.naturalHeight}` : ''], [t('files.vw.f_place'), where]].filter((r) => r[1]);
    linkBox.replaceChildren();
    sheetBody.replaceChildren(el('div', { class: 'block vals' }, rows.map(([a, b]) => el('div', { class: 'kv' }, el('span', { class: 'k', text: a }), el('span', { class: 'v', text: b })))), linkBox);
    if (location.hash === '#details') loadLinks();
  }
  const linkUrlOf = (id) => { try { return JSON.parse(sessionStorage.getItem('files.linkurls') || '{}')[id] || ''; } catch { return ''; } };
  const dayFmt = new Intl.DateTimeFormat(lang, { day: 'numeric', month: 'numeric' });
  /** The live links of this file (the links door belongs to the own places), each with its "⋮": copy where this tab still knows the address, and end. */
  async function loadLinks() {
    if (!hasBin || isRoot) return;
    const want = path;
    let list;
    try { list = (await api(`/api/files/links?place=${encodeURIComponent(place)}`, undefined, 'GET')).filter((l) => l.path === want); } catch { return; }
    if (want !== path) return;
    const rows = list.map((l, i) => {
      const href = linkUrlOf(l.id), more = btn('more', t('files.vw.more'), null);
      const menu = popMenu(`vw-link-${i}`, more, [...(href ? [['copy', t('files.vw.share_copy'), () => navigator.clipboard.writeText(href).then(() => toast(t('files.vw.share_copied')), () => toast(href, '', 8000))]] : []),
        ['x', t('files.fx.links_end'), async () => { try { await api(`/api/files/links/${encodeURIComponent(l.id)}`, undefined, 'DELETE'); toast(t('files.fx.links_ended', 1)); } catch (e) { toast(errText(e), 'danger', 7000); } loadLinks(); }, true]]);
      return el('li', {}, el('div', { class: 'row' }, el('span', { class: 'ico' }, icon('globe')), el('div', { class: 'g' }, el('span', { class: 'rn', text: t('files.fx.links_until', dayFmt.format(new Date(l.expires))) }),
        el('span', { class: 'rm', text: l.downloads ? t('files.fx.links_dl_n', l.downloads) : t('files.fx.links_dl_none') })), el('div', { class: 'row-end' }, more, menu)));
    });
    linkBox.replaceChildren(el('h3', { class: 'ct', text: t('files.fx.nav_links') }), rows.length ? el('ul', { class: 'list' }, rows) : el('p', { class: 'rm', text: t('files.vw.no_links') }));
  }
  addEventListener('hashchange', () => { if (location.hash === '#details') paintDetails(); });
  /** After a change the page of the file is loaded anew; what is to be said there ("renamed", "Undo") is left for it. */
  function leaveFor(url, note) {
    try { sessionStorage.setItem(note.ids ? 'files.undo' : 'files.note', JSON.stringify({ ...note, at: Date.now() })); } catch { /* the change is made all the same */ }
    location.replace(url);
  }
  async function renameTo(newName) {
    await api('/api/files/rename', { place, path, name: newName, overwrite: false });
    leaveFor(viewUrl(parent(path) === '/' ? '/' + newName : parent(path) + '/' + newName), { key: 'files.renamed' });
  }
  function renameDialog() {
    const input = el('input', { class: 'input', id: 'vw-new-name', type: 'text', value: name, autocomplete: 'off', spellcheck: 'false', maxlength: '255' });
    const msg = el('p', { class: 'line-error', role: 'alert', hidden: true });
    const form = el('form', { method: 'dialog', class: 'stack' }, el('div', { class: 'field' }, el('label', { for: 'vw-new-name', text: t('files.vw.f_name') }), input), msg);
    const dlg = modal(t('files.vw.rename'), form, (d) => [closeBtn(d), el('button', { type: 'submit', class: 'btn go', text: t('files.vw.rename'), onclick: () => form.requestSubmit() })]);
    form.addEventListener('submit', async (ev) => {
      ev.preventDefault();
      const v = input.value.trim();
      if (!v) { msg.textContent = t('files.vw.name_required'); msg.hidden = false; return; }
      if (v === name) { dlg.close(); return; }
      try { await renameTo(v); dlg.close(); } catch (e) { msg.textContent = errText(e); msg.hidden = false; }
    });
    input.focus();
    const dot = name.lastIndexOf('.');
    input.setSelectionRange(0, dot > 0 ? dot : name.length);
  }
  const delDoor = (permanent) => api('/api/files/delete', permanent ? { place, paths: [path], recursive: false, permanent: true } : { place, paths: [path], recursive: false });
  /** Delete: into the recycle bin at once (a machine asks first), the viewer goes on to the next file, and the note offers "Undo" for exactly this item; the last file goes back to the folder, which shows the note. */
  async function remove() {
    if (!hasBin && !await confirmAsk(t('files.vw.delete_ask', name))) return;
    const idx = index();
    let d;
    try {
      try { d = await delDoor(false); } catch (e) {
        if (e.code !== 'files.trash_other_disk') throw e;
        if (!await confirmAsk(errText(e), t('files.vw.delete_forever'))) return;
        d = await delDoor(true);
      }
    } catch (e) { toast(errText(e), 'danger', 7000); return; }
    const ids = d.trash ?? [];
    const rest = siblings.filter((p) => p !== path);
    const url = rest.length ? viewUrl(rest[Math.min(Math.max(idx, 0), rest.length - 1)]) : back;
    if (ids.length) leaveFor(url, { ids }); else location.replace(url);
  }
  async function undo(ids) {
    try {
      const r = await api('/api/files/trash/restore', { ids });
      if (r.error) throw { code: r.error.includes('.') ? r.error : 'files.' + r.error };
      const n = r.restored?.length ?? 0;
      leaveFor(viewUrl(r.restored?.[0]?.path ?? path), { key: 'files.vw.restored_n', n });
    } catch (e) { toast(errText(e), 'danger', 7000); }
  }
  function confirmAsk(text, okLabel) {
    return new Promise((resolve) => {
      const dlg = modal(t('files.vw.delete'), el('p', { text }), (d) => [closeBtn(d), el('button', { type: 'button', class: 'btn dgo', text: okLabel || t('files.vw.delete'), onclick: () => { d.dataset.ok = '1'; d.close(); } })]);
      dlg.addEventListener('close', () => resolve(dlg.dataset.ok === '1'));
    });
  }

  // ---------- share: the file to the phone's share sheet, or else a link ----------
  const MIME = { png: 'image/png', jpg: 'image/jpeg', jpeg: 'image/jpeg', gif: 'image/gif', webp: 'image/webp', avif: 'image/avif', pdf: 'application/pdf', csv: 'text/csv', mp4: 'video/mp4', webm: 'video/webm', mp3: 'audio/mpeg', ogg: 'audio/ogg', wav: 'audio/wav', flac: 'audio/flac', m4a: 'audio/mp4',
    docx: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document', xlsx: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet' };
  const SHARE_MAX = 200 * 1024 * 1024;
  const canShareFiles = () => { try { return typeof navigator.share === 'function' && typeof navigator.canShare === 'function' && navigator.canShare({ files: [new File([''], name, { type: MIME[extOf(name)] || '' })] }); } catch { return false; } };
  let sharing = false;
  /** One entry "Share" (decision 57): where the device can share files it offers the file itself or a link; elsewhere the link dialog opens at once. */
  function share() {
    if (sharing) return;
    if (!canShareFiles()) { linkDialog(); return; }
    const pick = (ic, label, run) => el('button', { type: 'button', class: 'menu-item', onclick: (ev) => { ev.currentTarget.closest('dialog').close(); run(); } }, icon(ic), el('span', { class: 'grow', text: label }));
    modal(t('files.vw.share'), el('div', {}, pick('share', t('files.vw.share_file'), shareFile), pick('globe', t('files.vw.share_create'), linkDialog)), (dlg) => [closeBtn(dlg)]);
  }
  async function shareFile() {
    {
      sharing = true;
      const note = toast(t('files.vw.sharing'), '', 0);
      try {
        const r = await fetch(download, { credentials: 'same-origin' });
        if (r.ok && Number(r.headers.get('content-length') || 0) <= SHARE_MAX) {
          const blob = await r.blob();
          const file = new File([blob], name, { type: MIME[extOf(name)] || blob.type });
          if (navigator.canShare({ files: [file] })) { await navigator.share({ files: [file] }); return; }
        }
      } catch (e) { if (e && e.name === 'AbortError') return; /* any other failure: the link is the way left */ } finally { note.remove(); sharing = false; }
    }
    linkDialog();
  }

  /** The link for others (decision 72): making it hands the file out, so it is a critical step the server asks as a page of its own; the viewer only goes there. */
  function linkDialog() { location.assign(`/files/link?place=${encodeURIComponent(place)}&path=${encodeURIComponent(path)}`); }

  /** Escape goes where the head's Back goes: to the place the person came from (base decides, decision 1061); the folder's address only when the page has no such link. */
  function leave() {
    const way = document.querySelector('a[data-back][href]');
    if (way) way.click(); else location.assign(back);
  }
  document.addEventListener('keydown', (ev) => {
    if (ev.ctrlKey || ev.metaKey || ev.altKey || document.querySelector('dialog[open], .menu:popover-open') || location.hash === '#details') return;
    if (ev.key === 'ArrowLeft') go(-1);
    else if (ev.key === 'ArrowRight') go(1);
    else if (ev.key === '+' || ev.key === '=') zoomBy(1.25);
    else if (ev.key === '-') zoomBy(0.8);
    else if (ev.key === '0') fit();
    else if (ev.key === '1') actual();
    else if (ev.key === 'f' && bFull) full();
    else if (ev.key === 'Escape' && !document.fullscreenElement) leave();
  });
  show();
  // what the page before left to say: a rename, or the delete with its "Undo" (at most a minute old; the last file of a folder leaves "Undo" to the folder's page)
  try {
    const left = (key) => { const v = JSON.parse(sessionStorage.getItem(key) || 'null'); sessionStorage.removeItem(key); return v && Date.now() - v.at < 60000 ? v : null; };
    const done = left('files.note'), gone = left('files.undo');
    if (done) toast(t(done.key, done.n));
    if (gone?.ids?.length) toast(t('files.vw.trashed_n', gone.ids.length), '', 8000, { label: t('files.vw.undo'), run: () => undo(gone.ids) });
  } catch { /* nothing stored */ }
})();
