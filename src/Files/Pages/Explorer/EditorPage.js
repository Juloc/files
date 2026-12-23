// EditorPage.js: the text editor with script (decision 16): a textarea (the browser's own editing, undo and redo included) with a toolbar, find and replace, wrapping, a check of JSON, a status line, the keys,
// and the question before unsaved changes are lost. Own code, no library (CODE-02, CODE-06): the text only ever goes in and out through textarea.value (SEC-05). Without script the form of the page saves the text.
import { gearLines, hideGears, setLines } from './BarKeys.js';

(() => {
  const root = document.getElementById('ed');
  if (!root || root.dataset.ed !== '1') return;
  const form = root.querySelector('form');
  const area = form?.querySelector('textarea');
  if (!area) return;

  const TEXTS = {};
  for (const a of root.attributes) if (a.name.startsWith('data-t-')) TEXTS[a.name.slice(7)] = a.value;
  const t = (key, ...args) => (TEXTS[key.replace(/[._]/g, '-')] ?? key).replace(/\{(\d)\}/g, (_, i) => String(args[i] ?? ''));
  const { place, path, entry, back, icons } = root.dataset;
  const crlf = root.dataset.eol === 'crlf';
  let size = Number(root.dataset.size);
  const name = path.slice(path.lastIndexOf('/') + 1);
  const isJson = /\.json$/i.test(name);
  const draftKey = `files.draft:${place}:${path}`;
  const SVG = 'http://www.w3.org/2000/svg';

  const el = (tag, attrs, ...kids) => {
    const n = document.createElement(tag);
    for (const [k, v] of Object.entries(attrs || {})) {
      if (v === false || v == null) continue;
      if (k === 'text') n.textContent = v; else if (k === 'class') n.className = v; else if (k.startsWith('on')) n.addEventListener(k.slice(2), v); else n.setAttribute(k, v === true ? '' : v);
    }
    for (const kid of kids.flat()) if (kid != null && kid !== false) n.append(kid);
    return n;
  };
  const icon = (nm) => {
    const s = document.createElementNS(SVG, 'svg'); s.setAttribute('class', 'icon'); s.setAttribute('aria-hidden', 'true');
    const u = document.createElementNS(SVG, 'use'); u.setAttribute('href', `${icons}#${nm}`); s.append(u); return s;
  };
  const btn = (nm, label, onclick, extra = '') => el('button', { type: 'button', class: `btn ghost icon-only ${extra}`.trim(), title: label, 'aria-label': label, onclick }, icon(nm));
  const errText = (code) => TEXTS['err-' + String(code).replace(/[._]/g, '-')] ?? TEXTS['err-files-failed'] ?? code;

  // ---------- the parts ----------
  let dirty = false, saved = area.value;
  const bUndo = btn('undo', t('files.edit.undo'), () => { area.focus(); document.execCommand('undo'); });
  const bRedo = btn('redo', t('files.edit.redo'), () => { area.focus(); document.execCommand('redo'); });
  const bFind = btn('search', t('files.edit.find'), () => toggleFind(true));
  const bWrap = btn('list', t('files.edit.wrap'), () => { wrap = !wrap; paintWrap(); }, '');
  const bDownload = el('a', { class: 'btn ghost icon-only', href: `/api/files/download?place=${encodeURIComponent(place)}&path=${encodeURIComponent(path)}`, title: t('files.edit.download'), 'aria-label': t('files.edit.download') }, icon('download'));
  // "Save" is the page's action, written by base: in the pill on a computer, in the bar on a phone
  const bSaves = [...document.querySelectorAll('button[form="edit-form"]')];
  form.addEventListener('submit', (ev) => { ev.preventDefault(); ev.stopImmediatePropagation(); save(); }, true);
  const status = el('div', { class: 'ed-status', role: 'status' });
  const note = el('div', { class: 'ed-note', role: 'alert', hidden: true });
  let wrap = localStorage.getItem('files.wrap') !== '0';

  const findIn = el('input', { type: 'search', class: 'input', placeholder: t('files.edit.find_ph'), 'aria-label': t('files.edit.find'), autocomplete: 'off' });
  const replIn = el('input', { type: 'text', class: 'input', placeholder: t('files.edit.replace_ph'), 'aria-label': t('files.edit.replace'), autocomplete: 'off' });
  const caseBox = el('input', { type: 'checkbox', 'aria-label': t('files.edit.case') });
  const count = el('span', { class: 'ed-count' });
  const findBar = el('div', { class: 'ed-find', hidden: true },
    findIn, replIn, el('label', { class: 'ed-case', title: t('files.edit.case') }, caseBox, el('span', { text: 'Aa' })), count,
    btn('up', t('files.edit.previous'), () => step(-1)), btn('down', t('files.edit.next'), () => step(1)),
    el('button', { type: 'button', class: 'btn ghost', text: t('files.edit.replace'), onclick: () => replaceOne() }),
    el('button', { type: 'button', class: 'btn ghost', text: t('files.edit.replace_all'), onclick: () => replaceAll() }),
    btn('x', t('files.edit.close_find'), () => toggleFind(false)));

  area.classList.add('ed-area');
  area.setAttribute('spellcheck', 'false');
  area.removeAttribute('maxlength');
  const bar = el('div', { class: 'ed-bar' }, el('div', { class: 'ed-tools' }, bUndo, bRedo, bFind, bWrap, bDownload), el('div', { class: 'ed-name' }));
  form.hidden = true;                       // the form stays for a person without script; the editor posts through its own door
  root.replaceChildren(el('div', { class: 'ed-view' }, bar, findBar, note, area, status), form);
  root.classList.add('ed-on');
  // the text stands outside the form now but still belongs to it: base's guard compares it and asks "Discard changes?" when the page is left (one question, base's own dialog)
  form.id ||= 'edit-form';
  area.setAttribute('form', form.id);
  // a phone's bar: the file's name has the room; a computer has the way back beside the heading, so the bar's own one goes (one arrow, not two)
  const narrow = matchMedia('(max-width: 899px)'), barBack = document.querySelector('.shell-head.has-back > a.icon-only');
  const paintBack = () => { if (barBack) barBack.style.display = narrow.matches ? '' : 'none'; };
  narrow.addEventListener('change', paintBack);
  paintBack();
  hideGears(narrow);
  setLines(gearLines(narrow));
  // the editor fills the window under whatever base draws above it: measured, as the explorer does
  const frame = root.closest('.fx-page');
  function fitFrame() {
    if (!frame?.parentElement) return;
    const above = root.getBoundingClientRect().top + scrollY, below = parseFloat(getComputedStyle(frame.parentElement).paddingBottom) || 0;
    frame.style.setProperty('--ed-h', `calc(100dvh - ${Math.ceil(above + below)}px)`);
  }
  fitFrame();
  addEventListener('resize', fitFrame);

  function paintWrap() {
    area.style.whiteSpace = wrap ? 'pre-wrap' : 'pre';
    area.wrap = wrap ? 'soft' : 'off';
    bWrap.setAttribute('aria-pressed', String(wrap));
    localStorage.setItem('files.wrap', wrap ? '1' : '0');
  }
  paintWrap();

  // ---------- status, dirty, JSON ----------
  const lineCol = (text, pos) => { const before = text.slice(0, pos); const nl = before.lastIndexOf('\n'); return [before.split('\n').length, pos - nl]; };
  let jsonMsg = '';
  function checkJson() {
    if (!isJson) return;
    try { JSON.parse(area.value); jsonMsg = t('files.edit.json_ok'); status.classList.remove('bad'); } catch (e) {
      const m = /position (\d+)/.exec(e.message);
      const where = m ? lineCol(area.value, Number(m[1])).join(':') : '';
      jsonMsg = t('files.edit.json_bad', (where ? where + ' ' : '') + e.message.replace(/ (in JSON )?at position \d+.*/, ''));
      status.classList.add('bad');
    }
  }
  let timer = null;
  function paint() {
    const [l, c] = lineCol(area.value, area.selectionStart);
    status.replaceChildren(...[el('span', { text: t('files.edit.line_col', l, c) }), jsonMsg ? el('span', { class: 'ed-json', text: jsonMsg }) : null,
      el('span', { class: 'ed-status-r', text: `${dirty ? t('files.edit.unsaved') + ' · ' : ''}${t('files.edit.bytes', new Blob([area.value]).size.toLocaleString())}` })].filter(Boolean));
  }
  function changed() {
    dirty = area.value !== saved;
    document.title = (dirty ? '• ' : '') + name;
    clearTimeout(timer); timer = setTimeout(() => { checkJson(); paint(); }, 200);
    paint();
  }
  area.addEventListener('input', () => { changed(); if (!findBar.hidden) countMatches(); });
  area.addEventListener('keyup', paint);
  area.addEventListener('click', paint);

  // ---------- save ----------
  let forGood = false;          // the person said once on this page that the former text may be gone for good (a bin on another disk cannot take it)
  async function save() {
    note.hidden = true;
    const text = crlf ? area.value.replace(/\n/g, '\r\n') : area.value;
    let r;
    try { r = await fetch('/api/files/save', { method: 'POST', credentials: 'same-origin', headers: { 'X-Base': '1', 'Content-Type': 'application/json' }, body: JSON.stringify({ place, path, text, size, final: forGood }) }); } catch { return fail('files.connection_lost'); }
    let data = null; try { data = await r.json(); } catch { /* no JSON */ }
    if (r.ok) { size = data.size; saved = area.value; form.dataset.sent = ''; delete form.dataset.guard; form.dataset.guard = ''; sessionStorage.removeItem(draftKey); changed(); flash(t('files.edit.saved_now')); return; }
    const code = data?.error ?? 'files.failed';
    if (code === 'files.trash_other_disk') {
      note.replaceChildren(el('span', { text: t('files.edit.for_good') + ' ' }), el('button', { type: 'button', class: 'btn', text: t('files.edit.for_good_ok'), onclick: () => { forGood = true; save(); } }));
      note.hidden = false;
      return;
    }
    fail(code);
  }
  function fail(code) { note.textContent = errText(code); note.hidden = false; }
  let flashTimer = null;
  function flash(text) { const say = (w) => { for (const b of bSaves) { const l = b.querySelector('span'); if (l) l.textContent = w; b.title = w; } }; clearTimeout(flashTimer); say(text); flashTimer = setTimeout(() => say(t('files.edit.save')), 1500); }

  // ---------- find and replace ----------
  let matches = [], at = -1;
  function allMatches() {
    const needle = findIn.value;
    if (!needle) return [];
    const hay = caseBox.checked ? area.value : area.value.toLowerCase(), n = caseBox.checked ? needle : needle.toLowerCase(), out = [];
    for (let i = hay.indexOf(n); i >= 0 && out.length < 100000; i = hay.indexOf(n, i + Math.max(1, n.length))) out.push(i);
    return out;
  }
  function countMatches() {
    matches = allMatches();
    count.textContent = findIn.value ? (matches.length ? t('files.edit.n_of', Math.max(at + 1, 0), matches.length) : t('files.edit.no_match')) : '';
  }
  function show(i) {
    at = i;
    const s = matches[i], len = findIn.value.length;
    area.focus({ preventScroll: true });
    area.setSelectionRange(s, s + len);
    // scroll the match into view: the textarea scrolls to a selection only when it is made by typing, so compute the line
    const line = lineCol(area.value, s)[0] - 1, lh = parseFloat(getComputedStyle(area).lineHeight) || 20;
    if (!wrap) area.scrollTop = Math.max(0, line * lh - area.clientHeight / 2);
    else { const probe = area.value.slice(0, s); area.scrollTop = Math.max(0, (probe.split('\n').length - 1) * lh - area.clientHeight / 2); }
    countMatches(); paint();
  }
  function step(dir) {
    countMatches();
    if (!matches.length) return;
    const from = area.selectionEnd, start = dir > 0 ? matches.findIndex((m) => m >= from) : [...matches.keys()].reverse().find((i) => matches[i] < area.selectionStart - 0);
    show(start == null || start < 0 ? (dir > 0 ? 0 : matches.length - 1) : start);
  }
  function replaceOne() {
    const s = area.selectionStart, e = area.selectionEnd;
    if (area.value.slice(s, e).toLowerCase() === findIn.value.toLowerCase() && findIn.value) {
      area.focus(); document.execCommand('insertText', false, replIn.value);     // keeps the undo stack
      changed();
    }
    step(1);
  }
  function replaceAll() {
    const found = allMatches();
    if (!found.length) return;
    const flags = caseBox.checked ? 'g' : 'gi';
    const next = area.value.replace(new RegExp(findIn.value.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'), flags), () => replIn.value);
    area.focus(); area.select(); document.execCommand('insertText', false, next);
    changed(); countMatches(); flash(t('files.edit.n_replaced', found.length));
  }
  function toggleFind(on) {
    findBar.hidden = !on;
    if (on) { const sel = area.value.slice(area.selectionStart, area.selectionEnd); if (sel && !sel.includes('\n')) findIn.value = sel; findIn.focus(); findIn.select(); countMatches(); } else area.focus();
  }
  findIn.addEventListener('input', () => { at = -1; countMatches(); });
  caseBox.addEventListener('change', () => { at = -1; countMatches(); });
  findIn.addEventListener('keydown', (ev) => { if (ev.key === 'Enter') { ev.preventDefault(); step(ev.shiftKey ? -1 : 1); } else if (ev.key === 'Escape') toggleFind(false); });
  replIn.addEventListener('keydown', (ev) => { if (ev.key === 'Enter') { ev.preventDefault(); replaceOne(); } else if (ev.key === 'Escape') toggleFind(false); });

  // ---------- keys ----------
  area.addEventListener('keydown', (ev) => {
    if (ev.key === 'Tab' && !ev.shiftKey && !ev.ctrlKey && !ev.altKey && !ev.metaKey) { ev.preventDefault(); document.execCommand('insertText', false, '  '); }
  });
  document.addEventListener('keydown', (ev) => {
    const mod = ev.ctrlKey || ev.metaKey, k = ev.key.toLowerCase();
    if (mod && k === 's') { ev.preventDefault(); save(); }
    else if (mod && k === 'f') { ev.preventDefault(); toggleFind(true); }
    else if (mod && k === 'g') { ev.preventDefault(); step(ev.shiftKey ? -1 : 1); }
  });

  // ---------- start ----------
  try {
    const draft = sessionStorage.getItem(draftKey);
    if (draft != null && draft !== area.value) { area.value = draft; form.dataset.guard = 'changed'; changed(); fail('files.draft'); note.textContent = t('files.edit.draft'); note.classList.add('info'); }
  } catch { /* no storage */ }
  checkJson(); paint();
  area.focus({ preventScroll: true });
  area.setSelectionRange(0, 0);
})();
