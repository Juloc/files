// FilesPage.js: the scripted file explorer (decision 16; PAGE-01 names the file explorer as a workspace that is script by nature). The server writes the first state, the whole explorer as plain
// pages and forms; this script takes the page over when it runs: a folder tree, address bar, a table or tiles, a selection, a context menu, keys, drag and drop, upload with progress, and the
// jobs of copy, move and delete. Every change goes through the JSON doors of ExplorerDoors, which ask the same services as the pages (step-up, the switch, the history, the limits are theirs).
// Plain module, no library (CODE-06). No markup is ever made from text (SEC-05): nodes are built with createElement and textContent only. Words come from data-t-* attributes the server wrote (I18N-01).
(() => {
  const root = document.getElementById('fx');
  if (!root || root.dataset.fx !== '1' || root.dataset.plain) return;     // a refusal of the place (a password, a host key) is shown by the server's own page

  const lang = document.documentElement.lang || 'en';
  const TEXTS = {};
  for (const a of root.attributes) if (a.name.startsWith('data-t-')) TEXTS[a.name.slice(7)] = a.value;
  const t = (key, ...args) => (TEXTS[key.replace(/[._]/g, '-')] ?? key).replace(/\{(\d)\}/g, (_, i) => String(args[i] ?? ''));
  const ICONS = root.dataset.icons;
  const ADMIN = root.dataset.admin === '1';
  const SVG = 'http://www.w3.org/2000/svg';

  // ---------- small helpers ----------
  const el = (tag, attrs, ...kids) => {
    const n = document.createElement(tag);
    for (const [k, v] of Object.entries(attrs || {})) {
      if (v === false || v == null) continue;
      if (k === 'text') n.textContent = v;
      else if (k === 'class') n.className = v;
      else if (k.startsWith('on')) n.addEventListener(k.slice(2), v);
      else n.setAttribute(k, v === true ? '' : v);
    }
    for (const kid of kids.flat()) if (kid != null && kid !== false) n.append(kid);
    return n;
  };
  const icon = (name, cls = '') => {
    const s = document.createElementNS(SVG, 'svg');
    s.setAttribute('class', ('icon ' + cls).trim());
    s.setAttribute('aria-hidden', 'true');
    s.setAttribute('focusable', 'false');
    const u = document.createElementNS(SVG, 'use');
    u.setAttribute('href', `${ICONS}#${name}`);
    s.append(u);
    return s;
  };
  const btn = (iconName, label, onclick, extra = '') => el('button', { type: 'button', class: `btn ghost icon-only ${extra}`.trim(), title: label, 'aria-label': label, onclick }, icon(iconName));
  const pref = (k, d) => { try { return localStorage.getItem('files.' + k) ?? d; } catch { return d; } };
  const setPref = (k, v) => { try { localStorage.setItem('files.' + k, v); } catch { /* storage may be off: the choice then lasts until reload */ } };
  const nameOf = (p) => p.slice(p.lastIndexOf('/') + 1);
  const parentOf = (p) => (p.lastIndexOf('/') <= 0 ? '/' : p.slice(0, p.lastIndexOf('/')));
  const join = (dir, name) => (dir === '/' ? '' : dir) + '/' + name;
  const extOf = (n) => { const i = n.lastIndexOf('.'); return i > 0 && i < n.length - 1 ? n.slice(i + 1).toLowerCase() : ''; };
  const bytes = (n) => {
    if (n < 1024) return `${n} B`;
    const u = ['KiB', 'MiB', 'GiB', 'TiB'];
    let v = n / 1024, i = 0;
    while (v >= 1024 && i < u.length - 1) { v /= 1024; i++; }
    return `${v.toLocaleString(lang, { maximumFractionDigits: v < 10 ? 1 : 0 })} ${u[i]}`;
  };
  const dateFmt = new Intl.DateTimeFormat(lang, { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' });
  const when = (iso) => { const d = new Date(iso); return d.getFullYear() < 1980 ? '' : dateFmt.format(d); };
  const collator = new Intl.Collator(lang, { numeric: true, sensitivity: 'base' });
  const url = (place, path) => `/files?place=${encodeURIComponent(place)}&path=${encodeURIComponent(path)}`;
  const q = (place, path) => `place=${encodeURIComponent(place)}&path=${encodeURIComponent(path)}`;

  const IMAGE = new Set(['png', 'jpg', 'jpeg', 'gif', 'webp', 'avif']);
  const MEDIA = new Set(['mp4', 'webm', 'mp3', 'ogg', 'wav', 'flac', 'm4a', 'pdf']);
  const TEXTY = new Set(['txt', 'md', 'markdown', 'json', 'yaml', 'yml', 'xml', 'csv', 'log', 'ini', 'conf', 'cfg', 'toml', 'sh', 'js', 'mjs', 'ts', 'css', 'html', 'htm', 'py', 'cs', 'java', 'c', 'h', 'cpp', 'go', 'rs', 'sql', 'env', 'properties', 'gitignore', 'svg', 'tsv', 'rst', 'tex']);
  const kindOf = (e) => (e.openable ? 'folder' : IMAGE.has(extOf(e.name)) ? 'image' : MEDIA.has(extOf(e.name)) ? 'media' : TEXTY.has(extOf(e.name)) ? 'text' : 'file');

  // ---------- state ----------
  const S = {
    places: [], write: false, place: '', path: '/', entries: [], writable: false, truncated: false,
    sel: new Set(), anchor: -1, cursor: -1, rows: [],
    sort: { key: pref('sort', 'name'), dir: Number(pref('dir', '1')) },
    filter: '', view: pref('view', 'list'), comfy: pref('comfy', '0') === '1', hidden: pref('hidden', '0') === '1',
    clip: null, pins: [], nav: { i: 0, max: 0 }, loading: 0,
    expanded: new Set(), kids: new Map(),        // the tree: open nodes and the folders each has loaded
    cols: JSON.parse(pref('cols', '{"mod":160,"type":110,"size":84}')),
    touch: matchMedia('(hover: none)').matches,
  };
  const phone = () => matchMedia('(max-width: 720px)').matches;
  const placeName = (id) => { const p = S.places.find((x) => x.id === id); return p ? (p.key ? t(p.key) : p.name) : id; };
  const canWrite = () => S.writable;

  // ---------- the doors ----------
  async function api(path, body) {
    const post = body !== undefined;
    const init = { method: post ? 'POST' : 'GET', credentials: 'same-origin', headers: post ? { 'X-Base': '1', 'Content-Type': 'application/json' } : {} };
    if (post) init.body = JSON.stringify(body);
    let r;
    try { r = await fetch(path, init); } catch { throw { code: 'files.connection_lost' }; }
    let data = null;
    try { data = await r.json(); } catch { /* an answer without JSON body */ }
    if (!r.ok) {
      const code = data?.error ?? 'files.failed';
      if (code === 'stepup.needed') stepUp(path, body);
      throw { code, status: r.status, fields: data?.fields };
    }
    return data;
  }
  // a change needs a fresh proof (AUTH-15): keep what was meant, go to the base's confirm page, and do it when it leads back here
  function stepUp(path, body) {
    try { sessionStorage.setItem('files.pending', JSON.stringify({ path, body, at: Date.now() })); } catch { /* no storage: the person does it again */ }
    location.assign(`/confirm?purpose=files.write&next=${encodeURIComponent(location.pathname + location.search)}`);
  }
  const errText = (e) => {
    const key = 'err-' + String(e.code || 'files.failed').replace(/[._]/g, '-');
    return TEXTS[key] ?? TEXTS['err-files-failed'] ?? e.code;
  };

  // ---------- parts of the page ----------
  const view = el('div', { class: 'fx-view' });
  const treeBox = el('nav', { class: 'fx-tree', 'aria-label': t('files.fx.tree') });
  const listBox = el('div', { class: 'fx-list', tabindex: '0', role: 'grid', 'aria-label': t('files.fx.list'), 'aria-multiselectable': 'true' });
  const headBox = el('div', { class: 'fx-thead', role: 'row' });
  const bodyBox = el('div', { class: 'fx-tbody' });
  const status = el('div', { class: 'fx-status', role: 'status' });
  const crumbs = el('div', { class: 'fx-crumbs' });
  const toasts = el('div', { class: 'fx-toasts', 'aria-live': 'polite' });
  const pill = el('div', { class: 'fx-pill', hidden: true });
  const placeSel = el('select', { class: 'fx-places input', 'aria-label': t('files.fx.places'), onchange: () => go(placeSel.value, '/') });
  const filterIn = el('input', { type: 'search', class: 'input fx-filter', placeholder: t('files.fx.filter'), 'aria-label': t('files.fx.filter'), autocomplete: 'off',
    oninput: () => { S.filter = filterIn.value.trim().toLowerCase(); renderList(); } });
  const fileIn = el('input', { type: 'file', multiple: true, hidden: true, onchange: () => { upload([...fileIn.files]); fileIn.value = ''; } });
  const bBack = btn('left', t('files.fx.back'), () => history.back());
  const bFwd = btn('right', t('files.fx.forward'), () => history.forward());
  const bUp = btn('up', t('files.fx.up'), () => S.path !== '/' && go(S.place, parentOf(S.path)));
  const bRefresh = btn('refresh', t('files.fx.refresh'), () => reload());
  const bView = btn('grid', t('files.fx.view_tiles'), () => { S.view = S.view === 'list' ? 'tiles' : 'list'; setPref('view', S.view); paintChrome(); renderList(); });
  const bComfy = btn('menu', t('files.fx.comfy'), () => { S.comfy = !S.comfy; setPref('comfy', S.comfy ? '1' : '0'); paintChrome(); }, 'fx-comfybtn');
  const bHidden = btn('eye-off', t('files.fx.hidden_show'), () => { S.hidden = !S.hidden; setPref('hidden', S.hidden ? '1' : '0'); paintChrome(); renderList(); });
  const bNew = btn('plus', t('files.fx.new'), (ev) => openMenu(newItems(), ev.currentTarget.getBoundingClientRect().left, ev.currentTarget.getBoundingClientRect().bottom + 4, ev.currentTarget));
  const bUpload = btn('upload', t('files.fx.upload'), () => fileIn.click());
  const bHistory = el('a', { class: 'btn ghost icon-only', href: '/files/history', title: t('files.fx.history'), 'aria-label': t('files.fx.history') }, icon('clock'));
  const bonus = ADMIN ? el('a', { class: 'btn ghost icon-only fx-admin', href: '/files/settings', title: t('files.fx.settings'), 'aria-label': t('files.fx.settings') }, icon('sliders')) : null;
  const sortChips = el('div', { class: 'fx-chips', role: 'group', 'aria-label': t('files.fx.sort') });

  const bar = el('div', { class: 'fx-bar' },
    el('div', { class: 'fx-nav' }, bBack, bFwd, bUp, bRefresh), placeSel, crumbs,
    el('div', { class: 'fx-tools' }, filterIn, bView, bComfy, bHidden, bNew, bUpload, bHistory, bonus));
  headBox.append(
    headCell('name', t('files.fx.col_name')), headCell('mod', t('files.fx.col_mod')), headCell('type', t('files.fx.col_type')), headCell('size', t('files.fx.col_size')));
  listBox.append(headBox, bodyBox);
  view.append(bar, sortChips, el('div', { class: 'fx-body' }, treeBox, el('div', { class: 'fx-main' }, listBox)), status);
  root.replaceChildren(view, fileIn, toasts, pill);
  root.classList.add('fx-on');

  function headCell(key, label) {
    const c = el('div', { class: `fx-th fx-c-${key}`, role: 'columnheader', 'data-key': key, tabindex: '-1' }, el('span', { text: label }), icon('up', 'fx-sorticon'));
    c.addEventListener('click', (ev) => { if (ev.target.closest('.fx-grip')) return; sortBy(key); });
    if (key !== 'name') {
      const grip = el('span', { class: 'fx-grip', 'aria-hidden': 'true' });
      grip.addEventListener('pointerdown', (ev) => {
        ev.preventDefault();
        const start = ev.clientX, w0 = S.cols[key];
        grip.setPointerCapture(ev.pointerId);
        const move = (m) => { S.cols[key] = Math.max(56, Math.min(420, w0 - (m.clientX - start))); paintCols(); };
        const up = () => { grip.removeEventListener('pointermove', move); grip.removeEventListener('pointerup', up); setPref('cols', JSON.stringify(S.cols)); };
        grip.addEventListener('pointermove', move);
        grip.addEventListener('pointerup', up);
      });
      c.append(grip);
    }
    return c;
  }
  function paintCols() {
    listBox.style.setProperty('--c-mod', S.cols.mod + 'px');
    listBox.style.setProperty('--c-type', S.cols.type + 'px');
    listBox.style.setProperty('--c-size', S.cols.size + 'px');
  }

  function sortBy(key) {
    S.sort = S.sort.key === key ? { key, dir: -S.sort.dir } : { key, dir: 1 };
    setPref('sort', S.sort.key); setPref('dir', String(S.sort.dir));
    renderList();
  }

  function paintChrome() {
    root.classList.toggle('fx-comfy', S.comfy);
    root.classList.toggle('fx-tiles', S.view === 'tiles');
    bView.title = bView.ariaLabel = S.view === 'list' ? t('files.fx.view_tiles') : t('files.fx.view_list');
    bView.replaceChildren(icon(S.view === 'list' ? 'grid' : 'list'));
    bHidden.replaceChildren(icon(S.hidden ? 'eye' : 'eye-off'));
    bHidden.title = bHidden.ariaLabel = S.hidden ? t('files.fx.hidden_hide') : t('files.fx.hidden_show');
    bHidden.setAttribute('aria-pressed', String(S.hidden));
    bComfy.setAttribute('aria-pressed', String(S.comfy));
    bUpload.hidden = bNew.hidden = !canWrite();
    bBack.disabled = S.nav.i <= 0;
    bFwd.disabled = S.nav.i >= S.nav.max;
    bUp.disabled = S.path === '/';
  }

  // ---------- toasts and dialogs ----------
  function toast(text, kind = '', ms = 4500) {
    const n = el('div', { class: `fx-toast ${kind}`.trim(), text, role: kind === 'danger' ? 'alert' : 'status' });
    toasts.append(n);
    if (ms) setTimeout(() => n.remove(), ms);
    return n;
  }
  const fail = (e) => toast(errText(e), 'danger', 7000);

  /** A modal question. Resolves with the typed value (input), true (a plain question) or null (cancelled). */
  function ask({ title, text, label, value = '', ok, danger = false, select, check }) {
    return new Promise((resolve) => {
      const dlg = el('dialog', { class: 'fx-dialog', 'aria-labelledby': 'fx-dlg-title' });
      const msg = el('p', { class: 'fx-dlg-error', role: 'alert', hidden: true });
      const input = label ? el('input', { class: 'input', type: 'text', value, 'aria-label': label, autocomplete: 'off', spellcheck: 'false', maxlength: '255' }) : null;
      const form = el('form', { method: 'dialog' },
        el('h2', { id: 'fx-dlg-title', text: title }),
        text ? el('p', { class: 'fx-dlg-text', text }) : null,
        label ? el('label', { class: 'fx-dlg-label', text: label }, input) : null,
        msg,
        el('div', { class: 'fx-dlg-actions' },
          el('button', { type: 'button', class: 'btn ghost', text: t('files.fx.cancel'), onclick: () => dlg.close('') }),
          el('button', { type: 'submit', class: danger ? 'btn dgo' : 'btn go', text: ok || t('files.fx.ok') })));
      form.addEventListener('submit', async (ev) => {
        ev.preventDefault();
        const v = input ? input.value : true;
        if (check) {
          const problem = await check(v);
          if (problem) { msg.textContent = problem; msg.hidden = false; return; }
        }
        dlg.dataset.value = input ? input.value : '1';
        dlg.close('ok');
      });
      dlg.append(form);
      dlg.addEventListener('close', () => { const done = dlg.returnValue === 'ok'; dlg.remove(); resolve(done ? (input ? dlg.dataset.value : true) : null); });
      root.append(dlg);
      dlg.showModal();
      if (input) {
        input.focus();
        const dot = select === 'name' ? value.lastIndexOf('.') : -1;
        input.setSelectionRange(0, dot > 0 ? dot : value.length);
      }
    });
  }

  // ---------- loading ----------
  let loadToken = 0;
  async function go(place, path, { push = true } = {}) {
    const token = ++loadToken;
    S.loading++;
    try {
      const d = await api(`/api/files/list?${q(place, path)}`);
      if (token !== loadToken) return;
      S.place = d.place; S.path = d.path; S.entries = d.entries; S.writable = d.writable; S.truncated = d.truncated;
      S.sel.clear(); S.anchor = S.cursor = -1; filterIn.value = ''; S.filter = '';
      if (push) {
        S.nav.i++; S.nav.max = S.nav.i;
        history.pushState({ i: S.nav.i }, '', url(S.place, S.path));
      } else if (history.state?.i != null) S.nav.i = history.state.i;
      S.kids.set(key(S.place, S.path), dirsOf(S.entries));
      await openAncestors();
      render();
    } catch (e) {
      if (token !== loadToken) return;
      if (['files.password_required', 'files.host_key_new', 'files.host_key_changed'].includes(e.code)) { location.assign(url(place, path) + '&plain=1'); return; }
      fail(e);
      if (!S.place) { S.place = place; S.path = path; render(); }
    } finally { S.loading--; }
  }
  const reload = () => go(S.place, S.path, { push: false });
  const dirsOf = (entries) => entries.filter((e) => e.openable).map((e) => ({ name: e.name, path: e.path }));
  const key = (p, d) => p + '\n' + d;

  async function openAncestors() {
    S.expanded.add(key(S.place, '/'));
    let built = '';
    for (const part of S.path.split('/').filter(Boolean)) {
      S.expanded.add(key(S.place, built || '/'));
      built += '/' + part;
      if (!S.kids.has(key(S.place, built))) await loadKids(S.place, built);
    }
    if (!S.kids.has(key(S.place, '/'))) await loadKids(S.place, '/');
  }
  async function loadKids(place, path) {
    try { S.kids.set(key(place, path), dirsOf((await api(`/api/files/list?${q(place, path)}`)).entries)); } catch { S.kids.set(key(place, path), []); }
  }

  // ---------- rendering ----------
  function render() {
    paintChrome(); paintCols(); renderCrumbs(); renderTree(); renderList();
  }

  function renderCrumbs() {
    const parts = S.path.split('/').filter(Boolean);
    const items = [crumb(placeName(S.place), S.place, '/', true)];
    let built = '';
    for (const p of parts) { built += '/' + p; items.push(icon('right', 'fx-sep'), crumb(p, S.place, built, false)); }
    crumbs.replaceChildren(...items);
    crumbs.title = t('files.fx.address_hint');
    placeSel.replaceChildren(...S.places.map((p) => el('option', { value: p.id, text: p.key ? t(p.key) : p.name, selected: p.id === S.place })));
    placeSel.hidden = S.places.length < 2;
  }
  function crumb(label, place, path, first) {
    const c = el('button', { type: 'button', class: 'fx-crumb', text: label, 'data-path': path, onclick: (ev) => { ev.stopPropagation(); go(place, path); } });
    if (first) c.prepend(icon('folder'));
    dropTarget(c, () => ({ place, path }));
    return c;
  }
  crumbs.addEventListener('click', (ev) => { if (ev.target === crumbs) editAddress(); });
  crumbs.addEventListener('dblclick', (ev) => { if (ev.target === crumbs || ev.target.closest('.fx-crumb')) editAddress(); });
  function editAddress() {
    const input = el('input', { class: 'input fx-addr', type: 'text', value: S.path, 'aria-label': t('files.fx.address'), spellcheck: 'false' });
    crumbs.replaceChildren(input);
    input.focus(); input.select();
    const finish = (apply) => { const v = input.value.trim(); renderCrumbs(); if (apply && v && v !== S.path) go(S.place, v.startsWith('/') ? v : '/' + v); };
    input.addEventListener('keydown', (ev) => { if (ev.key === 'Enter') finish(true); else if (ev.key === 'Escape') finish(false); });
    input.addEventListener('blur', () => finish(false));
  }

  // the tree: the places, their folders (loaded when opened), and the pinned folders first
  function renderTree() {
    const out = [];
    if (S.pins.length) {
      out.push(el('div', { class: 'fx-tree-h', text: t('files.fx.pinned') }));
      for (const p of S.pins) out.push(node(p.place, p.path, nameOf(p.path) || placeName(p.place), 0, false, 'bookmark'));
      out.push(el('div', { class: 'fx-tree-h', text: t('files.fx.places') }));
    }
    for (const pl of S.places) walk(out, pl.id, '/', 0, placeName(pl.id));
    treeBox.replaceChildren(...out);
    treeBox.querySelector('[aria-current="true"]')?.scrollIntoView({ block: 'nearest' });
  }
  function walk(out, place, path, depth, label) {
    const k = key(place, path), open = S.expanded.has(k), kids = S.kids.get(k);
    out.push(node(place, path, label, depth, true, 'folder', open));
    if (open && kids) for (const c of kids) walk(out, place, c.path, depth + 1, c.name);
  }
  function node(place, path, label, depth, fold, ic, open = false) {
    const here = place === S.place && path === S.path;
    const row = el('div', { class: 'fx-node', role: 'treeitem', 'aria-current': here ? 'true' : false, 'aria-expanded': fold ? String(open) : false, style: false });
    row.style.setProperty('--d', depth);
    const k = key(place, path);
    row.append(
      fold ? el('button', { type: 'button', class: 'fx-fold', tabindex: '-1', 'aria-label': open ? t('files.fx.collapse') : t('files.fx.expand'),
        onclick: async (ev) => { ev.stopPropagation(); if (open) S.expanded.delete(k); else { S.expanded.add(k); if (!S.kids.has(k)) await loadKids(place, path); } renderTree(); } }, icon(open ? 'down' : 'right')) : el('span', { class: 'fx-fold' }),
      icon(ic), el('span', { class: 'fx-node-name', text: label }));
    row.addEventListener('click', () => go(place, path));
    row.addEventListener('contextmenu', (ev) => { ev.preventDefault(); openMenu(nodeItems(place, path), ev.clientX, ev.clientY, row); });
    dropTarget(row, () => ({ place, path }));
    return row;
  }
  function nodeItems(place, path) {
    const pinned = S.pins.some((p) => p.place === place && p.path === path);
    const items = [{ label: t('files.fx.open'), icon: 'folder', run: () => go(place, path) }];
    if (path !== '/' || pinned) items.push({ label: pinned ? t('files.fx.unpin') : t('files.fx.pin'), icon: 'bookmark', run: () => pin(place, path, !pinned) });
    return items;
  }

  function visible() {
    let rows = S.entries.filter((e) => (S.hidden || !e.name.startsWith('.')) && (!S.filter || e.name.toLowerCase().includes(S.filter)));
    const { key: k, dir } = S.sort;
    const cmp = {
      name: (a, b) => collator.compare(a.name, b.name),
      mod: (a, b) => (a.modified < b.modified ? -1 : a.modified > b.modified ? 1 : 0),
      type: (a, b) => collator.compare(typeLabel(a), typeLabel(b)) || collator.compare(a.name, b.name),
      size: (a, b) => a.size - b.size || collator.compare(a.name, b.name),
    }[k];
    rows = rows.slice().sort((a, b) => (a.openable === b.openable ? dir * cmp(a, b) : a.openable ? -1 : 1));      // folders stay first
    return rows;
  }
  const typeLabel = (e) => (e.openable ? t('files.fx.type_folder') : extOf(e.name) ? t('files.fx.type_file', extOf(e.name).toUpperCase()) : t('files.fx.type_plain'));

  function renderList() {
    S.rows = visible();
    for (const th of headBox.children) {
      const on = th.dataset.key === S.sort.key;
      th.setAttribute('aria-sort', on ? (S.sort.dir > 0 ? 'ascending' : 'descending') : 'none');
      th.classList.toggle('on', on);
      th.querySelector('.fx-sorticon').classList.toggle('flip', on && S.sort.dir < 0);
    }
    sortChips.replaceChildren(...['name', 'mod', 'size', 'type'].map((k) => el('button', { type: 'button', class: 'fx-chip' + (S.sort.key === k ? ' on' : ''), 'aria-pressed': String(S.sort.key === k),
      text: t('files.fx.col_' + k) + (S.sort.key === k ? (S.sort.dir > 0 ? ' ↑' : ' ↓') : ''), onclick: () => sortBy(k) })));
    const out = S.rows.map((e, i) => (S.view === 'tiles' ? tile(e, i) : row(e, i)));
    if (!out.length) out.push(el('div', { class: 'fx-empty' }, icon('folder'), el('p', { text: S.filter ? t('files.fx.no_match') : t('files.fx.empty') })));
    bodyBox.className = 'fx-tbody' + (S.view === 'tiles' ? ' fx-grid' : '');
    bodyBox.replaceChildren(...out);
    if (S.truncated) bodyBox.append(el('div', { class: 'fx-note', text: t('files.fx.truncated') }));
    paintSel();
  }
  function row(e, i) {
    const r = el('div', { class: 'fx-row' + (e.name.startsWith('.') ? ' dim' : ''), role: 'row', 'data-i': i, draggable: canWrite() ? 'true' : false },
      el('div', { class: 'fx-c fx-c-name', role: 'gridcell' }, el('span', { class: 'fx-check', 'aria-hidden': 'true' }, icon('check')), icon(e.openable ? 'folder' : 'file', 'fx-ico'),
        el('span', { class: 'fx-name' }, el('span', { class: 'fx-nm', text: e.name, title: e.name }), el('span', { class: 'fx-sub', text: [e.openable ? '' : bytes(e.size), when(e.modified)].filter(Boolean).join(' · ') }))),
      el('div', { class: 'fx-c fx-c-mod', role: 'gridcell', text: when(e.modified) }),
      el('div', { class: 'fx-c fx-c-type', role: 'gridcell', text: typeLabel(e) }),
      el('div', { class: 'fx-c fx-c-size', role: 'gridcell', text: e.openable ? '' : bytes(e.size) }));
    wireEntry(r, e, i);
    return r;
  }
  function tile(e, i) {
    const r = el('div', { class: 'fx-tile' + (e.name.startsWith('.') ? ' dim' : ''), role: 'row', 'data-i': i, draggable: canWrite() ? 'true' : false },
      el('span', { class: 'fx-check', 'aria-hidden': 'true' }, icon('check')), icon(e.openable ? 'folder' : 'file', 'fx-ico-big'), el('span', { class: 'fx-nm', text: e.name, title: e.name }));
    wireEntry(r, e, i);
    return r;
  }
  function wireEntry(r, e, i) {
    r.addEventListener('contextmenu', (ev) => {
      ev.preventDefault();
      if (!S.sel.has(e.path)) { S.sel = new Set([e.path]); S.anchor = S.cursor = i; paintSel(); }
      openMenu(entryItems(), ev.clientX, ev.clientY, r);
    });
    r.addEventListener('dragstart', (ev) => {
      if (!S.sel.has(e.path)) { S.sel = new Set([e.path]); paintSel(); }
      ev.dataTransfer.setData('application/x-fx', JSON.stringify({ place: S.place, paths: [...S.sel] }));
      ev.dataTransfer.effectAllowed = 'copyMove';
    });
    if (e.openable) dropTarget(r, () => ({ place: S.place, path: e.path }));
    // a long press on a touch screen starts a selection; in a selection a tap chooses and unchooses
    let timer = null, longPressed = false;
    r.addEventListener('touchstart', () => { longPressed = false; timer = setTimeout(() => { longPressed = true; toggle(e, i); navigator.vibrate?.(10); }, 480); }, { passive: true });
    for (const n of ['touchend', 'touchmove', 'touchcancel']) r.addEventListener(n, () => clearTimeout(timer), { passive: true });
    r.addEventListener('click', (ev) => {
      if (longPressed) { longPressed = false; return; }
      if (ev.target.closest('.fx-check')) { toggle(e, i); return; }
      if (ev.shiftKey && S.anchor >= 0) range(i);
      else if (ev.ctrlKey || ev.metaKey) toggle(e, i);
      else if (S.touch && S.sel.size === 0) { open(e); return; }
      else if (S.touch) toggle(e, i);
      else { S.sel = new Set([e.path]); S.anchor = S.cursor = i; }
      paintSel();
    });
    r.addEventListener('dblclick', () => { if (!S.touch) open(e); });
  }
  function toggle(e, i) { if (S.sel.has(e.path)) S.sel.delete(e.path); else S.sel.add(e.path); S.anchor = S.cursor = i; paintSel(); }
  function range(i) {
    const [a, b] = [Math.min(S.anchor, i), Math.max(S.anchor, i)];
    S.sel = new Set(S.rows.slice(a, b + 1).map((x) => x.path));
    S.cursor = i;
  }
  const chosen = () => S.rows.filter((e) => S.sel.has(e.path));

  function paintSel() {
    for (const r of bodyBox.children) {
      if (r.dataset.i == null) continue;
      const on = S.sel.has(S.rows[r.dataset.i]?.path);
      r.classList.toggle('sel', on);
      r.setAttribute('aria-selected', String(on));
      r.classList.toggle('cur', Number(r.dataset.i) === S.cursor);
    }
    root.classList.toggle('fx-picking', S.sel.size > 0);
    const files = chosen().filter((e) => !e.openable);
    const total = files.reduce((n, e) => n + e.size, 0);
    const shown = S.rows.length, all = S.entries.length;
    status.replaceChildren(
      el('span', { text: S.sel.size ? t('files.fx.n_selected', S.sel.size) + (files.length ? ` · ${bytes(total)}` : '') : t('files.fx.n_items', shown) + (shown < all ? ` (${t('files.fx.of_n', all)})` : '') }),
      el('span', { class: 'fx-status-r', text: `${placeName(S.place)}${S.writable ? '' : ' · ' + t('files.fx.read_only')}` }));
    paintPill();
  }
  function paintPill() {
    const n = S.sel.size;
    pill.hidden = !(n > 0 && phone());
    if (pill.hidden) return;
    pill.replaceChildren(el('span', { class: 'fx-pill-n', text: t('files.fx.n_selected', n) }),
      ...entryItems().filter((i) => i.pill).map((i) => btn(i.icon, i.label, () => i.run(), i.danger ? 'dgo-i' : '')),
      btn('more', t('files.fx.more'), (ev) => { const r = ev.currentTarget.getBoundingClientRect(); openMenu(entryItems(), r.left, r.top - 8, ev.currentTarget, true); }),
      btn('x', t('files.fx.clear'), () => { S.sel.clear(); paintSel(); }));
  }

  // ---------- actions ----------
  function open(e) {
    if (e.openable) return go(S.place, e.path);
    const k = kindOf(e);
    const target = k === 'image' || k === 'media' ? '/files/view' : k === 'text' && e.size <= 1048576 ? '/files/edit' : '/files/entry';
    location.assign(`${target}?${q(S.place, e.path)}`);
  }
  function entryItems() {
    const sel = chosen(), one = sel.length === 1 ? sel[0] : null, w = canWrite(), any = sel.length > 0;
    const items = [];
    if (one) items.push({ label: t('files.fx.open'), icon: one.openable ? 'folder' : 'eye', run: () => open(one) });
    if (one && !one.openable) items.push({ label: t('files.fx.download'), icon: 'download', pill: true, run: () => download(one) });
    items.push({ label: t('files.fx.cut'), icon: 'arrows', disabled: !w || !any, pill: true, run: () => clipSet('cut') });
    items.push({ label: t('files.fx.copy'), icon: 'copy', disabled: !any, pill: true, run: () => clipSet('copy') });
    items.push({ label: t('files.fx.paste'), icon: 'inbox', disabled: !w || !S.clip, run: () => paste(one?.openable ? one.path : S.path) });
    items.push({ sep: true });
    items.push({ label: t('files.fx.rename'), icon: 'edit', disabled: !w || !one, key: 'F2', run: () => rename(one) });
    items.push({ label: t('files.fx.delete'), icon: 'trash', disabled: !w || !any, danger: true, pill: true, key: 'Del', run: () => remove(sel) });
    items.push({ sep: true });
    items.push({ label: t('files.fx.copy_path'), icon: 'copy', disabled: !one, run: () => copyPath(one) });
    if (one?.openable) { const p = S.pins.some((x) => x.place === S.place && x.path === one.path); items.push({ label: p ? t('files.fx.unpin') : t('files.fx.pin'), icon: 'bookmark', run: () => pin(S.place, one.path, !p) }); }
    items.push({ label: t('files.fx.properties'), icon: 'info', disabled: !any, run: () => properties(sel) });
    items.push({ sep: true });
    items.push(...newItems());
    return items;
  }
  function newItems() {
    const w = canWrite();
    return [
      { label: t('files.fx.new_file'), icon: 'file', disabled: !w, run: () => newFile() },
      { label: t('files.fx.new_folder'), icon: 'folder', disabled: !w, run: () => newFolder() },
      { label: t('files.fx.upload'), icon: 'upload', disabled: !w, run: () => fileIn.click() },
    ];
  }
  const emptyItems = () => [
    { label: t('files.fx.paste'), icon: 'inbox', disabled: !canWrite() || !S.clip, run: () => paste(S.path) },
    { sep: true }, ...newItems(), { sep: true }, { label: t('files.fx.refresh'), icon: 'refresh', run: () => reload() },
  ];

  function download(e) {
    const a = el('a', { href: `/api/files/download?${q(S.place, e.path)}`, download: e.name });
    document.body.append(a); a.click(); a.remove();
  }
  async function copyPath(e) {
    try { await navigator.clipboard.writeText(e.path); toast(t('files.fx.path_copied')); } catch { toast(e.path, '', 8000); }
  }
  function clipSet(mode) {
    S.clip = { mode, place: S.place, paths: [...S.sel] };
    for (const r of bodyBox.children) r.classList.toggle('cut', mode === 'cut' && S.sel.has(S.rows[r.dataset.i]?.path));
    toast(t(mode === 'cut' ? 'files.fx.cut_n' : 'files.fx.copied_n', S.sel.size));
  }
  async function paste(dir) { if (S.clip) await transfer(S.clip.place, S.clip.paths, S.place, dir, S.clip.mode === 'cut'); if (S.clip?.mode === 'cut') S.clip = null; }

  /** Copy or move: the server makes a job; it is followed here until it ends. */
  async function transfer(fromPlace, paths, toPlace, toDir, move) {
    if (move && fromPlace === toPlace && paths.every((p) => parentOf(p) === toDir)) return;
    try {
      const { job } = await api('/api/files/copy', { place: fromPlace, paths, targetPlace: toPlace, targetDir: toDir, move, overwrite: false });
      await follow(job, t(move ? 'files.fx.moving' : 'files.fx.copying'));
    } catch (e) { fail(e); }
    await refreshAfter();
  }
  async function follow(job, label) {
    const n = toast(label, '', 0);
    try {
      for (;;) {
        const j = await api(`/api/files/job?id=${job}`);
        n.textContent = j.total ? `${label} ${j.done}/${j.total}` : label;
        if (j.state === 'failed') throw { code: j.error ? (j.error.includes('.') ? j.error : 'files.' + j.error) : 'files.failed' };
        if (j.state === 'cancelled') { toast(t('files.fx.cancelled'), 'warn'); return; }
        if (j.state === 'done' || j.state === 'ok') {
          if (j.skippedExisting) toast(t('files.fx.skipped', j.skippedExisting), 'warn', 7000);
          return;
        }
        await new Promise((r) => setTimeout(r, 350));
      }
    } finally { n.remove(); }
  }
  async function refreshAfter() {
    S.kids.clear();
    await go(S.place, S.path, { push: false });
  }

  async function rename(e) {
    const name = await ask({ title: t('files.fx.rename'), label: t('files.fx.name'), value: e.name, ok: t('files.fx.rename'), select: 'name',
      check: async (v) => {
        v = v.trim();
        if (!v || v === e.name) return v ? t('files.fx.same_name') : t('files.fx.name_required');
        try { await api('/api/files/rename', { place: S.place, path: e.path, name: v, overwrite: false }); return null; } catch (x) { return x.code === 'stepup.needed' ? '' : errText(x); }
      } });
    if (name != null) await refreshAfter();
  }
  async function newFolder() {
    const name = await ask({ title: t('files.fx.new_folder'), label: t('files.fx.name'), ok: t('files.fx.create'),
      check: async (v) => { v = v.trim(); if (!v) return t('files.fx.name_required'); try { await api('/api/files/mkdir', { place: S.place, dir: S.path, name: v }); return null; } catch (x) { return errText(x); } } });
    if (name != null) await refreshAfter();
  }
  async function newFile() {
    const name = await ask({ title: t('files.fx.new_file'), label: t('files.fx.name'), ok: t('files.fx.create'), value: '',
      check: async (v) => { v = v.trim(); if (!v) return t('files.fx.name_required'); try { await sendFile(new File([], v), S.place, S.path, false); return null; } catch (x) { return errText(x); } } });
    if (name != null) await refreshAfter();
  }
  async function remove(sel) {
    const folders = sel.some((e) => e.openable);
    const text = sel.length === 1 ? t('files.fx.delete_one', sel[0].name) : t('files.fx.delete_many', sel.length);
    const yes = await ask({ title: t('files.fx.delete'), text: text + ' ' + (folders ? t('files.fx.delete_folders') : '') + ' ' + t('files.fx.delete_final'), ok: t('files.fx.delete'), danger: true });
    if (!yes) return;
    try {
      const { job } = await api('/api/files/delete', { place: S.place, paths: sel.map((e) => e.path), recursive: folders });
      await follow(job, t('files.fx.deleting'));
    } catch (e) { fail(e); }
    await refreshAfter();
  }
  async function pin(place, path, on) {
    try { await api('/api/files/pin', { place, path, pinned: on }); S.pins = await api('/api/files/pins'); renderTree(); } catch (e) { fail(e); }
  }
  function properties(sel) {
    const one = sel.length === 1 ? sel[0] : null;
    const rows = one
      ? [[t('files.fx.name'), one.name], [t('files.fx.path'), one.path], [t('files.fx.type'), typeLabel(one)], [t('files.fx.size'), one.openable ? '' : `${bytes(one.size)} (${one.size.toLocaleString(lang)} B)`], [t('files.fx.modified'), when(one.modified)], [t('files.fx.place'), placeName(S.place)]]
      : [[t('files.fx.items'), String(sel.length)], [t('files.fx.size'), bytes(sel.filter((e) => !e.openable).reduce((n, e) => n + e.size, 0))], [t('files.fx.place'), placeName(S.place)]];
    const dl = el('dl', { class: 'fx-facts' }, rows.filter((r) => r[1]).flatMap(([k, v]) => [el('dt', { text: k }), el('dd', { text: v })]));
    const dlg = el('dialog', { class: 'fx-dialog' }, el('h2', { text: t('files.fx.properties') }), dl,
      el('div', { class: 'fx-dlg-actions' }, el('button', { type: 'button', class: 'btn go', text: t('files.fx.close'), onclick: () => dlg.close() })));
    dlg.addEventListener('close', () => dlg.remove());
    root.append(dlg); dlg.showModal();
  }

  // ---------- upload ----------
  function sendFile(file, place, dir, overwrite, onProgress) {
    return new Promise((resolve, reject) => {
      const x = new XMLHttpRequest();
      x.open('POST', `/api/files/upload?place=${encodeURIComponent(place)}&dir=${encodeURIComponent(dir)}&name=${encodeURIComponent(file.name)}${overwrite ? '&overwrite=1' : ''}`);
      x.setRequestHeader('X-Base', '1');
      if (onProgress) x.upload.addEventListener('progress', (ev) => ev.lengthComputable && onProgress(ev.loaded / ev.total));
      x.addEventListener('load', () => {
        if (x.status >= 200 && x.status < 300) { resolve(); return; }
        let code = 'files.failed';
        try { code = JSON.parse(x.responseText).error || code; } catch { /* no JSON */ }
        if (code === 'stepup.needed') stepUp('upload', null);
        reject({ code });
      });
      x.addEventListener('error', () => reject({ code: 'files.connection_lost' }));
      x.send(file);
    });
  }
  async function upload(files, dir = S.path) {
    if (!files.length || !canWrite()) return;
    const guard = (ev) => { ev.preventDefault(); ev.returnValue = ''; };
    addEventListener('beforeunload', guard);
    const n = toast('', '', 0);
    let done = 0;
    try {
      for (const f of files) {
        const label = t('files.fx.uploading', f.name);
        const show = (p) => { n.textContent = `${label} ${Math.round(p * 100)}% (${done + 1}/${files.length})`; };
        show(0);
        try { await sendFile(f, S.place, dir, false, show); done++; } catch (e) {
          if (e.code === 'files.exists') {
            if (await ask({ title: t('files.fx.replace_title'), text: t('files.fx.replace_text', f.name), ok: t('files.fx.replace') })) { try { await sendFile(f, S.place, dir, true, show); done++; } catch (x) { fail(x); } }
          } else { fail(e); if (e.code === 'stepup.needed') return; }
        }
      }
    } finally { n.remove(); removeEventListener('beforeunload', guard); }
    if (done) toast(t('files.fx.uploaded', done));
    await refreshAfter();
  }

  // ---------- drag and drop ----------
  function dropTarget(node, where) {
    node.addEventListener('dragover', (ev) => {
      if (!canWrite()) return;
      const types = ev.dataTransfer.types;
      if (types.includes('application/x-fx') || types.includes('Files')) { ev.preventDefault(); ev.stopPropagation(); ev.dataTransfer.dropEffect = ev.ctrlKey || ev.altKey ? 'copy' : 'move'; node.classList.add('drop'); }
    });
    node.addEventListener('dragleave', () => node.classList.remove('drop'));
    node.addEventListener('drop', async (ev) => {
      node.classList.remove('drop');
      if (!canWrite()) return;
      ev.preventDefault(); ev.stopPropagation();
      const { place, path } = where();
      const own = ev.dataTransfer.getData('application/x-fx');
      if (own) {
        const d = JSON.parse(own);
        if (d.paths.includes(path)) return;
        await transfer(d.place, d.paths, place, path, !(ev.ctrlKey || ev.altKey));
      } else if (ev.dataTransfer.files.length && place === S.place) await upload([...ev.dataTransfer.files], path);
    });
  }
  dropTarget(listBox, () => ({ place: S.place, path: S.path }));

  // ---------- the context menu ----------
  let menu = null, menuFrom = null;
  function closeMenu() { if (menu) { menu.remove(); menu = null; menuFrom?.focus?.({ preventScroll: true }); menuFrom = null; } }
  function openMenu(items, x, y, from, above = false) {
    closeMenu();
    menuFrom = from;
    menu = el('div', { class: 'fx-menu', role: 'menu' });
    for (const it of items) {
      if (it.sep) { menu.append(el('div', { class: 'fx-sep-h', role: 'separator' })); continue; }
      menu.append(el('button', { type: 'button', role: 'menuitem', class: 'fx-mi' + (it.danger ? ' danger' : ''), disabled: it.disabled, onclick: () => { closeMenu(); it.run(); } },
        icon(it.icon), el('span', { class: 'grow', text: it.label }), it.key ? el('kbd', { text: it.key }) : null));
    }
    root.append(menu);
    const r = menu.getBoundingClientRect();
    menu.style.left = Math.max(8, Math.min(x, innerWidth - r.width - 8)) + 'px';
    menu.style.top = Math.max(8, above ? y - r.height : Math.min(y, innerHeight - r.height - 8)) + 'px';
    menu.querySelector('button:not(:disabled)')?.focus();
  }
  document.addEventListener('pointerdown', (ev) => { if (menu && !menu.contains(ev.target)) closeMenu(); }, true);
  addEventListener('blur', closeMenu);
  addEventListener('resize', () => { closeMenu(); paintPill(); });
  bodyBox.addEventListener('contextmenu', (ev) => { if (ev.target === bodyBox || ev.target.closest('.fx-empty')) { ev.preventDefault(); S.sel.clear(); paintSel(); openMenu(emptyItems(), ev.clientX, ev.clientY, listBox); } });
  bodyBox.addEventListener('click', (ev) => { if (ev.target === bodyBox && S.sel.size) { S.sel.clear(); paintSel(); } });

  // ---------- keys ----------
  document.addEventListener('keydown', (ev) => {
    if (menu) {
      const items = [...menu.querySelectorAll('button:not(:disabled)')], at = items.indexOf(document.activeElement);
      if (ev.key === 'Escape') { ev.preventDefault(); closeMenu(); }
      else if (ev.key === 'ArrowDown') { ev.preventDefault(); items[(at + 1) % items.length]?.focus(); }
      else if (ev.key === 'ArrowUp') { ev.preventDefault(); items[(at - 1 + items.length) % items.length]?.focus(); }
      return;
    }
    if (document.querySelector('dialog[open]') || ev.target.closest('input, textarea, select') || !root.contains(ev.target) && ev.target !== document.body) {
      if (ev.target === filterIn && ev.key === 'Escape') { filterIn.value = ''; S.filter = ''; renderList(); listBox.focus(); }
      return;
    }
    const mod = ev.ctrlKey || ev.metaKey, n = S.rows.length;
    const moveTo = (i) => {
      i = Math.max(0, Math.min(n - 1, i));
      if (ev.shiftKey) { if (S.anchor < 0) S.anchor = Math.max(S.cursor, 0); range(i); } else { S.sel = new Set([S.rows[i].path]); S.anchor = i; }
      S.cursor = i; paintSel();
      bodyBox.querySelector(`[data-i="${i}"]`)?.scrollIntoView({ block: 'nearest' });
    };
    const sel = chosen();
    switch (true) {
      case ev.key === 'ArrowDown' && n > 0: ev.preventDefault(); moveTo(S.cursor + 1); break;
      case ev.key === 'ArrowUp' && n > 0: ev.preventDefault(); moveTo(S.cursor < 0 ? 0 : S.cursor - 1); break;
      case ev.key === 'Home' && n > 0: ev.preventDefault(); moveTo(0); break;
      case ev.key === 'End' && n > 0: ev.preventDefault(); moveTo(n - 1); break;
      case ev.key === 'Enter' && sel.length === 1: ev.preventDefault(); open(sel[0]); break;
      case ev.key === 'Backspace': ev.preventDefault(); if (S.path !== '/') go(S.place, parentOf(S.path)); break;
      case ev.key === 'Delete' && sel.length > 0 && canWrite(): ev.preventDefault(); remove(sel); break;
      case ev.key === 'F2' && sel.length === 1 && canWrite(): ev.preventDefault(); rename(sel[0]); break;
      case mod && ev.key.toLowerCase() === 'a': ev.preventDefault(); S.sel = new Set(S.rows.map((e) => e.path)); S.anchor = 0; paintSel(); break;
      case mod && ev.key.toLowerCase() === 'c' && sel.length > 0: ev.preventDefault(); clipSet('copy'); break;
      case mod && ev.key.toLowerCase() === 'x' && sel.length > 0 && canWrite(): ev.preventDefault(); clipSet('cut'); break;
      case mod && ev.key.toLowerCase() === 'v' && S.clip && canWrite(): ev.preventDefault(); paste(sel.length === 1 && sel[0].openable ? sel[0].path : S.path); break;
      case mod && ev.key.toLowerCase() === 'f': ev.preventDefault(); filterIn.focus(); break;
      case ev.key === 'Escape': if (S.sel.size) { S.sel.clear(); paintSel(); } break;
      default:
    }
  });

  // ---------- start ----------
  addEventListener('popstate', (ev) => {
    const p = new URLSearchParams(location.search);
    S.nav.i = ev.state?.i ?? 0;
    go(p.get('place') || S.place, p.get('path') || '/', { push: false });
  });

  (async () => {
    paintChrome();
    try {
      const [pl, pins] = await Promise.all([api('/api/files/places'), api('/api/files/pins')]);
      S.places = pl.places; S.write = pl.write; S.pins = pins;
    } catch (e) { fail(e); return; }
    const p = new URLSearchParams(location.search);
    history.replaceState({ i: 0 }, '');
    await go(p.get('place') || S.places[0]?.id || '', p.get('path') || '/', { push: false });
    // a change that waited for the proof of the person is done now (a stored request, at most two minutes old)
    try {
      const pending = JSON.parse(sessionStorage.getItem('files.pending') || 'null');
      sessionStorage.removeItem('files.pending');
      if (pending && Date.now() - pending.at < 120000) {
        if (pending.body === null) toast(t('files.fx.retry'));
        else { await api(pending.path, pending.body); toast(t('files.fx.done')); await refreshAfter(); }
      }
    } catch (e) { fail(e); }
    listBox.focus({ preventScroll: true });
  })();
})();
