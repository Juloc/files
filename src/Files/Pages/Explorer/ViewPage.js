// ViewPage.js: the viewer with script (decision 16). An image gets zoom, fit, 1:1, drag to move and the previous and next image of the folder; video and sound play in the browser's own player.
// A PDF (pdf.js: pages on canvases, zoom, page by page), a Word file (docx-preview, cleaned, shown in the page) and a spreadsheet or csv (read-excel-file, a table per sheet) are drawn by libraries of someone else (decision 23, base
// decision 420): copied into Vendor/, loaded here only when such a file is opened, nothing from another server. Every file comes from the preview door, which sends only the fixed types with a strict policy. Module (CODE-06); no markup from text (SEC-05).
import { LIMITS, zipStats, zipRefusal, parseCsv, decodeText, cutTable, colName, fmtCell, dropTag, keepAttr, cleanCss, cssLengthPx } from './ViewOffice.js';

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
  const IMAGE = new Set(['png', 'jpg', 'jpeg', 'gif', 'webp', 'avif']), MEDIA = new Set(['mp4', 'webm', 'mp3', 'ogg', 'wav', 'flac', 'm4a']), DOC = new Set(['pdf', 'docx', 'xlsx', 'csv']);
  const group = (n) => (IMAGE.has(extOf(n)) ? 'image' : MEDIA.has(extOf(n)) ? 'media' : DOC.has(extOf(n)) ? 'doc' : '');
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
  const pageLabel = el('span', { class: 'vw-zoom', 'aria-live': 'polite' });
  const bPgUp = btn('up', t('files.vw.page_prev'), () => pageBy(-1));
  const bPgDown = btn('down', t('files.vw.page_next'), () => pageBy(1));
  const pageTools = el('div', { class: 'vw-zoomtools' }, bPgUp, pageLabel, bPgDown);
  const bActual = el('button', { type: 'button', class: 'btn ghost', title: t('files.vw.actual'), text: '1:1', onclick: () => actual() });
  const bDownload = el('a', { class: 'btn ghost icon-only', title: t('files.vw.download'), 'aria-label': t('files.vw.download') }, icon('download'));
  const bTab = el('a', { class: 'btn ghost icon-only', target: '_blank', rel: 'noopener', title: t('files.vw.open_tab'), 'aria-label': t('files.vw.open_tab') }, icon('external'));
  const zoomTools = el('div', { class: 'vw-zoomtools' }, bOut, zoomLabel, bIn, bFit, bActual);
  const bar = el('div', { class: 'vw-bar' }, el('a', { class: 'btn ghost icon-only', href: back, title: t('files.vw.back'), 'aria-label': t('files.vw.back') }, icon('left')),
    el('div', { class: 'vw-name' }, title, pos), el('div', { class: 'vw-tools' }, bPrev, bNext, pageTools, zoomTools, bDownload, bTab));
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
    } else { x += ev.clientX - px; y += ev.clientY - py; apply(); }
  });
  for (const n of ['pointerup', 'pointercancel']) stage.addEventListener(n, (ev) => { pointers.delete(ev.pointerId); pinch = 0; });
  stage.addEventListener('dblclick', () => (mode === 'fit' ? actual() : fit()));
  addEventListener('resize', () => { if (!doc && mode === 'fit') fit(); });

  // ---------- the libraries of someone else (Vendor/, decision 23): each is loaded when the first file that needs it is opened ----------
  const asset = (p) => new URL(p, import.meta.url).href;       // this file is /a/<build>/p/ViewPage.js, the libraries are /a/<build>/v/...
  const libs = {};
  const lib = (key, load) => (libs[key] ||= load().catch((e) => { delete libs[key]; throw e; }));
  const loadScript = (p) => new Promise((ok, bad) => { const s = document.createElement('script'); s.src = asset(p); s.onload = ok; s.onerror = bad; document.head.append(s); });
  // pdf.js and read-excel-file are ES modules; docx-preview (needs the global JSZip) and jszip are plain scripts that set a global
  const loadPdfjs = () => lib('pdf', async () => { const m = await import(asset('../v/pdfjs/pdf.min.js')); m.GlobalWorkerOptions.workerSrc = asset('../v/pdfjs/pdf.worker.min.js'); return m; });
  const loadDocx = () => lib('docx', async () => { await loadScript('../v/jszip/jszip.min.js'); await loadScript('../v/docx-preview/docx-preview.min.js'); return globalThis.docx; });
  const loadXlsx = () => lib('xlsx', async () => (await import(asset('../v/read-excel-file/read-excel-file.js'))).readXlsx);

  // ---------- documents: what is shown now, and how it is let go ----------
  let seq = 0, ctl = null, cleanup = () => {}, doc = null;      // doc: { zoomBy(f), fit() } of the PDF or Word file on the stage, else null
  function release() { seq++; if (ctl) ctl.abort(); ctl = null; cleanup(); cleanup = () => {}; doc = null; pageBy = () => {}; }
  let pageBy = () => {};
  const fail = (key) => Object.assign(new Error(key), { key });
  const clamp = (z) => Math.min(16, Math.max(0.05, z));
  const stepZoom = (z, f) => clamp(Math.round(z * f * 1000) / 1000);
  const message = (text) => stage.replaceChildren(el('p', { class: 'vw-error', text }));
  const scroller = (cls) => { stage.className = `vw-stage vw-scroll ${cls}`; };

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
    const task = lib.getDocument({ data: bytes, isEvalSupported: false, useWasm: false, wasmUrl: asset('../v/pdfjs/wasm/'), useSystemFonts: true, verbosity: 0 });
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
    const cssWidth = () => Math.max(120, (stage.clientWidth - 24) * zoom);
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
    const tabs = el('div', { class: 'vw-tabs', role: 'tablist', 'aria-label': t('files.vw.sheets') });
    const tabEls = sheets.map((s, i) => el('button', { type: 'button', class: 'vw-tab', role: 'tab', 'aria-selected': 'false', title: s.name, onclick: () => select(i) }, s.name || '1'));
    tabs.append(...tabEls);
    const info = el('p', { class: 'vw-note', role: 'status' });
    const wrap = el('div', { class: 'vw-tablewrap' });
    scroller('vw-sheet');
    stage.replaceChildren(...(sheets.length > 1 ? [tabs] : []), info, wrap);
    function select(i) {
      if (i === current) return;
      current = i; const my = ++drawn, sh = sheets[i];
      tabEls.forEach((e, j) => { e.setAttribute('aria-selected', String(j === i)); e.classList.toggle('on', j === i); });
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
    stage.className = 'vw-stage';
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
      stage.className = 'vw-stage';
      message(t(e && e.key ? e.key : 'files.vw.broken'));
    }
  }

  // ---------- the others: the browser's own player ----------
  function show() {
    release();
    img = null;
    title.textContent = name;
    document.title = name;
    bDownload.href = download; bTab.href = src;
    const g = group(name);
    zoomTools.hidden = g === 'media' || g === '' || ['xlsx', 'csv'].includes(extOf(name));
    bActual.hidden = g !== 'image';
    pageTools.hidden = extOf(name) !== 'pdf';
    paintPos();
    stage.removeEventListener('wheel', onWheel);
    stage.className = 'vw-stage';
    zoomLabel.textContent = '';
    const ext = extOf(name);
    if (IMAGE.has(ext)) showImage();
    else if (['mp4', 'webm'].includes(ext)) stage.replaceChildren(el('video', { class: 'vw-media', src, controls: true, preload: 'metadata', 'aria-label': t('files.vw.video_label') }));
    else if (['mp3', 'ogg', 'wav', 'flac', 'm4a'].includes(ext)) stage.replaceChildren(el('audio', { class: 'vw-audio', src, controls: true, preload: 'metadata', 'aria-label': t('files.vw.audio_label') }));
    else if (DOC.has(ext)) showDocument(ext);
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
