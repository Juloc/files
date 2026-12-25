// FilesPage.js: the scripted file explorer (decisions 16 and 24; PAGE-01 names the file explorer as a workspace that is script by nature). The server writes the first state, the whole explorer as plain
// pages and forms; this script takes the page over when it runs and builds the explorer of UI rules E2 to E5: tabs, a command bar, the address bar, a navigation pane, the details view, a details pane,
// a status bar and the start page, with the action pill and bottom sheet on a phone. Selection, context menu, keys, drag and drop, upload with progress and the jobs of copy, move and delete are as before. Every change goes through the JSON doors of ExplorerDoors, which ask the same services as the pages (step-up, the switch, the history, the limits are theirs).
// Plain module, no library (CODE-06). No markup is ever made from text (SEC-05): nodes are built with createElement and textContent only. Words come from data-t-* attributes the server wrote (I18N-01).
import { isCut, placeBar } from './BarKeys.js';

(() => {
  const root = document.getElementById('fx');
  if (root?.dataset.plain) placeBar();
  if (!root || root.dataset.fx !== '1' || root.dataset.plain) return;     // a refusal of the place (no logon yet, a changed key, a place that does not exist) is shown by the server's own card; the script asks for a logon in a dialog

  const lang = document.documentElement.lang || 'en';
  const DENSITY = document.documentElement.dataset.density || 'compact';
  const TEXTS = {};
  for (const a of root.attributes) if (a.name.startsWith('data-t-')) TEXTS[a.name.slice(7)] = a.value;
  const t = (key, ...args) => (TEXTS[key.replace(/[._]/g, '-')] ?? key).replace(/\{(\d)\}/g, (_, i) => String(args[i] ?? ''));
  const ICONS = root.dataset.icons;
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
  // how the person looks at their files belongs to the account (decision 116): the server wrote what it knows, a change is sent a moment later; what an account has never chosen is still read from this browser
  const LOOK = JSON.parse(root.dataset.look || '{}'), OF_ACCOUNT = ['view', 'sort', 'dir', 'pane', 'nav', 'fav', 'comfy', 'hidden', 'cols'], waitingLook = new Map();
  let lookTimer = null;
  const sendLook = () => { clearTimeout(lookTimer); for (const [key, value] of waitingLook) fetch('/api/files/look', { method: 'POST', credentials: 'same-origin', keepalive: true, headers: { 'X-Base': '1', 'Content-Type': 'application/json' }, body: JSON.stringify({ key, value }) }).catch(() => { /* this browser has it all the same */ }); waitingLook.clear(); };
  addEventListener('pagehide', sendLook);
  const pref = (k, d) => { if (k in LOOK) return LOOK[k]; try { return localStorage.getItem('files.' + k) ?? d; } catch { return d; } };
  const setPref = (k, v) => { if (OF_ACCOUNT.includes(k) && LOOK[k] !== v) { LOOK[k] = v; waitingLook.set(k, v); clearTimeout(lookTimer); lookTimer = setTimeout(sendLook, 600); } try { localStorage.setItem('files.' + k, v); } catch { /* storage may be off: the choice then lasts until reload */ } };
  const isDrive = (id) => !!id?.startsWith('drive-');      // a Google Drive: each connected account is a place of its own that can only be read, no machine (decisions 78 and 128)
  const [KEY_CTRL, KEY_DEL] = lang.startsWith('de') ? ['Strg', 'Entf'] : ['Ctrl', 'Del'];          // as they stand on the person's keyboard
  const MANAGE = '/drive/connect?manage=1';
  // Google is never shown in a frame, and this page often stands in one (a window of the JulOS desk): connecting and managing always run in a window of their own (decision 108), which says on the channel when something changed
  const driveWindow = () => { S.drivePending = true; window.open(MANAGE, '_blank'); };
  const nameOf = (p) => p.slice(p.lastIndexOf('/') + 1);
  const parentOf = (p) => (p.lastIndexOf('/') <= 0 ? '/' : p.slice(0, p.lastIndexOf('/')));
  const join = (dir, name) => (dir === '/' ? '' : dir) + '/' + name;
  const extOf = (n) => { const i = n.lastIndexOf('.'); return i > 0 && i < n.length - 1 ? n.slice(i + 1).toLowerCase() : ''; };
  // a size of -1 is not known before the file is opened (a Google document): nothing is shown for it, also not in a sum
  const sum = (list) => (list.some((e) => e.size < 0) ? -1 : list.reduce((s, e) => s + e.size, 0));
  const num = (n) => n.toLocaleString(lang);
  const bytes = (n) => {
    if (n < 0) return '';
    if (n < 1000) return `${n} B`;
    const u = ['kB', 'MB', 'GB', 'TB'];          // steps of 1000, as base writes a size (Html.Bytes)
    let v = n / 1000, i = 0;
    while (v >= 1000 && i < u.length - 1) { v /= 1000; i++; }
    return `${v.toLocaleString(lang, { maximumFractionDigits: v < 10 ? 1 : 0 })} ${u[i]}`;
  };
  const dateFmt = new Intl.DateTimeFormat(lang, { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' });
  const when = (iso) => { const d = new Date(iso); return d.getFullYear() < 1980 ? '' : dateFmt.format(d); };
  const collator = new Intl.Collator(lang, { numeric: true, sensitivity: 'base' });
  const url = (place, path) => `/files?place=${encodeURIComponent(place)}&path=${encodeURIComponent(path)}`;
  const q = (place, path) => `place=${encodeURIComponent(place)}&path=${encodeURIComponent(path)}`;

  const IMAGE = new Set(['png', 'jpg', 'jpeg', 'gif', 'webp', 'avif']);
  const MEDIA = new Set(['mp4', 'webm', 'mp3', 'ogg', 'wav', 'flac', 'm4a', 'pdf', 'docx', 'xlsx']);      // what the viewer shows
  const TEXTY = new Set(['txt', 'md', 'markdown', 'json', 'yaml', 'yml', 'xml', 'csv', 'log', 'ini', 'conf', 'cfg', 'toml', 'sh', 'js', 'mjs', 'ts', 'css', 'html', 'htm', 'py', 'cs', 'java', 'c', 'h', 'cpp', 'go', 'rs', 'sql', 'env', 'properties', 'gitignore', 'svg', 'tsv', 'rst', 'tex']);
  // pictures get a thumbnail from the thumb door; other well-known types a coloured badge with the extension (the colours are in FilesPage.css); anything else keeps the grey icon
  const THUMB = new Set(['jpg', 'jpeg', 'png', 'gif', 'webp']);
  const BADGE = { pdf: 'pdf', zip: 'arc', '7z': 'arc', rar: 'arc', tar: 'arc', gz: 'arc', txt: 'txt', md: 'md', doc: 'doc', docx: 'doc', xls: 'xls', xlsx: 'xls', csv: 'xls', mp4: 'vid', mov: 'vid', mkv: 'vid', mp3: 'aud', wav: 'aud', flac: 'aud' };
  const badgeOf = (name) => BADGE[extOf(name)] ?? '';
  const thumbOf = (e) => !e.openable && THUMB.has(extOf(e.name));
  const thumbUrl = (place, path) => `/api/files/thumb?${q(place, path)}`;
  const kindOf = (e) => (e.openable ? 'folder' : IMAGE.has(extOf(e.name)) ? 'image' : MEDIA.has(extOf(e.name)) ? 'media' : TEXTY.has(extOf(e.name)) ? 'text' : 'file');

  // ---------- state ----------
  // a tab is a place and a path, or the start page (place ''): they live in this browser only (decision 24), each with its own back and forward stacks
  const START = { place: '', path: '' };
  const isStart = (l) => !l.place;
  // the views that are no folder (decision 51): the recycle bin and the list of shared links live in a tab as a pseudo place
  const BIN = '#trash', LINKS = '#links';
  const specialOf = (l) => (l.place === BIN ? 'trash' : l.place === LINKS ? 'links' : '');
  const savedTabs = (() => { try { return JSON.parse(pref('tabs', 'null')); } catch { return null; } })();
  const S = {
    places: [], write: false, place: '', path: '/', entries: [], writable: false, truncated: false, previewMb: 0,
    sel: new Set(), anchor: -1, cursor: -1, rows: [],
    sort: { key: pref('sort', 'name'), dir: Number(pref('dir', '1')) },
    filter: '', found: null, view: ((v) => (v === 'list' && !LOOK.view && pref('view2', '') !== '1' ? 'details' : v))(pref('view', 'details')), comfy: pref('comfy', '0') === '1', hidden: pref('hidden', '0') === '1',
    nav: pref('nav', '1') === '1',
    pane: pref('pane', pref('details', '0') === '1' ? 'details' : 'none'),      // the saved choice of the wide screen: 'none', 'details' or 'preview' (never two at once)
    overKind: 'details',
    favOpen: pref('fav', '1') === '1', searching: false,
    clip: null, pins: [], released: [], loading: 0, bin: { items: [], sel: new Set() }, links: [], linkMap: new Map(),
    tabs: [], tab: 0, startData: null, julos: true, usage: new Map(), asking: new Set(),      // julos: JulOS decides the machines (no "add a machine" without a mode answer); usage: what each machine said about its space (undefined: not asked yet)
    expanded: new Set(), kids: new Map(),        // the tree: open nodes and the folders each has loaded
    cols: JSON.parse(pref('cols', '{"mod":160,"type":130,"size":96}')),
    touch: false,        // set by every pointerdown from the input's own type, never from a media query
  };
  // touch is decided per input, not by the media query: a browser may report (hover: none) while a mouse is used (user test F04)
  const isTouchPointer = (type) => type === 'touch';
  document.addEventListener('pointerdown', (ev) => { if (ev.pointerType) S.touch = isTouchPointer(ev.pointerType); }, true);
  const phone = () => matchMedia('(max-width: 899px)').matches;          // where base's side menu ends (decision 130)
  // below 1100 px the details are an overlay: they open only by the button or Properties and close with the folder; the saved choice (S.details) is for the wide screen alone (decision 55)
  const overlay = () => !phone() && matchMedia('(max-width: 1100px)').matches;
  // the pane of the wide screen: 'none', 'details' or 'preview'; a phone has none (its Properties is a small dialog, decision 61)
  const paneKind = () => (phone() ? 'none' : overlay() ? (S.detOver ? S.overKind : 'none') : S.pane);
  const detailsOn = () => paneKind() !== 'none';
  const setPane = (kind) => { if (overlay()) { S.detOver = kind !== 'none'; if (kind !== 'none') S.overKind = kind; } else { S.pane = kind; setPref('pane', kind); } if (S.ready && !atStart() && thMade.hidden === showsMade()) renderList(); };
  const setNav = (on) => { S.nav = on; setPref('nav', on ? '1' : '0'); paintChrome(); };
  const placeName = (id) => { const p = S.places.find((x) => x.id === id); return p ? (p.key ? t(p.key) : p.name) : id; };
  // Drive's "Shared with me" has a fixed name in a path (DriveShared.cs); every name taken from a path or an entry of a list goes through here
  const SHARED = '/~shared-with-me';
  const partsOf = (place, path) => path.split('/').filter(Boolean).map((p, i) => (i === 0 && isDrive(place) && '/' + p === SHARED ? t('files.drive.shared_with_me') : p));
  const titleOf = (place, path) => partsOf(place, path).at(-1) ?? '';
  const named = (place, entries) => (isDrive(place) ? entries.map((e) => (e.path === SHARED ? { ...e, name: titleOf(place, e.path) } : e)) : entries);
  const canWrite = () => S.writable && !atStart() && !S.waits;
  // "no folder is open": the start page and the two views; atHome is the start page alone
  const atStart = () => { const l = S.tabs[S.tab] ?? START; return isStart(l) || !!specialOf(l); };
  const atHome = () => isStart(S.tabs[S.tab] ?? START);
  const viewNow = () => specialOf(S.tabs[S.tab] ?? START);

  // ---------- the doors ----------
  async function api(path, body, method, signal) {
    const post = body !== undefined;
    const init = { method: method ?? (post ? 'POST' : 'GET'), credentials: 'same-origin', headers: post ? { 'X-Base': '1', 'Content-Type': 'application/json' } : method ? { 'X-Base': '1' } : {} };
    if (post) init.body = JSON.stringify(body);
    if (signal) init.signal = signal;
    let r;
    try { r = await fetch(path, init); } catch { throw { code: signal?.aborted ? 'files.left' : 'files.connection_lost' }; }
    let data = null;
    try { data = await r.json(); } catch { if (signal?.aborted) throw { code: 'files.left' }; /* else an answer without JSON body */ }
    if (!r.ok) {
      const code = data?.error ?? 'files.failed';
      throw { code, status: r.status, fields: data?.fields };
    }
    return data;
  }
  const errText = (e) => {
    const key = 'err-' + String(e.code || 'files.failed').replace(/[._]/g, '-');
    return TEXTS[key] ?? TEXTS['err-files-failed'] ?? e.code;
  };

  // ---------- parts of the page ----------
  const treeBox = el('nav', { class: 'fx-tree', 'aria-label': t('files.fx.tree') });
  const listBox = el('div', { class: 'fx-list', tabindex: '0', role: 'grid', 'aria-label': t('files.fx.list'), 'aria-multiselectable': 'true' });
  // the list is base's explorer table (draft 2A), written by this script in base's classes; tiles and the compact list stand in the same box
  const headRow = el('tr');
  const tbody = el('tbody');
  const bodyBox = el('div', { class: 'fx-tbody' });
  const rowsOf = () => bodyBox.querySelectorAll('[data-i]');
  const startBox = el('div', { class: 'fx-start' });
  const detailsBox = el('aside', { class: 'card pad stack fx-details', 'aria-label': t('files.fx.details'), hidden: true });
  const statusRow = el('div', { class: 'table-foot-row' });
  const status = el('div', { class: 'table-foot', role: 'status' }, statusRow);
  const panel = el('div', { class: 'panel table-panel t-explorer has-select' }, el('div', { class: 'table-wrap' }, el('table', { class: 'table rich', 'aria-label': t('files.fx.list') }, el('thead', {}, headRow), tbody)));
  const crumbs = el('nav', { class: 'crumbs fx-crumbs', 'aria-label': t('files.fx.path') });
  const tabsRow = el('div', { class: 'fx-tabs', role: 'tablist', 'aria-label': t('files.fx.tabs_title') });
  const toasts = el('div', { class: 'fx-toasts', 'aria-live': 'polite' });
  const pill = el('div', { class: 'fx-pill', hidden: true });
  // the phone's paste bar (decision 53): after cut or copy it stays at the bottom across folder changes until the person pastes or cancels
  const clipbar = el('div', { class: 'fx-clipbar', hidden: true, role: 'region', 'aria-label': t('files.fx.paste') });
  const filterIn = el('input', { type: 'search', class: 'input', 'aria-label': t('files.fx.filter'), autocomplete: 'off',
    oninput: () => { pFilter.value = filterIn.value; onFilter(filterIn.value); } });
  const filterX = btn('x', t('files.fx.filter_reset'), () => { resetFilter(); renderList(); filterIn.focus(); });
  filterX.hidden = true;
  filterX.style.marginLeft = '-44px';          // inside the field, at its end
  const fileIn = el('input', { type: 'file', multiple: true, hidden: true, onchange: async () => { const files = [...fileIn.files]; fileIn.value = ''; if (atHome()) await go('mine', '/'); upload(files); } });          // chosen on the start page they go to the person's own files, which open
  const tbtn = (ic, label, onclick, cls = '', after = null) => el('button', { type: 'button', class: `btn ${cls}`.trim(), title: label, 'aria-label': label, onclick }, icon(ic), el('span', { text: label }), after);
  const menuAt = (ev, items) => { const r = ev.currentTarget.getBoundingClientRect(); openMenu(items, r.left, r.bottom + 4, ev.currentTarget); };

  const bBack = btn('left', t('files.fx.back'), () => navBack());
  const bFwd = btn('right', t('files.fx.forward'), () => navForward());
  const bUp = btn('up', t('files.fx.up'), () => goUp());
  const nav = el('div', { class: 'fx-nav' }, bBack, bFwd, bUp);
  const bRefresh = btn('refresh', t('files.fx.refresh'), () => reload(), 'fx-refresh');
  const tabChip = el('button', { type: 'button', class: 'fx-tabchip', onclick: () => tabsSheet() });
  // sort, list or tiles, and the pane by its button stand at the end of the path row (draft 2A); New, Upload and Share stand in the pill
  const bSort = btn('sort', t('files.fx.sort_view'), (ev) => menuAt(ev, [...sortItems(), { sep: true }, ...viewItems()]));
  const viewKey = (v, ic, label) => {
    const radio = el('input', { type: 'radio', name: 'fx-view', 'aria-label': label, onchange: () => setView(v) });
    return { radio, node: el('label', { title: label }, radio, el('span', {}, icon(ic))) };
  };
  const vList = viewKey('details', 'list', t('files.fx.view_as_details')), vTiles = viewKey('tiles', 'grid', t('files.fx.view_as_tiles'));
  const viewSwitch = el('div', { class: 'mini', role: 'radiogroup', 'aria-label': t('files.fx.view_menu') }, el('span', { class: 'thumb', 'aria-hidden': 'true' }), vList.node, vTiles.node);
  const bPane = btn('sidebar', t('files.fx.pane_details'), () => { setPane(detailsOn() ? 'none' : 'details'); detailsKey = ''; paintChrome(); paintDetails(); });
  // between the phone and base's pill (900 px) there is no pill: "New" stands in the path row there
  const bAdd = btn('plus', t('files.fx.new'), (ev) => menuAt(ev, newItems()), 'go');
  const wide = matchMedia('(min-width: 900px)');
  const addrRow = el('div', { class: 'fx-addrrow' },
    nav, el('div', { class: 'fx-addrbox' }, crumbs, bRefresh), tabChip,
    el('div', { class: 'search fx-search' }, icon('search'), filterIn, filterX), bAdd, bSort, viewSwitch, bPane);
  // base's pill (draft 2A): New, Upload, Share; "Paste" while something waits; everything else is behind the dots
  const menuUp = (ev, items) => { const r = ev.currentTarget.getBoundingClientRect(); openMenu(items, r.left, r.top - 8, ev.currentTarget, true); };
  const dockKey = (ic, label, onclick, cls = 'ghost') => el('button', { type: 'button', class: `btn ${cls} top-act dock-act`, title: label, 'aria-label': label, onclick }, icon(ic), el('span', { class: 'act-label', text: label }));
  const dNew = dockKey('plus', t('files.fx.new'), (ev) => menuUp(ev, newItems()), 'go top-main');
  const dHome = dockKey('upload', t('files.fx.upload'), () => fileIn.click(), 'go top-main');          // the start page's one action (draft 1A)
  // a machine set to "Read only" has nothing to add: its one key allows writing (decision 139)
  const dAllow = dockKey('edit', t('files.fx.access_allow'), () => setAccess(S.place, false), 'go top-main');
  const dUpload = dockKey('upload', t('files.fx.upload'), () => fileIn.click());
  const dShare = dockKey('share', t('files.fx.share'), () => share(chosen()[0]));
  const dPaste = dockKey('inbox', t('files.fx.paste'), () => paste(S.path));
  const dMore = el('button', { type: 'button', class: 'btn ghost icon-only page-more-btn', title: t('files.fx.more'), 'aria-label': t('files.fx.more'), onclick: (ev) => menuUp(ev, chosen().length ? entryItems() : emptyItems()) }, icon('more'));
  // the recycle bin's own ones: what takes back first, what removes for good in red after it
  const dBack = dockKey('undo', t('files.fx.bin_restore'), () => restoreBin([...S.bin.sel]), 'go top-main');
  const dGone = dockKey('trash', t('files.fx.delete_forever'), () => purgeSome(), 'ghost danger');
  const dEmpty = dockKey('trash', t('files.fx.bin_empty_btn'), () => emptyBin(), 'ghost danger');
  const dock = el('div', { class: 'action-bar float-bar action-pill actions-dock', role: 'region', 'aria-label': t('files.fx.more'), hidden: true }, el('div', { class: 'dock-acts' }, dHome, dAllow, dNew, dUpload, dShare, dPaste, dMore, dBack, dGone, dEmpty));
  // "Page x of y" (decision 131): base's key and card (Pager.Held); this script says which page is in sight and goes to the one asked for
  const pages = document.querySelector('#fx-pages b-pager'), pageKey = document.querySelector('#fx-pages .pg-key');
  if (pageKey) { pageKey.classList.replace('sm', 'top-act'); pageKey.classList.add('dock-act'); pageKey.hidden = true; dMore.before(pageKey); }
  const pageWords = () => pageKey?.querySelector('.pg-text').textContent ?? '';
  dock.style.maxWidth = '760px';          // room for "Paste" and the page number beside the other keys (base's own 560 px are for three)
  /** base fits the pill to the window when that changes; here its keys change. And on a computer the notes stand above it, never over its keys. */
  let fitted = '';
  function fitPill() {
    const now = [...dock.querySelectorAll('.dock-act')].filter((k) => !k.hidden).map((k) => k.textContent.length).join();
    if (wide.matches && !dock.hidden) document.documentElement.style.setProperty('--fx-low', '76px'); else document.documentElement.style.removeProperty('--fx-low');
    if (now !== fitted) { fitted = now; dispatchEvent(new Event('resize')); }
  }
  function paintDock() {
    const bin = viewNow() === 'trash', some = S.bin.sel.size > 0;
    dock.hidden = atStart() && !atHome() && !(bin && S.bin.items.length);
    dHome.hidden = !atHome();
    for (const k of [dNew, dUpload, dShare, dPaste, dMore]) k.hidden = bin || atHome();
    dAllow.hidden = atStart() || accessOf(S.place) !== 'read';
    if (!dAllow.hidden) dNew.hidden = dUpload.hidden = true;
    dBack.hidden = dGone.hidden = !bin || !some; dEmpty.hidden = !bin || some;
    if (atStart() && pageKey) pageKey.hidden = true;
    fitPill();
  }

  // the phone's top bar (E3, E4): back, the name of the place, search and the menu; a selection turns it into "N selected" with its size
  const pLeft = btn('left', t('files.fx.back'), () => (S.sel.size ? clearSel() : goUp()), 'fx-pleft');
  const pOver = el('span', { class: 'fx-pover', text: t('files.fx.tab_start') });
  const pName = el('span', { class: 'fx-pname' });
  // the search of the phone is a field inside the bar, in place of the name (the address row is not drawn on a phone)
  const pFilter = el('input', { type: 'search', class: 'fx-pfilter', 'aria-label': t('files.fx.filter'), autocomplete: 'off',
    oninput: () => { filterIn.value = pFilter.value; onFilter(pFilter.value); } });
  const pSearch = btn('search', t('files.fx.search_start'), () => {
    S.searching = !S.searching; root.classList.toggle('fx-searching', S.searching); ptop.classList.toggle('fx-searching', S.searching);
    fitBar();
    if (S.searching) pFilter.focus(); else resetFilter(); renderList();
  }, 'fx-psearch');
  // Stopgap (C-14): base will let a page add its items as the first group of the bar's one ⋮ after dev.71; switch then.
  // base's bar owns the one "⋮" on a phone (decision 59); this is the page's options behind the sort icon, hidden where it has nothing of its own (Bin, Shared links) and while a selection shows (its menu is the pill's "More")
  // the + of the phone stands in the top bar (the owner: a page's actions are up there on a phone): upload, new folder, new file in a sheet; hidden where the place is read only and while choosing
  const pNew = btn('plus', t('files.fx.new'), () => (atHome() ? fileIn.click() : newSheet()), 'go');
  const ptop = el('div', { class: 'fx-ptop' }, pLeft, el('div', { class: 'fx-ptitle' }, pOver, pName), pFilter, pSearch, pNew);
  pFilter.addEventListener('keydown', (ev) => { if (ev.key === 'Escape') pSearch.click(); });
  const resetFilter = () => { filterIn.value = ''; pFilter.value = ''; S.filter = ''; S.found = null; filterX.hidden = true; searchToken++; clearTimeout(searchTimer); searching?.abort(); };
  // The search field (user test F09): at once it filters the open folder by name; from two characters on, a moment later, the server also searches below the open folder (Drive keeps the filter; a machine is
  // read folder by folder for at most ten seconds, decision 117, and what is typed next ends the search before). The answer replaces the filter's rows while its query is still the field's; clearing the field returns to the folder.
  let searchTimer = 0, searchToken = 0, searching = null;
  const canSearch = () => !!S.place && !isDrive(S.place) && !atStart();
  const ownPlace = () => !!S.places.find((x) => x.id === S.place)?.local;
  function onFilter(raw) {
    S.filter = raw.trim().toLowerCase(); filterX.hidden = !raw;
    S.found = null; searchToken++; clearTimeout(searchTimer); searching?.abort();
    renderList();
    if (S.filter.length < 2 || !canSearch()) return;
    const mine = searchToken, query = raw.trim(), place = S.place, path = S.path;
    searchTimer = setTimeout(async () => {
      searching = new AbortController();
      try {
        const d = await api(`/api/files/search?${q(place, path)}&q=${encodeURIComponent(query)}`, undefined, undefined, searching.signal);
        if (mine !== searchToken) return;
        S.found = { query, entries: d.results ?? [], truncated: !!d.truncated };
      } catch { if (mine !== searchToken) return; /* the door failed: the filter of the folder stays */ S.found = null; return; }
      renderList();
    }, ownPlace() ? 300 : 700);
  }
  const mainBox = el('div', { class: 'fx-main' }, listBox, startBox);

  const headCheck = el('input', { class: 't-check', type: 'checkbox', 'aria-label': t('files.fx.select_all'), onclick: () => selectAll() });
  const headWhere = el('th', { scope: 'col', class: 'c-col m-hide', text: t('files.fx.place'), hidden: true });
  const thName = headCell('name', t('files.fx.col_name'), 'c-title'), thMod = headCell('mod', t('files.fx.col_mod'), 'c-col m-hide'), thSize = headCell('size', t('files.fx.col_size'), 'c-col m-hide');
  const thMade = headCell('made', t('files.fx.col_made'), 'c-col m-hide');          // own places, where there is room (decision 120)
  thMade.hidden = true;
  headRow.append(el('th', { scope: 'col', class: 'c-sel' }, headCheck), thName, headWhere, thMod, thMade, thSize, el('th', { scope: 'col', class: 'c-act' }, el('span', { class: 'sr-only', text: t('files.fx.more') })));
  listBox.append(bodyBox);
  // the tabs stand in the top bar (decision 438, E3) when the server wrote its slot; else (no top bar) they stay the first row of the view
  const tabsSlot = document.getElementById('fx-tabs-slot');
  // the phone's controls (back, name, search, menu) stand in the slot of base's bar; a computer has no bar (decision 130): its tabs are the first row of the view, there once a second one is open
  if (tabsSlot) tabsSlot.replaceChildren(ptop);
  const fxBody = el('div', { class: 'fx-body' }, treeBox, mainBox, detailsBox);
  const view = el('div', { class: 'fx-view' }, tabsRow, ...(tabsSlot ? [] : [ptop]), addrRow, fxBody);
  // the places and folders stand in base's side menu where there is one; a window of the desk has none, so they stay beside the list there
  const side = document.getElementById('fx-side');
  if (side) { side.append(treeBox); Object.assign(treeBox.style, { width: 'auto', overflow: 'visible', padding: '0' }); }
  const startPlace = side?.closest('.side')?.querySelector('.nav:not(.nav-foot) > .nav-item');
  startPlace?.addEventListener('click', (ev) => { if (ev.ctrlKey || ev.metaKey || ev.shiftKey || ev.button) return; ev.preventDefault(); go('', ''); });
  /** A row of the side menu looks like base's own; its indent is the depth. */
  const seat = (row, depth, here) => {
    if (!side) return row;
    row.classList.add('nav-item');
    row.style.paddingLeft = `calc(var(--s2) + ${depth} * var(--s4))`; row.style.gap = 'var(--s2)'; row.style.margin = '0'; row.style.borderRadius = 'var(--r-btn)';
    if (here) row.setAttribute('aria-current', 'page');
    return row;
  };
  root.replaceChildren(view, fileIn, toasts, pill, clipbar, ...[document.getElementById('fx-pages')].filter(Boolean));
  document.body.append(dock);      // the pill floats over the page, so it stands outside the explorer's box (and its button sizes)
  root.classList.add('fx-on');
  // the first paint already knows whether the open tab is Start (from this browser's tabs and the address), so the phone's top bar does not move when the places arrive (SHELL-02)
  const startAtFirst = (() => {
    if (new URLSearchParams(location.search).get('place')) return false;
    if (new URLSearchParams(location.search).get('view')) return true;
    const list = savedTabs?.tabs ?? [];
    const open = list[Math.max(0, Math.min(list.length - 1, Number(savedTabs?.i) || 0))];
    return !open || !open.place || (open.place === '#trash' || open.place === '#links');
  })();
  const viewFirst = !!new URLSearchParams(location.search).get('view') || ['#trash', '#links'].includes((savedTabs?.tabs ?? [])[Math.max(0, Number(savedTabs?.i) || 0)]?.place) && !new URLSearchParams(location.search).get('place');
  root.classList.toggle('fx-at-start', startAtFirst);
  status.hidden = startAtFirst;
  ptop.classList.toggle('fx-at-start', startAtFirst && !viewFirst);

  function headCell(key, label, cls) {
    const c = el('th', { scope: 'col', class: cls, 'data-key': key }, el('span', { class: 't-sort' }, el('span', { text: label }), icon('down')));
    c.addEventListener('click', (ev) => { if (ev.target.closest('.t-grip')) return; sortBy(key); });
    if (key !== 'name') {
      const grip = el('span', { class: 't-grip', 'aria-hidden': 'true' });
      grip.addEventListener('pointerdown', (ev) => {
        ev.preventDefault();
        const start = ev.clientX, w0 = S.cols[key] ?? c.offsetWidth;
        grip.setPointerCapture(ev.pointerId);
        const move = (m) => { S.cols[key] = Math.max(80, Math.min(420, w0 + (m.clientX - start))); paintCols(); };
        const up = () => { grip.removeEventListener('pointermove', move); grip.removeEventListener('pointerup', up); setPref('cols', JSON.stringify(S.cols)); };
        grip.addEventListener('pointermove', move);
        grip.addEventListener('pointerup', up);
      });
      c.append(grip);
    }
    return c;
  }
  /** Whether the table says when and by whom an entry was made: a machine and Drive do not know it, a search shows the folder instead. */
  const showsMade = () => ownPlace() && !S.found && !(detailsOn() && !overlay() && innerWidth < 1700) && matchMedia('(min-width: 1280px)').matches;
  const dated = (at, by) => (at ? when(at) + (by ? ` · ${by}` : '') : '');
  function paintCols() {
    thName.style.width = 'auto';      // the name takes what the other columns leave
    thMod.style.width = Math.max(showsMade() ? 230 : 150, S.cols.mod) + 'px';
    thMade.style.width = Math.max(230, S.cols.made ?? 0) + 'px';
    thSize.style.width = S.cols.size + 'px';
  }

  function sortBy(key, dir) {
    S.sort = dir ? { key, dir } : S.sort.key === key ? { key, dir: -S.sort.dir } : { key, dir: 1 };
    setPref('sort', S.sort.key); setPref('dir', String(S.sort.dir));
    renderList();
  }
  function setView(v) { S.view = v; setPref('view', v); setPref('view2', '1'); paintChrome(); renderList(); }
  const sortItems = () => [
    ...['name', 'mod', ...(ownPlace() ? ['made'] : []), 'type', 'size'].map((k) => ({ label: t('files.fx.col_' + k), checked: S.sort.key === k, run: () => sortBy(k, S.sort.dir) })),
    { sep: true },
    { label: t('files.fx.sort_asc'), checked: S.sort.dir > 0, run: () => sortBy(S.sort.key, 1) },
    { label: t('files.fx.sort_desc'), checked: S.sort.dir < 0, run: () => sortBy(S.sort.key, -1) },
  ];
  const viewItems = () => [
    { label: t('files.fx.view_as_details'), checked: S.view === 'details' || (phone() && S.view === 'list'), run: () => setView('details') },
    ...(phone() ? [] : [{ label: t('files.fx.view_as_list'), checked: S.view === 'list', run: () => setView('list') }]),
    { label: t('files.fx.view_as_tiles'), checked: S.view === 'tiles', run: () => setView('tiles') },
    ...(phone() ? [] : [
      { sep: true }, { head: t('files.fx.panes') },
      { label: t('files.fx.pane_nav'), checked: S.nav, run: () => setNav(!S.nav) },
      { label: t('files.fx.pane_details'), checked: paneKind() === 'details', run: () => { setPane(paneKind() === 'details' ? 'none' : 'details'); paintChrome(); paintDetails(); } },
      { label: t('files.fx.pane_preview'), checked: paneKind() === 'preview', run: () => { setPane(paneKind() === 'preview' ? 'none' : 'preview'); paintChrome(); paintDetails(); } },
    ]),
    { sep: true },
    { label: t('files.fx.comfy'), checked: S.comfy, run: () => { S.comfy = !S.comfy; setPref('comfy', S.comfy ? '1' : '0'); paintChrome(); renderList(); } },
    { label: t('files.fx.hidden_show'), checked: S.hidden, run: () => { S.hidden = !S.hidden; setPref('hidden', S.hidden ? '1' : '0'); renderTree(); renderList(); } },
  ];
  // what the navigation pane holds on a wide screen (a phone has no pane) stands in base's own "⋮" (HeadMenuSlot) on every page of the explorer; in a folder on a phone the order and the view stand there too (a key of their own left no room for the folder's name)
  /**
   * The phone's bar (the owner, 22 Dec): the name gets the room it needs, at least half of the bar. A key that would cut it leaves the bar, first the search, then the "+", then the bell, and is the first line of the "⋮"; while searching the field has the whole bar.
   */
  const moved = { search: false, add: false, bell: false }, bell = document.querySelector('.shell-head > .mb-bell');          // the bell goes last, and never while it has something new to say
  function fitBar() {
    if (!phone()) return;
    const keys = document.querySelectorAll('.shell-head > :is(.head-more, .mb-bell, .mb-av)');
    for (const k of keys) k.style.display = S.searching ? 'none' : '';
    const was = JSON.stringify(moved), cut = () => isCut(pName);
    moved.search = moved.add = moved.bell = false;
    pSearch.style.display = pNew.style.display = '';
    if (S.searching) { pNew.style.display = 'none'; if (JSON.stringify(moved) !== was) paintHeadLines(); return; }
    if (!pSearch.hidden && cut()) { moved.search = true; pSearch.style.display = 'none'; }
    if (!pNew.hidden && cut()) { moved.add = true; pNew.style.display = 'none'; }
    if (bell && !bell.textContent.trim() && cut()) { moved.bell = true; bell.style.display = 'none'; }
    if (JSON.stringify(moved) !== was) paintHeadLines();
  }
  const headLines = () => [
    ...(phone() && moved.search ? [{ label: t('files.fx.filter_name'), icon: 'search', run: () => pSearch.click() }] : []),
    ...(phone() && moved.add ? [{ label: t('files.fx.new'), icon: 'plus', run: () => pNew.click() }] : []),
    ...(phone() && pageKey && !pageKey.hidden ? [{ label: pageWords(), icon: 'book', run: () => pageKey.click() }] : []),
    ...(phone() && !atHome() && !viewNow() ? [{ label: t('files.fx.sort_view'), icon: 'sort', run: () => openMenu(phoneItems(), 0, 0, null) }] : []),
    ...(phone() && viewNow() === 'trash' && S.bin.items.length ? (S.bin.sel.size ? [{ label: t('files.fx.bin_restore'), icon: 'undo', run: () => restoreBin([...S.bin.sel]) }, { label: t('files.fx.delete_forever'), icon: 'trash', run: purgeSome }]
      : [{ label: t('files.fx.bin_empty_btn'), icon: 'trash', run: emptyBin }]) : []),
    ...(phone() && moved.bell ? [{ label: bell.title || bell.ariaLabel, icon: 'bell', run: () => bell.click() }] : []),
    { label: t('files.fx.refresh'), icon: 'refresh', run: () => reload() },
    { label: t('files.fx.nav_links'), icon: 'globe', run: () => go(LINKS, '') }, { label: t('files.fx.nav_trash'), icon: 'trash', run: () => go(BIN, '') },
    ...(!atHome() ? [] : [{ label: t('files.fx.machine_add'), icon: 'plus', run: () => location.assign(ADD_MACHINE) }]),
    // the head's lines have no tick, so the line says what a press does
    ...(S.place && !atStart() ? accessItem(S.place).map((i) => ({ ...i, label: t(i.checked ? 'files.fx.access_allow' : 'files.access_read'), icon: i.checked ? 'edit' : 'eye' })) : []),
    ...(isDrive(S.place) ? [manageItem()] : []),
    // the settings and the administration: base's own keys of the bar, for which a phone has no room beside the explorer's (they are not drawn there); who may see one is base's word, so the lines are read from them
    ...(phone() ? footPlaces : []),
  ];
  const paintHeadLines = () => window.baseHeadMenu?.set(headLines().map(({ label, icon: name }) => ({ label, icon: name })));
  customElements.whenDefined('b-headlines').then(paintHeadLines);
  document.addEventListener('base-head-line', (ev) => { headLines()[ev.detail.index]?.run(); });
  const phoneItems = () => [...sortItems(), { sep: true }, ...viewItems()];

  function paintChrome() {
    const start = atStart(), tab = S.tabs[S.tab];
    root.classList.toggle('fx-comfy', S.comfy);
    // more room between the rows is base's own density (data-density), not a style of the explorer's
    document.documentElement.dataset.density = S.comfy ? 'airy' : DENSITY;
    root.classList.toggle('fx-tiles', S.view === 'tiles');
    root.classList.toggle('fx-lst', S.view === 'list' && !phone());
    // the start page is tiles only: no command bar, and the navigation pane is always there (it holds the bin, the links and "add a machine")
    root.classList.toggle('fx-nonav', !S.nav && !atHome());
    status.hidden = start || phone();
    root.classList.toggle('fx-at-start', start);
    ptop.classList.toggle('fx-at-start', atHome());
    pNew.hidden = !atHome() && (!canWrite() || S.sel.size > 0);
    pNew.title = pNew.ariaLabel = t(atHome() ? 'files.fx.upload' : 'files.fx.new');
    paintHeadLines();
    root.classList.toggle('fx-det-on', !phone() && detailsOn() && !start);
    (S.view === 'tiles' ? vTiles : vList).radio.checked = true;
    bPane.ariaPressed = String(detailsOn() && !start);
    bSort.disabled = bPane.disabled = vList.radio.disabled = vTiles.radio.disabled = start;
    bAdd.hidden = wide.matches;
    viewSwitch.hidden = !wide.matches;      // a narrow path row: list or tiles are in the sort menu
    bAdd.disabled = !canWrite();
    nav.hidden = oneArrow();
    tellWay();
    bBack.disabled = !tab?.back.length;
    bFwd.disabled = !tab?.fwd.length;
    bUp.disabled = start;
    bRefresh.disabled = false;
    filterIn.disabled = start;
    filterIn.placeholder = start ? t('files.fx.search_start') : t(canSearch() ? 'files.fx.search_in' : 'files.fx.filter_in', titleOf(S.place, S.path) || placeName(S.place));          // a machine and Drive: the field only filters the open folder, and says so
    tabChip.replaceChildren(icon('copy'), el('span', { text: S.tabs.length === 1 ? t('files.fx.tab_one') : t('files.fx.tabs_n', S.tabs.length) }));
    pLeft.hidden = atHome() && !S.sel.size;
    paintHead();
  }

  // ---------- tabs (E2): only here, in this browser ----------
  const tabTitle = (tab) => (isStart(tab) ? t('files.fx.tab_start') : specialOf(tab) ? t('files.fx.nav_' + specialOf(tab)) : titleOf(tab.place, tab.path) || placeName(tab.place));
  const tabIcon = (tab) => (isStart(tab) ? 'home' : specialOf(tab) === 'trash' ? 'trash' : specialOf(tab) === 'links' ? 'globe' : 'folder');
  const mkTab = (loc) => ({ place: loc.place || '', path: loc.path || '', back: [], fwd: [] });
  const persistTabs = () => setPref('tabs', JSON.stringify({ i: S.tab, tabs: S.tabs.map(({ place, path }) => ({ place, path })) }));

  function renderTabs() {
    tabsRow.hidden = S.tabs.length < 2;
    const items = S.tabs.map((tab, i) => {
      const on = i === S.tab, name = tabTitle(tab);
      const x = el('button', { type: 'button', class: 'fx-tab-x', tabindex: '-1', title: t('files.fx.tab_close'), 'aria-label': t('files.fx.tab_close'), onclick: (ev) => { ev.stopPropagation(); closeTab(i); } }, icon('x'));
      const n = el('div', { class: 'fx-tab' + (on ? ' on' : ''), role: 'tab', 'aria-selected': String(on), tabindex: on ? '0' : '-1', title: name }, icon(tabIcon(tab)), el('span', { class: 'fx-tab-name', text: name }), x);
      n.addEventListener('click', () => switchTab(i));
      n.addEventListener('auxclick', (ev) => { if (ev.button === 1) { ev.preventDefault(); closeTab(i); } });
      n.addEventListener('keydown', (ev) => { if (ev.key === 'Enter' || ev.key === ' ') { ev.preventDefault(); switchTab(i); } });
      return n;
    });
    tabsRow.replaceChildren(...items, btn('plus', t('files.fx.tab_new'), () => newTab(START), 'fx-tab-add'));
  }
  async function newTab(loc, { background = false } = {}) {
    S.tabs.push(mkTab(loc));
    if (background) { persistTabs(); renderTabs(); paintChrome(); return; }
    S.tab = S.tabs.length - 1;
    await go(loc.place, loc.path, { push: false });
  }
  async function switchTab(i) {
    if (i === S.tab || !S.tabs[i]) return;
    S.tab = i;
    const tab = S.tabs[i];
    await go(tab.place, tab.path || '/', { push: false });
  }
  async function closeTab(i) {
    S.tabs.splice(i, 1);
    if (!S.tabs.length) S.tabs.push(mkTab(START));
    if (i < S.tab) S.tab--;
    else if (i === S.tab) { S.tab = Math.min(S.tab, S.tabs.length - 1); const tab = S.tabs[S.tab]; await go(tab.place, tab.path || '/', { push: false }); return; }
    persistTabs(); renderTabs(); paintChrome();
  }
  /** The phone's list of tabs: a sheet, since there is no row of tabs on a small screen. */
  function tabsSheet() {
    const dlg = el('dialog', { class: 'fx-dialog fx-tabsheet', 'aria-label': t('files.fx.tabs_title') });
    const list = el('div', { class: 'fx-tabsheet-list' }, S.tabs.map((tab, i) => el('div', { class: 'fx-tabsheet-row' + (i === S.tab ? ' on' : '') },
      el('button', { type: 'button', class: 'fx-tabsheet-go', onclick: () => { dlg.close(); switchTab(i); } }, icon(tabIcon(tab)), el('span', { text: tabTitle(tab) })),
      btn('x', t('files.fx.tab_close'), () => { dlg.close(); closeTab(i); }))));
    dlg.append(el('h2', { text: t('files.fx.tabs_title') }), list,
      el('div', { class: 'fx-dlg-actions' }, tbtn('plus', t('files.fx.tab_new'), () => { dlg.close(); newTab(START); }), el('button', { type: 'button', class: 'btn ghost', text: t('files.fx.close'), onclick: () => dlg.close() })));
    dlg.addEventListener('close', () => dlg.remove());
    root.append(dlg); dlg.showModal();
  }

  /** The sheet of the + button: the three ways to add something to the open folder. */
  function newSheet() {
    const dlg = el('dialog', { class: 'fx-dialog fx-sheet', 'aria-label': t('files.fx.new') });
    const go1 = (ic, label, run) => el('button', { type: 'button', class: 'fx-tabsheet-go', onclick: () => { dlg.close(); run(); } }, icon(ic), el('span', { text: label }));
    dlg.append(el('div', { class: 'fx-tabsheet-list' }, go1('upload', t('files.fx.upload'), () => fileIn.click()), go1('folder', t('files.fx.new_folder'), () => newFolder()), go1('file', t('files.fx.new_file'), () => newFile())));
    dlg.addEventListener('click', (ev) => { if (ev.target === dlg) dlg.close(); });
    dlg.addEventListener('close', () => dlg.remove());
    root.append(dlg); dlg.showModal();
  }

  // ---------- toasts and dialogs ----------
  function toast(text, kind = '', ms = 4500, action = null) {
    // a note may carry one button ({ label, run }): the Undo of a delete (decision 50)
    const n = el('div', { class: `fx-toast ${kind}`.trim(), text: action ? null : text, role: kind === 'danger' ? 'alert' : 'status' },
      action ? [el('span', { class: 'fx-toast-t', text }), el('button', { type: 'button', class: 'fx-toast-act', text: action.label, onclick: (ev) => { if (action.keep) ev.currentTarget.disabled = true; else n.remove(); action.run(); } })] : null);
    toasts.append(n);
    if (ms) setTimeout(() => n.remove(), ms);
    return n;
  }
  const fail = (e) => toast(errText(e), 'danger', 7000, e.code === 'files.drive_connect' ? { label: t('files.drive.connect'), run: driveWindow } : null);

  /** A modal question. Resolves with the typed value (input), true (a plain question) or null (cancelled). */
  function ask({ title, text, label, value = '', ok, danger = false, select, check }) {
    return new Promise((resolve) => {
      const dlg = el('dialog', { class: 'fx-dialog', 'aria-labelledby': 'fx-dlg-title' });
      const msg = el('p', { class: 'fx-dlg-error', role: 'alert', hidden: true });
      const input = label ? el('input', { class: 'input', type: 'text', value, 'aria-label': label, autocomplete: 'off', spellcheck: 'false', maxlength: '255' }) : null;
      const form = el('form', { method: 'dialog' },
        el('h2', { id: 'fx-dlg-title', text: title }),
        text ? el('p', { class: 'fx-dlg-text', text }) : null,
        label ? dlgField(label, input) : null,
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

  // ---------- a machine that asks (decisions 69 and 70) ----------
  const ASKS = ['files.login_required', 'files.password_required', 'files.host_key_changed'];
  // the name of a JulOS machine is not found: the dialog asks where it is, too (decision 137)
  const asksWhere = (e) => !!e.fields?.address;
  /**
   * The same content as the server's card, in a dialog over the page: the first opening asks once for a user name and a password ("remember" keeps them), a known login asks for the password, a changed key asks whether to open it anyway.
   * The typed values go to the list door in a POST body (never an address) and are not kept here. Resolves with the folder, or null when the person cancels.
   */
  /** A field of a dialog in base's markup: its name above it, its size base's (on a phone, too). */
  function dlgField(label, input) { return el('label', { class: 'field' }, el('span', { class: 'field-label', text: label }), input); }
  /** Base's choice of two side by side (FormSegmented): what Files may do at the machine (decision 139). */
  function accessChoice(start) {
    const radio = (v, label) => { const i = el('input', { type: 'radio', name: 'access', value: v, checked: v === start }); return { i, node: el('label', {}, i, el('span', { text: t(label) })) }; };
    const write = radio('write', 'files.access_write'), read = radio('read', 'files.access_read');
    return { value: () => (read.i.checked ? 'read' : 'write'), node: el('div', { class: 'field' }, el('span', { class: 'field-label', text: t('files.access') }),
      el('div', { class: 'mini', role: 'radiogroup', 'aria-label': t('files.access') }, el('span', { class: 'thumb', 'aria-hidden': 'true' }), write.node, read.node)) };
  }
  function logon(place, path, first) {
    return new Promise((resolve) => {
      const name = placeName(place);
      const dlg = el('dialog', { class: 'fx-dialog', 'aria-labelledby': 'fx-dlg-title' });
      const msg = el('p', { class: 'fx-dlg-error', role: 'alert', hidden: true });
      let kind = first.code, keyId = first.fields?.key ?? '', where = asksWhere(first), at, login, pass, remember, may;
      if (where && !ASKS.includes(kind)) kind = 'files.login_required';
      const form = el('form', { method: 'dialog' });
      const submit = el('button', { type: 'submit', class: 'btn go' });
      const build = () => {
        const changed = kind === 'files.host_key_changed';
        const typed = { at: at?.value ?? '', login: login?.value ?? '', may: may?.() ?? 'write' };
        may = null;
        at = login = pass = remember = null;
        const kids = [el('h2', { id: 'fx-dlg-title', text: changed ? t('files.fx.changed_title', name) : t('files.fx.login_title', name) })];
        if (changed) kids.push(el('p', { class: 'fx-dlg-text', text: t('files.fx.changed_text', name) }));
        else {
          kids.push(el('p', { class: 'fx-dlg-text', text: t(kind === 'files.login_required' ? 'files.fx.login_text' : 'files.fx.password_text') }));
          if (where) { at = el('input', { class: 'input', type: 'text', value: typed.at, 'aria-label': t('files.machine_address'), autocomplete: 'off', spellcheck: 'false', maxlength: '260' }); kids.push(dlgField(t('files.machine_address'), at), el('p', { class: 'fx-dlg-text', text: t('files.login_address_hint') })); }
          if (kind === 'files.login_required') { login = el('input', { class: 'input', type: 'text', value: typed.login, 'aria-label': t('files.fx.login'), autocomplete: 'username', spellcheck: 'false', maxlength: '128' }); kids.push(dlgField(t('files.fx.login'), login)); }
          pass = el('input', { class: 'input', type: 'password', 'aria-label': t('files.fx.password'), autocomplete: 'current-password', maxlength: '256' });
          remember = el('input', { type: 'checkbox', checked: true });
          let choice = null;
          if (kind === 'files.login_required') { const c = accessChoice(typed.may); choice = c.node; may = c.value; }
          kids.push(dlgField(t('files.fx.password'), pass), ...(choice ? [choice] : []), el('label', { class: 'check' }, remember, el('span', { text: t('files.fx.remember') })));
        }
        submit.className = changed ? 'btn dgo' : 'btn go';
        submit.textContent = changed ? t('files.fx.changed_go') : t('files.fx.login_go');
        kids.push(msg, el('div', { class: 'fx-dlg-actions' }, el('button', { type: 'button', class: 'btn ghost', text: changed ? t('files.fx.changed_no') : t('files.fx.cancel'), onclick: () => dlg.close('') }), submit));
        form.replaceChildren(...kids);
        (at ?? login ?? pass)?.focus();
      };
      form.addEventListener('submit', async (ev) => {
        ev.preventDefault();
        const changed = kind === 'files.host_key_changed';
        if (!changed && (!pass.value || (login && !login.value.trim()) || (at && !at.value.trim()))) { msg.textContent = errText({ code: kind }); msg.hidden = false; return; }
        submit.disabled = true;
        try {
          const body = { place, path, acceptHostKey: changed ? keyId : null, login: login?.value.trim() || null, password: pass?.value || null, remember: !!remember?.checked, address: at?.value.trim() || null, readOnly: may ? may() === 'read' : null };
          const d = await api('/api/files/list', body);
          if (pass) pass.value = '';
          dlg.dataset.done = '1';
          resolve(d); dlg.close('ok');
        } catch (e) {
          submit.disabled = false;
          if (pass) pass.value = '';
          if (asksWhere(e) && !where) { where = true; build(); msg.textContent = errText(e); msg.hidden = false; return; }
          if (ASKS.includes(e.code) && e.code !== kind) { kind = e.code; keyId = e.fields?.key ?? keyId; msg.hidden = true; build(); return; }
          msg.textContent = errText(e); msg.hidden = false;
        }
      });
      dlg.append(form);
      dlg.addEventListener('close', () => { dlg.remove(); if (!dlg.dataset.done) resolve(null); });
      build();
      root.append(dlg);
      dlg.showModal();
      (at ?? login ?? pass)?.focus();
    });
  }

  // ---------- the family NAS (decision 71) ----------
  const isNasPlace = (place) => !!S.places.find((x) => x.id === place)?.nas;
  /** A NAS folder that cannot be reached asks the wake page, unless it was sent back from there (nowake) */
  const wakeNeeded = (place, e) => isNasPlace(place) && ['files.unreachable', 'files.timeout', 'files.connection_lost'].includes(e.code) && !new URLSearchParams(location.search).has('nowake');
  /** While a NAS folder is open and the tab is seen, the lease of the wake is renewed every five minutes (the server does nothing when this person has no wake of Files); leaving the place or hiding the tab stops it */
  let nasTimer = 0;
  function keepNasAwake() {
    const on = !!S.place && isNasPlace(S.place) && !document.hidden;
    if (on && !nasTimer) nasTimer = setInterval(() => { api('/api/files/nas/renew', {}).catch(() => { /* a failed renewal is told by the NAS going to sleep, not by a message */ }); }, 300000);
    else if (!on && nasTimer) { clearInterval(nasTimer); nasTimer = 0; }
  }
  document.addEventListener('visibilitychange', keepNasAwake);

  // ---------- loading and moving about ----------
  let loadToken = 0, opening = null;
  /** A place that has not answered yet says so in the list, in words and not at once (most answer before). */
  const WAIT_MS = 400;
  function waiting() {
    // nothing of the folder that is left can be acted on any more: what is not to be seen must not be chosen, or a key would delete it unseen
    S.rows = []; S.sel.clear(); S.bin.sel.clear(); S.anchor = S.cursor = -1;
    paintSel();
    win = null;
    bodyBox.className = 'fx-tbody fx-tbody-empty';
    bodyBox.replaceChildren(el('div', { class: 'empty' }, el('p', { class: 'empty-title', text: t('files.fx.loading') })));
    statusRow.replaceChildren();
  }
  /** Opens a place and a folder in the ACTIVE tab (an empty place is the start page). A move is remembered for the tab's back button unless it is the back or forward itself. */
  async function go(place, path, { push = true, hist = push ? 'push' : 'replace', select = null } = {}) {
    const tab = S.tabs[S.tab], token = ++loadToken;
    S.wantsAll = false;          // "select all" was said of the folder that is left
    // what the last folder still asks for is given up: a machine answers one question after the other, and the next folder would wait for it
    opening?.abort();
    const mine = opening = new AbortController();
    if (!place || specialOf({ place })) {
      const view = specialOf({ place });
      if (push && tab.place !== place) { tab.back.push({ place: tab.place, path: tab.path }); tab.fwd.length = 0; }
      tab.place = place; tab.path = ''; S.place = ''; S.path = '/'; S.detOver = false;
      keepNasAwake();
      S.sel.clear(); S.anchor = S.cursor = -1; resetFilter();
      await (view === 'trash' ? loadBin() : view === 'links' ? loadLinks() : loadStart());
      if (token !== loadToken) return;
      S.waits = false;
      setAddress(view ? `/files?view=${view}` : '/files', hist);
      return render();
    }
    S.loading++;
    const slow = setTimeout(() => { if (token === loadToken) { S.waits = true; root.classList.remove('fx-at-start'); waiting(); } }, WAIT_MS);
    try {
      let d;
      // the first entries are asked for alone and shown at once, the whole folder follows (decision 118); not where the first ones by name would be the wrong ones: another order, an entry to be marked, the way back to a place far down
      const head = S.sort.key === 'name' && S.sort.dir > 0 && !select && !sessionStorage.getItem('files.back');
      try {
        d = await api(`/api/files/list?${q(place, path)}${head || !S.ready ? '&head=1' : ''}`, undefined, undefined, mine.signal);
        if (d.partial && !head) d = await api(`/api/files/list?${q(place, path)}`, undefined, undefined, mine.signal);
      } catch (e) {
        clearTimeout(slow);
        if (token !== loadToken) return;
        // the family NAS that sleeps cannot be reached: the question "wake it?" (decision 71) instead of the error; the wake page decides (an awake NAS comes back with nowake=1, so there is no circle)
        if (wakeNeeded(place, e)) { location.assign(`/files/wake?place=${encodeURIComponent(place)}`); return; }
        if (!ASKS.includes(e.code) && !asksWhere(e)) throw e;
        d = await logon(place, path, e);
      }
      if (token !== loadToken) return;
      if (!d) { await go('', '', { push: false }); return; }      // the person left the question: back to the start
      if (d.access && d.access !== accessOf(d.place)) S.places = S.places.map((p) => (p.id === d.place ? { ...p, access: d.access } : p));          // chosen in the sign-in just now
      if (push && !(tab.place === d.place && tab.path === d.path)) { tab.back.push({ place: tab.place, path: tab.path }); tab.fwd.length = 0; }
      if (tab.place !== d.place || tab.path !== d.path) S.detOver = false;
      tab.place = S.place = d.place; tab.path = S.path = d.path;
      keepNasAwake();
      S.entries = named(d.place, d.entries); S.writable = d.writable; S.truncated = d.truncated; S.partial = !!d.partial;
      S.sel.clear(); S.anchor = S.cursor = -1; resetFilter();
      if (select) S.sel = new Set(select.filter((p) => d.entries.some((x) => x.path === p)));
      setAddress(url(S.place, S.path), hist);
      S.kids.set(key(S.place, S.path), dirsOf(S.entries));
      clearTimeout(slow); S.waits = false;
      expandPath();
      render();
      if (S.sel.size) showChosen();
      loadLinkMap();
      if (S.partial) await readOn(mine.signal, token);
      if (token !== loadToken) return;
      // the folders above, for the tree at the left: after the list, so nobody waits for them
      await openAncestors(mine.signal);
      if (token === loadToken) renderTree();
    } catch (e) {
      if (token !== loadToken) return;
      // a tab that never loaded (its folder or place is gone) falls back to the start page, quietly when the reason is that it is not there (user test F01)
      const gone = ['files.not_found', 'files.invalid_path'].includes(e.code);
      if (!S.ready) { if (!gone) fail(e); tab.place = tab.path = ''; await go('', '', { push: false }); return; }
      fail(e);
    } finally {
      clearTimeout(slow);
      if (token === loadToken && S.waits) { S.waits = false; render(); }          // the folder did not open: what was there stands again
      S.loading--; S.ready = true;
    }
  }
  /** The rest of a big folder behind its first entries: the list keeps where it stands and what is chosen; "select all" waits for it. */
  async function readOn(signal, token) {
    const d = await api(`/api/files/list?${q(S.place, S.path)}`, undefined, undefined, signal);
    if (token !== loadToken) return;
    S.entries = named(d.place, d.entries); S.truncated = d.truncated; S.partial = false;
    S.kids.set(key(S.place, S.path), dirsOf(S.entries));
    renderList();
    if (S.wantsAll) { S.wantsAll = false; selectAll(); }
  }
  /** The browser's history (user test F22): every folder change is an entry of its own ('push'), so Back goes one step back in the explorer and the first entry leaves the app; a tab switch, a reload and the first load only replace the address ('replace'); a popstate has its entry already ('none'). */
  function setAddress(href, hist) {
    if (hist === 'none') return;
    if (hist === 'push' && href !== location.pathname + location.search) history.pushState(null, '', href);
    else history.replaceState(null, '', href);
    shownAt = location.pathname + location.search;
    tellWay();
  }
  let shownAt = location.pathname + location.search;
  addEventListener('popstate', () => {
    if (location.pathname + location.search === shownAt) return;          // only the part after # changed: a sheet of base opened or closed (the page number on a phone), the folder stays as it is
    shownAt = location.pathname + location.search;
    const p = new URLSearchParams(location.search), place = p.get('place') || (['trash', 'links'].includes(p.get('view')) ? '#' + p.get('view') : '');
    go(place, place && !specialOf({ place }) ? p.get('path') || '/' : '', { push: true, hist: 'none' });
  });
  const reload = () => go(S.tabs[S.tab].place, atStart() ? '' : S.path, { push: false });
  const dirsOf = (entries) => entries.filter((e) => e.openable).map((e) => ({ name: e.name, path: e.path }));
  const key = (p, d) => p + '\n' + d;
  // one arrow on a computer: base's, before the heading (in a window of the desk in its title bar). It leads one level up when the person has gone in, else to where they came from (base:way, Return.js); the keys of the path row stand only
  // where that arrow does not (a pick window)
  const oneArrow = () => wide.matches && !!document.querySelector('.head-arrow');
  const viewOf = (href) => { const p = new URLSearchParams(href.split('?')[1] ?? ''); return { place: p.get('place') || (['trash', 'links'].includes(p.get('view')) ? '#' + p.get('view') : ''), path: (p.get('path') || '/').replace(/(.)\/+$/, '$1') }; };
  const above = (a, b) => (!a.place ? !!b.place : a.place === b.place && a.path !== b.path && (a.path === '/' || b.path.startsWith(a.path + '/')));
  const addressOf = (l) => (isStart(l) ? '/files?view=start' : specialOf(l) ? `/files?view=${specialOf(l)}` : url(l.place, l.path || '/'));
  /** The bin, the links and the top of a place have no folder above: who jumped there from a folder goes back to it. */
  function jumpedFrom(here) {
    const from = S.tabs[S.tab]?.back.at(-1);
    if (!from?.place || !here.place || !(here.place.startsWith('#') || here.path === '/')) return null;
    const was = { place: from.place, path: from.path || '/' };
    return was.place === here.place && (was.path === here.path || above(here, was)) ? null : was;
  }
  function tellWay() {
    const here = viewOf(location.search);
    const from = jumpedFrom(here), top = here.place.startsWith('#') || here.path === '/';
    const up = !here.place ? null : from ? addressOf(from) : top ? '/files?view=start' : url(here.place, parentOf(here.path));
    const inside = (at) => { const came = viewOf(at); return !(came.place === here.place && came.path === here.path) && !above(here, came); };
    document.dispatchEvent(new CustomEvent('base:way', { detail: { up, inside } }));
  }
  document.addEventListener('base:up', (ev) => { ev.preventDefault(); if (jumpedFrom(viewOf(location.search))) navBack(); else goUp(); });
  addEventListener('DOMContentLoaded', () => tellWay());
  const goUp = () => (atHome() ? null : viewNow() ? go('', '') : S.path !== '/' ? go(S.place, parentOf(S.path)) : go('', ''));
  async function navBack() { const tab = S.tabs[S.tab], to = tab.back.pop(); if (!to) return; tab.fwd.push({ place: tab.place, path: tab.path }); await go(to.place, to.path || '/', { push: false, hist: 'push' }); }
  async function navForward() { const tab = S.tabs[S.tab], to = tab.fwd.pop(); if (!to) return; tab.back.push({ place: tab.place, path: tab.path }); await go(to.place, to.path || '/', { push: false, hist: 'push' }); }

  /** The tree is open down to the folder at once, as far as it knows the folders; what it does not know is asked for afterwards (openAncestors). */
  function expandPath() {
    let built = '';
    S.expanded.add(key(S.place, '/'));
    for (const part of S.path.split('/').filter(Boolean)) { S.expanded.add(key(S.place, built || '/')); built += '/' + part; }
  }
  async function openAncestors(signal) {
    const place = S.place;
    let built = '';
    for (const part of S.path.split('/').filter(Boolean)) {
      built += '/' + part;
      if (!S.kids.has(key(place, built))) await loadKids(place, built, signal);
      if (signal?.aborted) return;
    }
    if (!S.kids.has(key(place, '/'))) await loadKids(place, '/', signal);
  }
  async function loadKids(place, path, signal) {
    try { S.kids.set(key(place, path), dirsOf(named(place, (await api(`/api/files/list?${q(place, path)}`, undefined, undefined, signal)).entries))); } catch { if (!signal?.aborted) S.kids.set(key(place, path), []); }
  }
  async function loadStart() {
    S.usage.clear(); S.asking.clear();      // what a machine said last time may be old (a logon since then): the start page asks again
    try { S.startData = await api('/api/files/start'); } catch (e) { S.startData = { drives: [], recent: [] }; fail(e); }
  }

  // ---------- rendering ----------
  function render() {
    persistTabs();
    root.classList.toggle('fx-at-start', atStart());
    root.classList.toggle('fx-view-page', !!viewNow());
    paintChrome(); paintCols(); renderTabs(); renderCrumbs(); renderTree();
    if (viewNow() === 'trash') renderBin(); else if (viewNow() === 'links') renderLinks(); else if (atStart()) renderStart(); else renderList();
    paintSel();
  }

  function renderCrumbs() {
    const line = (...items) => crumbs.replaceChildren(el('ol', {}, items.map((c) => el('li', {}, c))));
    const here = (ic, label) => el('span', { class: 'fx-crumb line', 'aria-current': 'page' }, icon(ic), label);
    if (viewNow()) { line(crumb(t('files.fx.tab_start'), '', '', false, 'home'), el('span', { class: 'fx-crumb', 'aria-current': 'page', text: t('files.fx.nav_' + viewNow()) })); return; }
    if (atStart()) { line(here('home', t('files.fx.tab_start'))); return; }
    const parts = S.path.split('/').filter(Boolean), labels = partsOf(S.place, S.path);
    const items = [crumb(placeName(S.place), S.place, '/', true)];
    let built = '';
    for (const [i, p] of parts.entries()) { built += '/' + p; items.push(crumb(labels[i], S.place, built, false)); }
    items.at(-1).setAttribute('aria-current', 'page');
    line(...items);
    crumbs.title = t('files.fx.address_hint');
  }
  function crumb(label, place, path, first, ic = '') {
    const c = el('a', { class: 'fx-crumb', href: place ? url(place, path) : '/files', 'data-path': path, onclick: (ev) => { ev.preventDefault(); ev.stopPropagation(); go(place, path); } }, label);
    if (first || ic) c.prepend(icon(ic || placeIcon(place)));
    if (place) dropTarget(c, () => ({ place, path }));
    return c;
  }
  crumbs.addEventListener('click', (ev) => { if (!ev.target.closest('.fx-crumb, input')) editAddress(); });
  crumbs.addEventListener('dblclick', (ev) => { if (!atStart() && (ev.target === crumbs || ev.target.closest('.fx-crumb'))) editAddress(); });
  function editAddress() {
    if (atStart()) return;
    const input = el('input', { class: 'input fx-addr', type: 'text', value: S.path, 'aria-label': t('files.fx.address'), spellcheck: 'false' });
    crumbs.replaceChildren(input);
    input.focus(); input.select();
    const finish = (apply) => { const v = input.value.trim(); renderCrumbs(); if (apply && v && v !== S.path) go(S.place, v.startsWith('/') ? v : '/' + v); };
    input.addEventListener('keydown', (ev) => { if (ev.key === 'Enter') finish(true); else if (ev.key === 'Escape') finish(false); });
    input.addEventListener('blur', () => finish(false));
  }
  // a machine is a monitor, unless what is known of it or the name the person gave it says Synology or NAS (a drive of its own); an address is never guessed at
  const placeIcon = (id) => { if (id === 'mine') return 'folder'; if (id === 'shared') return 'user'; if (isDrive(id)) return 'cloud'; const p = S.places.find((x) => x.id === id); return p?.nas || /synology|nas/i.test(p?.subArg ?? '') || /\b(nas|synology)\b/i.test(p?.name ?? '') ? 'database' : 'monitor'; };

  // the navigation pane (E2): Start, the favourites (the pins), the own places with their folders, and the machines
  function renderTree() {
    const out = [];
    if (startPlace) { if (atHome()) startPlace.setAttribute('aria-current', 'page'); else startPlace.removeAttribute('aria-current'); }
    else out.push(item('home', t('files.fx.nav_start'), () => go('', ''), atHome()));
    out.push(foldHead('star', t('files.fx.nav_favorites')));
    if (S.favOpen) for (const p of S.pins) out.push(node(p.place, p.path, titleOf(p.place, p.path) || placeName(p.place), 1, false, 'folder', false, true));
    out.push(el('div', { class: 'fx-tree-h', text: t('files.fx.nav_places') }));
    for (const pl of S.places.filter((x) => x.local || isDrive(x.id))) walk(out, pl.id, '/', 0, placeName(pl.id));
    out.push(el('div', { class: 'fx-tree-gap', 'aria-hidden': 'true' }));
    out.push(item('globe', t('files.fx.nav_links'), () => go(LINKS, ''), viewNow() === 'links'));
    out.push(item('trash', t('files.fx.nav_trash'), () => go(BIN, ''), viewNow() === 'trash'));
    out.push(el('div', { class: 'fx-tree-h', text: t('files.fx.nav_machines') }));
    const machines = S.places.filter((x) => !x.local && !isDrive(x.id));
    for (const pl of machines) walk(out, pl.id, '/', 0, placeName(pl.id));
    out.push(item('plus', t('files.fx.machine_add'), () => location.assign(ADD_MACHINE), false));
    treeBox.replaceChildren(...out);
    treeBox.querySelector('[aria-current]')?.scrollIntoView({ block: 'nearest' });
  }
  function item(ic, label, run, here) {
    const row = el('div', { class: 'fx-node', role: 'treeitem', 'aria-current': here ? 'true' : false, tabindex: '-1' }, el('span', { class: 'fx-fold' }), icon(ic), el('span', { class: 'fx-node-name', text: label }));
    row.style.setProperty('--d', 0);
    row.addEventListener('click', run);
    return seat(row, 0, here);
  }
  function foldHead(ic, label) {
    const row = el('div', { class: 'fx-node', role: 'treeitem', 'aria-expanded': String(S.favOpen) },
      el('button', { type: 'button', class: 'fx-fold', tabindex: '-1', 'aria-label': S.favOpen ? t('files.fx.collapse') : t('files.fx.expand'), onclick: (ev) => { ev.stopPropagation(); toggleFav(); } }, icon(S.favOpen ? 'down' : 'right')),
      icon(ic), el('span', { class: 'fx-node-name', text: label }));
    row.style.setProperty('--d', 0);
    row.addEventListener('click', toggleFav);
    return seat(row, 0, false);
  }
  function toggleFav() { S.favOpen = !S.favOpen; setPref('fav', S.favOpen ? '1' : '0'); renderTree(); }
  const TREE_SHOWN = 200;
  function walk(out, place, path, depth, label) {
    const k = key(place, path), open = S.expanded.has(k), kids = S.kids.get(k);
    out.push(node(place, path, label, depth, true, path === '/' ? placeIcon(place) : 'folder', open));
    if (!open || !kids) return;
    // a folder with thousands of folders: the tree names the first ones and those on the way to where the person is; the list holds them all
    // a hidden folder is in the tree when the list shows hidden ones, or when the person is in it
    const onWay = (c) => place === S.place && (S.path + '/').startsWith(c.path + '/');
    const seen = kids.filter((c) => S.hidden || !c.name.startsWith('.') || onWay(c));
    const many = seen.length > TREE_SHOWN, shown = many ? seen.filter((c, i) => i < TREE_SHOWN || onWay(c)) : seen;
    for (const c of shown) walk(out, place, c.path, depth + 1, c.name);
    if (many) out.push(el('div', { class: 'fx-tree-none', text: t('files.fx.tree_more', (seen.length - shown.length).toLocaleString(lang)) }));
  }
  function node(place, path, label, depth, fold, ic, open = false, pin = false) {
    const here = !pin && !atStart() && place === S.place && path === S.path;
    const row = el('div', { class: 'fx-node', role: 'treeitem', 'aria-current': here ? 'true' : false, 'aria-expanded': fold ? String(open) : false });
    row.style.setProperty('--d', depth);
    const k = key(place, path);
    row.append(
      fold ? el('button', { type: 'button', class: 'fx-fold', tabindex: '-1', 'aria-label': open ? t('files.fx.collapse') : t('files.fx.expand'),
        onclick: async (ev) => { ev.stopPropagation(); if (open) S.expanded.delete(k); else { S.expanded.add(k); if (!S.kids.has(k)) await loadKids(place, path); } renderTree(); } }, icon(open ? 'down' : 'right')) : el('span', { class: 'fx-fold' }),
      icon(ic), el('span', { class: 'fx-node-name', text: label }));
    row.addEventListener('click', () => go(place, path));
    row.addEventListener('auxclick', (ev) => { if (ev.button === 1) { ev.preventDefault(); newTab({ place, path }); } });
    holdable(row, (x, y) => openMenu(nodeItems(place, path), x, y, row));
    dropTarget(row, () => ({ place, path }));
    return seat(row, depth, here);
  }
  function nodeItems(place, path) {
    const pinned = S.pins.some((p) => p.place === place && p.path === path);
    const items = [{ label: t('files.fx.open'), icon: 'folder', run: () => go(place, path) }, { label: t('files.fx.open_tab'), icon: 'external', run: () => newTab({ place, path }) }];
    if (path !== '/' || pinned) items.push({ label: pinned ? t('files.fx.unpin') : t('files.fx.pin'), icon: 'star', run: () => pin(place, path, !pinned) });
    items.push(...aiItems(place, path));
    if (path === '/' && !FilesIsLocal(place) && !isDrive(place)) items.push(...machineItems(place));
    if (path === '/' && isDrive(place)) items.push(manageItem());
    return items;
  }
  const FilesIsLocal = (place) => !!S.places.find((x) => x.id === place)?.local;
  /** The small robot of a place or folder that is released for the AI itself (the owner, 22 Dec); what lies below it carries none, or every row of a released folder would. Null for anything else. */
  function aiMark(place, path) {
    if (!S.released.some((r) => r.place === place && r.path === path)) return null;
    return el('span', { class: 'line muted', role: 'img', 'aria-label': t('files.fx.ai_on'), title: t('files.fx.ai_on') }, icon('bot'));
  }
  /** The one line about the AI in the menu of a place or folder (decision 93): release it, end that release, or say that a folder above releases it. A root place has none. */
  function aiItems(place, path) {
    if (!place || S.places.find((x) => x.id === place)?.root) return [];
    const here = S.released.filter((r) => r.place === place);
    if (here.some((r) => r.path === path)) return [{ label: t('files.fx.ai_end'), icon: 'bot', run: () => release(place, path, false) }];
    if (here.some((r) => r.path === '/' || path.startsWith(r.path + '/'))) return [{ label: t('files.fx.ai_on'), icon: 'bot', disabled: true, run: () => {} }];
    return [{ label: t('files.fx.ai_release'), icon: 'bot', run: () => release(place, path, true) }];
  }
  async function release(place, path, released) {
    try { await api('/api/files/ai', { place, path, released }); S.released = await api('/api/files/ai'); if (atStart()) { if (startBox.querySelector('[data-place]')) renderStart(); } else render(); toast(t(released ? 'files.fx.ai_released' : 'files.fx.ai_ended')); } catch (e) { fail(e); }
  }
  const ADD_MACHINE = '/files/machines/add';
  /** The one line of Google Drive's menu (decision 80): the page where the connection is seen, made new or ended. */
  function manageItem() { return { label: t('files.fx.drive_manage'), icon: 'sliders', run: driveWindow }; }
  /** "Remove machine" of a machine's menu (decision 69): an own machine is removed from Files, a JulOS machine only forgets its saved logon; both ask first. */
  function machineItems(place) { return [...accessItem(place), machineItem(place)]; }
  /** "Read only" of a machine (decision 139): ticked or not, one press changes it. A machine nobody signed in to has none; there the sign-in asks. */
  const accessOf = (place) => S.places.find((x) => x.id === place)?.access ?? null;
  function accessItem(place) { const now = accessOf(place); return now ? [{ label: t('files.access_read'), checked: now === 'read', run: () => setAccess(place, now !== 'read') }] : []; }
  async function setAccess(place, readOnly) {
    try {
      await api('/api/files/machines/access', { id: place, readOnly });
      S.places = S.places.map((p) => (p.id === place ? { ...p, access: readOnly ? 'read' : 'write' } : p));
      toast(t(readOnly ? 'files.fx.access_reads' : 'files.fx.access_writes'));
      if (S.place === place && !atStart()) await reload();
    } catch (e) { fail(e); }
  }
  function machineItem(place) {
    const julos = place.startsWith('h-');
    return { label: t(julos ? 'files.fx.machine_forget' : 'files.fx.machine_remove'), icon: 'trash', run: () => removeMachine(place) };
  }
  /** Removing deletes a remembered password, so it is a critical step (decision 72): the server asks on a page of its own, the script only goes there. */
  function removeMachine(place) { location.assign(`/files/machines/remove?id=${encodeURIComponent(place)}`); }

  function visible() {
    const base = S.found ? S.found.entries : S.entries;
    let rows = base.filter((e) => (S.hidden || !e.name.startsWith('.')) && (S.found || !S.filter || e.name.toLowerCase().includes(S.filter)));
    const { key: k, dir } = S.sort;
    const cmp = {
      name: (a, b) => collator.compare(a.name, b.name),
      mod: (a, b) => (a.modified < b.modified ? -1 : a.modified > b.modified ? 1 : 0),
      made: (a, b) => ((a.made ?? '') < (b.made ?? '') ? -1 : (a.made ?? '') > (b.made ?? '') ? 1 : 0),
      type: (a, b) => collator.compare(typeLabel(a), typeLabel(b)) || collator.compare(a.name, b.name),
      size: (a, b) => a.size - b.size || collator.compare(a.name, b.name),
    }[k];
    rows = rows.slice().sort((a, b) => (a.path === SHARED ? -1 : b.path === SHARED ? 1 : a.openable === b.openable ? dir * cmp(a, b) : a.openable ? -1 : 1));      // folders stay first, "Shared with me" before them
    return rows;
  }
  const typeLabel = (e) => (e.openable ? t('files.fx.type_folder') : extOf(e.name) ? t('files.fx.type_file', extOf(e.name).toUpperCase()) : t('files.fx.type_plain'));

  // ---------- a big folder is drawn as a window (decision 112): only the lines in sight and some around them are in the page, and gaps hold the place of the others, so the scroll bar is true and a jump to the end is one step ----------
  const DRAW = 300, AHEAD = 40;          // entries: from how many on, and how many before and after what is in sight (at least four lines)
  let win = null;
  function gap(mode) {
    const bare = (n) => { for (const [k, v] of [['padding', '0'], ['border', '0'], ['background', 'none'], ['box-shadow', 'none']]) n.style.setProperty(k, v, 'important'); return n; };
    if (mode === 'table') return bare(el('tr', { 'aria-hidden': 'true' }, bare(el('td', { colspan: [...headRow.children].filter((h) => !h.hidden).length }))));
    const n = el('div', { 'aria-hidden': 'true' });
    if (mode === 'tiles') n.style.gridColumn = '1 / -1'; else n.style.flex = '0 0 100%';
    return n;
  }
  const stretch = (node, px) => { (win.mode === 'table' ? node.firstChild : node).style[win.mode === 'list' ? 'width' : 'height'] = Math.max(0, Math.round(px)) + 'px'; };
  function draw(box, make, mode) {
    win = null;
    if (S.rows.length <= DRAW) { box.replaceChildren(...S.rows.map(make)); return; }
    win = { box, make, mode, nodes: new Map(), above: gap(mode), below: gap(mode), per: 1, pitch: 0, from: 0, to: 0 };
    put(0, DRAW);
    measure();
    if (listBox.scrollTop || listBox.scrollLeft) sync();
  }
  function put(from, to) {
    const old = win.nodes, nodes = win.nodes = new Map();
    for (let i = from; i < to; i++) nodes.set(i, old.get(i) ?? dress(win.make(S.rows[i], i)));
    win.from = from; win.to = to;
    size();
    win.box.replaceChildren(win.above, ...nodes.values(), win.below);
  }
  function size() {
    const lines = Math.ceil(S.rows.length / win.per);
    stretch(win.above, (win.from / win.per) * win.pitch);
    stretch(win.below, (lines - Math.ceil(win.to / win.per)) * win.pitch);
  }
  /** How many entries a line holds and how far one line is from the next, from what is drawn (a line is a column in the compact list, which runs to the right). */
  function measure() {
    if (!win) return;
    const start = (n) => { const b = n.getBoundingClientRect(); return win.mode === 'list' ? b.left : b.top; };
    const at = [...win.nodes.values()].map(start), per = at.filter((x) => Math.abs(x - at[0]) < 2).length, lines = Math.floor((at.length - 1) / per);
    if (!lines || !(at.at(-1) > at[0])) return;          // not laid out (hidden): measured when it shows
    win.per = per; win.pitch = (at.at(-1) - at[0]) / lines;
    size();
  }
  function sync() {
    if (!win) return;
    if (!win.pitch) measure();
    if (!win.pitch) return;
    const side = win.mode === 'list', n = S.rows.length, box = listBox.getBoundingClientRect(), top = win.above.getBoundingClientRect();
    const past = side ? box.left - top.left : box.top - top.top, view = side ? listBox.clientWidth : listBox.clientHeight;
    const ahead = Math.max(4, Math.ceil(AHEAD / win.per)), near = Math.min(5, ahead - 2);
    const a = Math.max(0, Math.floor(past / win.pitch)), z = Math.ceil((past + view) / win.pitch), first = win.from / win.per, last = win.to / win.per;
    if ((win.from === 0 || a >= first + near) && (win.to >= n || z <= last - near)) return;
    put(Math.max(0, Math.min(a - ahead, Math.ceil(n / win.per) - ahead)) * win.per, Math.min(n, (z + ahead) * win.per));
  }
  let syncing = 0;
  listBox.addEventListener('scroll', () => { if (win && !syncing) syncing = requestAnimationFrame(() => { syncing = 0; sync(); }); }, { passive: true });
  new ResizeObserver(() => { if (win) requestAnimationFrame(() => { measure(); sync(); }); }).observe(listBox);
  // ---------- "Page x of y" ----------
  /** The number of the first entry in sight (of a line of tiles its last one: the page a jump went to may begin inside the line); at the end of the list the last one (its page may be too short to stand at the top). */
  function firstSeen() {
    const side = S.view === 'list' && !phone(), box = listBox.getBoundingClientRect(), n = S.rows.length;
    if (side ? listBox.scrollLeft && listBox.scrollLeft + listBox.clientWidth >= listBox.scrollWidth - 2 : listBox.scrollTop && listBox.scrollTop + listBox.clientHeight >= listBox.scrollHeight - 2) return n - 1;
    const edge = (side ? box.left : box.top + headHeight()) + 2, end = (r) => { const b = r.getBoundingClientRect(); return side ? b.right : b.bottom; };
    if (win?.pitch) { const at = win.above.getBoundingClientRect(); return Math.min(n - 1, Math.max(0, Math.floor((edge - (side ? at.left : at.top)) / win.pitch)) * win.per + win.per - 1); }
    const all = [...rowsOf()], i = Math.max(0, all.findIndex((r) => end(r) > edge)), line = all[i]?.getBoundingClientRect();
    return i + all.slice(i + 1).filter((r) => { const b = r.getBoundingClientRect(); return side ? b.left === line.left : b.top === line.top; }).length;
  }
  const headHeight = () => (S.view === 'tiles' || phone() ? 0 : headRow.getBoundingClientRect().height);          // the head of the table stays above the rows
  function paintPages() {
    if (!pages?.show) return;
    const n = atStart() ? 0 : S.rows.length, size = Number(pages.dataset.size), was = pageKey.hidden + pageWords();
    pageKey.hidden = n <= size;
    if (!pageKey.hidden) pages.show(Math.floor(firstSeen() / size) + 1, n);
    if (was !== pageKey.hidden + pageWords()) { if (phone()) paintHeadLines(); fitPill(); }
  }
  customElements.whenDefined('b-pager').then(paintPages);
  pages?.addEventListener('b-size', paintPages);
  pages?.addEventListener('b-page', (ev) => {
    const i = (ev.detail.page - 1) * Number(pages.dataset.size), side = S.view === 'list' && !phone(), box = listBox.getBoundingClientRect();
    if (win && !win.pitch) measure();
    let by;
    if (win?.pitch) { const at = win.above.getBoundingClientRect(), to = Math.floor(i / win.per) * win.pitch; by = side ? at.left - box.left + to : at.top - box.top + to; }
    else { const at = bodyBox.querySelector(`[data-i="${i}"]`)?.getBoundingClientRect(); if (!at) return; by = side ? at.left - box.left : at.top - box.top; }
    if (side) listBox.scrollLeft += by; else listBox.scrollTop += by - headHeight();
    sync(); paintPages();
  });
  let paging = 0;
  listBox.addEventListener('scroll', () => { if (!paging) paging = requestAnimationFrame(() => { paging = 0; paintPages(); }); }, { passive: true });
  /** Brings an entry into sight, also one that is not drawn. */
  function reveal(i) {
    if (win && !win.nodes.has(i) && win.pitch) {
      const top = win.above.getBoundingClientRect(), box = listBox.getBoundingClientRect(), to = Math.floor(i / win.per) * win.pitch;
      if (win.mode === 'list') listBox.scrollLeft += top.left - box.left + to - listBox.clientWidth / 2; else listBox.scrollTop += top.top - box.top + to - listBox.clientHeight / 2;
      sync();
    }
    bodyBox.querySelector(`[data-i="${i}"]`)?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
  }
  /** How a drawn entry looks: chosen, under the keys, cut. */
  function dress(r) {
    const path = S.rows[r.dataset.i]?.path, on = S.sel.has(path), box = r.querySelector('.t-check');
    if (box) box.checked = on;
    r.classList.toggle('sel', on);
    r.classList.toggle('selected', on);
    r.setAttribute('aria-selected', String(on));
    r.classList.toggle('cur', Number(r.dataset.i) === S.cursor);
    r.classList.toggle('cut', S.clip?.mode === 'cut' && S.clip.place === S.place && S.clip.paths.includes(path));
    return r;
  }

  function renderList() {
    if (atStart()) return;
    S.rows = visible();
    for (const th of [thName, thMod, thMade, thSize]) {
      if (th.dataset.key === S.sort.key) th.setAttribute('aria-sort', S.sort.dir > 0 ? 'ascending' : 'descending'); else th.removeAttribute('aria-sort');
    }
    // a search names the folder of each hit in a column of its own, in place of the date
    headWhere.hidden = !S.found; thMod.hidden = !!S.found; thMade.hidden = !showsMade(); paintCols();
    // nothing to show: one calm message in the middle of the list (not a tile); a search the server has not answered yet says so
    const waiting = S.filter.length >= 2 && canSearch() && !S.found;
    const none = !S.rows.length, mode = S.view === 'tiles' ? 'tiles' : S.view === 'list' && !phone() ? 'list' : 'table';
    bodyBox.className = 'fx-tbody' + (mode === 'tiles' && !none ? ' fx-grid' : '') + (none ? ' fx-tbody-empty' : '') + (S.found ? ' fx-hits' : '');
    const note = S.truncated || S.found?.truncated ? el('div', { class: 'fx-note', text: t(S.found && !ownPlace() ? 'files.fx.search_cut' : 'files.fx.truncated') }) : null;
    if (none) {
      bodyBox.replaceChildren(el('div', { class: 'empty' }, el('span', { class: 'empty-mark' }, icon(S.filter ? 'search' : 'folder')),
        el('p', { class: 'empty-title', text: waiting ? t('files.fx.searching') : S.found ? t('files.fx.no_found', S.found.query) : S.filter ? t(canSearch() ? 'files.fx.no_match' : 'files.fx.no_match_here') : t('files.fx.empty') }),
        S.filter && !waiting ? el('button', { type: 'button', class: 'btn', onclick: () => { resetFilter(); renderList(); } }, icon('x'), el('span', { text: t('files.fx.filter_reset') })) : null));
      listBox.append(status);
    } else if (mode === 'table') {
      panel.append(status);
      bodyBox.replaceChildren(panel);
      draw(tbody, row, mode);
    } else {
      listBox.append(status);
      draw(bodyBox, mode === 'tiles' ? tile : listRow, mode);
    }
    if (note) bodyBox.append(note);
    paintSel(); paintPages();
  }
  const check = () => el('span', { class: 'fx-check', 'aria-hidden': 'true' }, icon('check'));
  const plainIco = (e) => el('span', { class: 'fx-ico' }, icon(e.openable ? 'folder' : 'file'));
  const typeBadge = (e, cls) => el('span', { class: `fx-ico fx-badge fx-b-${cls}`, 'aria-hidden': 'true', text: extOf(e.name).slice(0, 4) });
  /** The picture of an entry: a thumbnail (the grey icon when the door has none), a coloured badge with the extension, the folder, or the grey sheet. */
  function fileIco(e, place = S.place) {
    if (e.openable) return plainIco(e);
    const b = badgeOf(e.name);
    if (b) return typeBadge(e, b);
    if (!thumbOf(e)) return plainIco(e);
    const img = el('img', { alt: '', loading: 'lazy', decoding: 'async', src: thumbUrl(place, e.path) });
    const box = el('span', { class: 'fx-ico fx-thumb' }, img);
    // the picture shows only once it has loaded; a busy door (many pictures at once) gets one more try a moment later; then the badge of the type, the size of any other file's (user test F06)
    img.addEventListener('load', () => img.classList.add('loaded'));
    img.addEventListener('error', () => { if (img.dataset.again) { box.replaceWith(typeBadge(e, 'txt')); return; } img.dataset.again = '1'; setTimeout(() => { img.src = thumbUrl(place, e.path) + '&again=1'; }, 1500); });
    return box;
  }
  /** Where a search hit lies: the place and the folders above it. */
  const hitWhere = (e) => [placeName(S.place), ...partsOf(S.place, parentOf(e.path))].join(' › ');
  /** One row of the table: the box that chooses, the name with its picture (and, on a phone, size and date under it), date, size, and the "⋯" that opens the row's menu. */
  function row(e, i) {
    const size = e.openable ? '' : bytes(e.size), where = S.found ? hitWhere(e) : '';
    const more = el('button', { type: 'button', class: 'btn tbl sm ghost icon-only', title: t('files.fx.more'), 'aria-label': t('files.fx.more') }, icon('more'));
    const r = el('tr', { class: 't-row fx-row' + (e.name.startsWith('.') ? ' dim' : ''), 'data-i': i, draggable: canWrite() ? 'true' : false },
      el('td', { class: 'c-sel' }, el('input', { class: 't-check', type: 'checkbox', 'aria-label': e.name })),
      el('td', { class: 'c-title' },
        el('div', { class: 't-name line' }, fileIco(e), el('span', { class: 't-text fx-nm', text: e.name, title: e.name }), e.openable ? aiMark(S.place, e.path) : null),
        el('div', { class: 't-sub-m' }, (S.found ? [where] : [size, when(e.modified)]).map((x) => el('span', { text: x })))),
      S.found ? el('td', { class: 'c-col m-hide', text: where, title: where }) : el('td', { class: 'c-col m-hide', text: showsMade() ? dated(e.modified, e.changedBy) : when(e.modified) }),
      showsMade() ? el('td', { class: 'c-col m-hide', text: dated(e.made, e.madeBy) }) : null,
      el('td', { class: 'c-col m-hide', text: size }),
      el('td', { class: 'c-act' }, el('div', { class: 't-acts' }, ...rowKeys(e), el('span', { class: 't-more' }, more))));
    wireEntry(r, e, i);
    return r;
  }
  /** The actions of a row as symbols where there is room (the owner, 22 Dec: a table on a computer), the rest behind its "⋮"; a phone has the "⋮" alone. */
  const roomy = matchMedia('(min-width: 1100px)');
  roomy.addEventListener('change', () => { if (!atStart()) renderList(); });
  function rowKeys(e) {
    if (!roomy.matches) return [];
    const k = (ic, label, run, can = true) => el('button', { type: 'button', class: 'btn tbl ghost icon-only' + (ic === 'trash' ? ' danger' : ''), title: label, 'aria-label': `${label}: ${e.name}`, disabled: !can, tabindex: '-1',
      onclick: (ev) => { ev.stopPropagation(); run(); } }, icon(ic));
    return [k('download', t(e.openable ? 'files.fx.download_zip' : 'files.fx.download'), () => fetchFiles([e]), !(e.openable && isRootPlace(S.place))),
      k('edit', t('files.fx.rename'), () => { S.sel = new Set([e.path]); paintSel(); rename(e); }, canWrite()), k('trash', t('files.fx.delete'), () => remove([e]), canWrite())];
  }
  /** The compact list (decision 60): names in columns. */
  function listRow(e, i) {
    const r = el('div', { class: 'fx-row' + (e.name.startsWith('.') ? ' dim' : ''), role: 'row', 'data-i': i, draggable: canWrite() ? 'true' : false },
      check(), el('div', { class: 'fx-c fx-c-name', role: 'gridcell' }, fileIco(e), el('span', { class: 'fx-nm', text: e.name, title: e.name }), e.openable ? aiMark(S.place, e.path) : null));
    wireEntry(r, e, i);
    return r;
  }
  function tile(e, i) {
    const r = el('div', { class: 'fx-tile' + (e.name.startsWith('.') ? ' dim' : ''), role: 'row', 'data-i': i, draggable: canWrite() ? 'true' : false },
      check(), el('span', { class: 'fx-tfig' }, e.openable ? icon('folder', 'fx-ico-big') : fileIco(e)), el('span', { class: 'fx-nm', text: e.name, title: S.found ? `${e.name}\n${hitWhere(e)}` : e.name }), e.openable ? aiMark(S.place, e.path) : null);
    wireEntry(r, e, i);
    return r;
  }
  function wireEntry(r, e, i) {
    const pick = () => { if (!S.sel.has(e.path)) { S.sel = new Set([e.path]); S.anchor = S.cursor = i; paintSel(); } };
    // a finger held down opens the menu (the owner, 22 Dec) and starts nothing by itself: its first line "Choose" starts the selection; a right click is the menu of the mouse, as before
    holdable(r, (x, y, held) => {
      if (!held) { pick(); openMenu(entryItems(), x, y, r); return; }
      const picking = S.sel.size > 0;
      if (picking) { if (!S.sel.has(e.path)) toggle(e, i); } else { S.sel = new Set([e.path]); S.anchor = S.cursor = i; }      // the lines of the menu are about this entry; nothing is painted until "Choose"
      openMenu([{ label: t('files.fx.select'), icon: 'check', keep: true, run: () => paintSel() }, { sep: true }, ...entryItems()], x, y, r, false,
        picking ? null : () => { S.sel.clear(); S.anchor = -1; });
    });
    r.addEventListener('auxclick', (ev) => { if (ev.button === 1) { ev.preventDefault(); openInTab(e); } });
    r.addEventListener('dragstart', (ev) => {
      if (!S.sel.has(e.path)) { S.sel = new Set([e.path]); paintSel(); }
      ev.dataTransfer.setData('application/x-fx', JSON.stringify({ place: S.place, paths: [...S.sel] }));
      ev.dataTransfer.effectAllowed = 'copyMove';
    });
    if (e.openable) dropTarget(r, () => ({ place: S.place, path: e.path }));
    // a click opens (the owner, 22 Dec); choosing is the box, Ctrl or Shift with a click as in Windows, the keys, or "Choose" in the menu of a long press; in a selection a tap chooses and unchooses
    r.addEventListener('click', (ev) => {
      if (ev.target.closest('.t-check, .fx-check')) { if (ev.shiftKey && S.anchor >= 0) { range(i, true); paintSel(); } else toggle(e, i); return; }
      const more = ev.target.closest('.t-more');
      if (more) { pick(); const at = more.getBoundingClientRect(); openMenu(entryItems(), at.right, at.bottom + 4, more.firstChild); return; }
      if (ev.shiftKey) { if (S.anchor < 0) S.anchor = Math.max(S.cursor, 0); range(i, ev.ctrlKey || ev.metaKey); }
      else if (ev.ctrlKey || ev.metaKey || (S.touch && S.sel.size)) toggle(e, i);
      else { if (ev.detail < 2) open(e); return; }      // the second click of a double click must not open what moved under the pointer
      paintSel();
    });
  }
  /**
   * The menu of a thing: a long press of a finger or a right click calls `menu(x, y, held)` (`held`: by a finger). The tap that ends a long press does nothing, the browser marks no text and shows no menu of its own, and a finger never drags
   * (the browser's own drag would cancel the press); a mouse drags as before.
   */
  function holdable(node, menu) {
    const drag = node.draggable;
    let timer = null, held = false, at = null;
    const stop = () => { clearTimeout(timer); timer = null; };
    const fire = () => { stop(); if (held || !at) return; held = true; navigator.vibrate?.(10); menu(at.x, at.y, true); };
    node.style.userSelect = node.style.webkitUserSelect = 'none';
    node.style.webkitTouchCallout = 'none';
    node.addEventListener('pointerdown', (ev) => { node.draggable = drag && ev.pointerType !== 'touch'; if (ev.pointerType !== 'touch') held = false; });
    node.addEventListener('touchstart', (ev) => {
      stop(); held = false; at = null;
      if (ev.touches.length !== 1) return;
      at = { x: ev.touches[0].clientX, y: ev.touches[0].clientY };
      timer = setTimeout(fire, 480);
    }, { passive: true });
    node.addEventListener('touchmove', (ev) => { if (at && Math.hypot(ev.touches[0].clientX - at.x, ev.touches[0].clientY - at.y) > 10) stop(); }, { passive: true });
    node.addEventListener('touchcancel', stop, { passive: true });
    node.addEventListener('touchend', (ev) => { stop(); if (held && ev.cancelable) ev.preventDefault(); });
    node.addEventListener('contextmenu', (ev) => {
      ev.preventDefault(); ev.stopPropagation();
      if (S.touch) fire(); else menu(ev.clientX, ev.clientY, false);
    });
    node.addEventListener('click', (ev) => { if (held) { held = false; ev.preventDefault(); ev.stopImmediatePropagation(); } }, true);
  }
  function toggle(e, i) { if (S.sel.has(e.path)) S.sel.delete(e.path); else S.sel.add(e.path); S.anchor = S.cursor = i; paintSel(); }
  function range(i, add = false) {
    const [a, b] = [Math.min(S.anchor, i), Math.max(S.anchor, i)];
    const span = S.rows.slice(a, b + 1).map((x) => x.path);
    S.sel = new Set(add ? [...S.sel, ...span] : span);
    S.cursor = i;
  }
  const chosen = () => S.rows.filter((e) => S.sel.has(e.path));
  const clearSel = () => { S.sel.clear(); paintSel(); };
  function selectAll() { if (S.partial) { S.wantsAll = true; headCheck.checked = false; return; } S.sel = S.sel.size === S.rows.length ? new Set() : new Set(S.rows.map((e) => e.path)); S.anchor = 0; paintSel(); }

  function paintSel() {
    if (S.sel.size) S.wantsAll = false;          // something else was chosen meanwhile
    for (const r of rowsOf()) dress(r);
    const sel = chosen(), n = sel.length;
    root.classList.toggle('fx-picking', n > 0);
    ptop.classList.toggle('fx-picking', n > 0);
    panel.classList.toggle('selecting', phone() && n > 0);
    headCheck.checked = n > 0 && n === S.rows.length;
    headCheck.indeterminate = n > 0 && n < S.rows.length;
    const files = sel.filter((e) => !e.openable);
    const total = sum(files);
    const size = files.length ? bytes(total) : '';
    // the pill knows what the folder and the selection allow
    const w = canWrite();
    paintDock();
    dNew.disabled = dUpload.disabled = bAdd.disabled = !w;
    dShare.disabled = !(n === 1 && !sel[0].openable && hasBin(S.place));
    dPaste.hidden = !S.clip || viewNow() === 'trash';
    dPaste.disabled = !w;
    pNew.hidden = !atHome() && (!w || n > 0);
    // the foot of the table: the count with the right singular, the choice and its size
    if (!atStart()) {
      const count = (n, one, many) => (n === 1 ? t(one) : t(many, num(n)));
      const shown = S.rows.length, all = S.found ? shown : S.entries.length;
      statusRow.replaceChildren(el('span', { text: [count(shown, 'files.fx.n_item_one', 'files.fx.n_items') + (shown < all ? ` (${t('files.fx.of_n', num(all))})` : ''), n ? t('files.fx.n_selected', n) : '', size, S.partial ? t('files.fx.loading') : '', S.writable ? '' : t('files.fx.read_only')].filter(Boolean).join(' · ') }));
    }
    // the phone's top bar and pill
    pOver.textContent = n ? size : t('files.fx.phone_title');
    pName.textContent = n ? t('files.fx.n_selected', n) : viewNow() ? t('files.fx.nav_' + viewNow()) : atStart() ? startTitle : titleOf(S.place, S.path) || placeName(S.place);
    pLeft.replaceChildren(icon(n ? 'x' : 'left')); pLeft.hidden = atHome() && !n;
    pLeft.title = pLeft.ariaLabel = n ? t('files.fx.clear') : t('files.fx.back');
    pSearch.hidden = !!n || atStart();
    fitBar();
    paintPill(sel, size);
    paintBar(n);
    paintClip();
    paintDetails();
  }
  /**
   * The bar of places at the bottom of a phone (draft 1A, decision 114), in base's markup: Start, the person's own files, Shared, the NAS (else the first computer) and the bin. It makes room for the actions of a selection and for what waits to be pasted.
   */
  let bar = document.querySelector('.shell > .pill');
  // what base's own bar leads to besides the files, for the "⋮": the administration, where the person has one, and the settings
  const footPlaces = [...(bar?.querySelectorAll('.shell-tabs a.tab') ?? [])].filter((a) => !a.getAttribute('href').startsWith('/files')).map((a) => ({ label: a.textContent.trim(), icon: a.getAttribute('href').startsWith('/settings') ? 'sliders' : 'shield', run: () => location.assign(a.href) }));
  if (!bar) { bar = el('div', { class: 'pill' }); document.querySelector('.shell')?.append(bar); }
  function paintBar(n) {
    const show = phone() && !n && !S.clip;
    bar.style.display = show ? '' : 'none';
    if (!show) return;
    const machine = S.places.find((p) => placeIcon(p.id) === 'database') ?? S.places.find((p) => !p.local && !isDrive(p.id));
    const tab = (ic, label, place, here) => {
      const asleep = S.places.find((p) => p.id === place)?.asleep;
      const href = !place ? '/files?view=start' : place === BIN ? '/files?view=trash' : asleep ? `/files/wake?place=${encodeURIComponent(place)}` : url(place, '/');
      return el('a', { class: 'tab', href, 'aria-current': here ? 'page' : false, onclick: (ev) => { if (asleep) return; ev.preventDefault(); go(place, place && place !== BIN ? '/' : ''); } },
        el('span', { class: 'tab-pill' }, icon(ic)), el('span', { text: label }));
    };
    const at = (id) => !atStart() && S.place === id;
    bar.replaceChildren(el('nav', { class: 'shell-tabs', 'aria-label': t('files.fx.nav_places') }, el('div', { class: 'tabs-scroll' },
      tab('home', t('files.fx.tab_start'), '', atHome()), tab('folder', t('files.fx.tab_mine'), 'mine', at('mine')), tab(placeIcon('shared'), placeName('shared'), 'shared', at('shared')),
      machine ? tab(placeIcon(machine.id), placeName(machine.id), machine.id, at(machine.id)) : null, tab('trash', t('files.fx.nav_trash'), BIN, viewNow() === 'trash'))));
  }
  function paintPill(sel, size) {
    const n = sel.length;
    pill.hidden = !(n > 0 && phone());
    if (pill.hidden) return;
    const b = (ic, label, run, cls = '') => el('button', { type: 'button', class: `fx-pillbtn ${cls}`.trim(), onclick: run, disabled: false }, icon(ic), el('span', { text: label }));
    const w = canWrite();
    // the count stands once, in the top bar; the pill holds the actions only
    pill.replaceChildren(b('copy', t('files.fx.copy'), () => clipSet('copy')),
      ...(w ? [b('scissors', t('files.fx.cut'), () => clipSet('cut')), b('trash', t('files.fx.delete'), () => remove(sel), 'danger')] : []),
      b('more', t('files.fx.more'), (ev) => { const r = ev.currentTarget.getBoundingClientRect(); openMenu(phoneEntryItems(), r.left, r.top - 8, ev.currentTarget, true); }));
  }

  // ---------- the details pane (E2): a column on a computer, a bottom sheet on a phone ----------
  let detailsKey = '';
  function paintDetails() {
    const shown = !atStart() && detailsOn(), kind = paneKind();
    detailsBox.hidden = !shown;
    if (!shown) { detailsKey = ''; return; }
    const sel = chosen();
    const k = [kind, S.place, S.path, S.entries.length, ...sel.map((e) => e.path), phone(), sel.length === 1 ? S.linkMap.get(sel[0].path)?.length ?? 0 : ''].join('\n');
    if (k === detailsKey) return;
    detailsKey = k;
    // base's card with the picture, the name and base's facts (draft 2A); no buttons: opening, sharing and the rest are the click, the pill and the menu
    const facts = (rows) => el('div', { class: 'block vals' }, rows.filter((r) => r[1]).map(([a, b]) => el('div', { class: 'kv' }, el('span', { class: 'k', text: a }), el('span', { class: 'v', text: b }))));
    const title = (text) => el('h2', { class: 'ct fx-d-name', text });
    const figure = (node) => el('span', { class: 'ft-pic' }, node);       // without base's folder colour (violet), which is not the app's
    const none = () => el('p', { class: 'rm', text: t('files.fx.details_none') });
    let body;
    if (kind === 'preview') { detailsBox.replaceChildren(...previewOf(sel)); return; }
    if (sel.length === 1) {
      const e = sel[0], kind = kindOf(e);
      const plain = () => icon(e.openable ? 'folder' : 'file');
      let thumb = plain();
      if (thumbOf(e)) {
        // the thumb door first; a picture it cannot make is shown by the preview door when small enough, else by the icon
        thumb = el('img', { alt: '', src: thumbUrl(S.place, e.path) });
        thumb.addEventListener('error', () => {
          if (thumb.dataset.tried || e.size > S.previewMb * 1048576) { thumb.replaceWith(plain()); return; }
          thumb.dataset.tried = '1'; thumb.src = `/api/files/preview?${q(S.place, e.path)}`;
        });
      } else if (kind === 'image' && !e.openable && e.size <= S.previewMb * 1048576) thumb = el('img', { alt: '', src: `/api/files/preview?${q(S.place, e.path)}` });
      body = [figure(thumb, e.openable), title(e.name),
        facts([[t('files.fx.type'), typeLabel(e)], [t('files.fx.size'), e.openable ? '' : e.size < 1024 ? bytes(e.size) : `${bytes(e.size)} (${e.size.toLocaleString(lang)} B)`], [t('files.fx.modified'), dated(e.modified, e.changedBy)], [t('files.fx.col_made'), dated(e.made, e.madeBy)], [t('files.fx.place'), [placeName(S.place), ...partsOf(S.place, parentOf(e.path))].join(' › ')]]),
        S.linkMap.get(e.path)?.length ? linksRow(S.linkMap.get(e.path)) : null];
    } else if (sel.length > 1) {
      const total = sum(sel.filter((e) => !e.openable));
      body = [title(t('files.fx.n_selected', sel.length)), facts([[t('files.fx.size'), bytes(total)]]),
        el('ul', { class: 'list' }, sel.slice(0, 8).map((e) => el('li', {}, el('div', { class: 'row' }, el('div', { class: 'g' }, el('span', { class: 'rn', text: e.name }), el('span', { class: 'rm', text: e.openable ? '' : bytes(e.size) }))))))];
    } else {
      body = [figure(icon('folder'), true), title(titleOf(S.place, S.path) || placeName(S.place)),
        facts([[t('files.fx.entries_label'), String(S.entries.length)], [t('files.fx.place'), [placeName(S.place), ...partsOf(S.place, S.path)].join(' › ')]]), none()];
    }
    detailsBox.replaceChildren(...body.filter(Boolean));
  }
  /** The preview pane: the chosen file large (a picture by the thumb or preview door, anything else by its badge and an Open button), a folder by its icon. */
  function previewOf(sel) {
    if (sel.length === 0) return [el('p', { class: 'rm', text: t('files.fx.details_none') })];
    if (sel.length > 1) return [el('div', { class: 'fx-pv-fig' }, icon('file', 'fx-d-big')), el('h2', { class: 'ct fx-d-name', text: t('files.fx.n_selected', sel.length) })];
    const e = sel[0];
    const badge = () => el('div', { class: 'fx-pv-fig' }, e.openable ? icon('folder', 'fx-d-big') : typeBadge(e, badgeOf(e.name) || 'txt'));
    let fig = badge();
    if (!e.openable && kindOf(e) === 'image' && e.size <= S.previewMb * 1048576) fig = el('img', { class: 'fx-pv-img', alt: '', src: `/api/files/preview?${q(S.place, e.path)}` });
    else if (!e.openable && thumbOf(e)) fig = el('img', { class: 'fx-pv-img', alt: '', src: thumbUrl(S.place, e.path) });
    if (fig.tagName === 'IMG') fig.addEventListener('error', () => fig.replaceWith(badge()));
    return [fig, el('h2', { class: 'ct fx-d-name', text: e.name })];
  }


  // ---------- the start page (decision 84, the owner's draft 1A): the places as tiles, what was opened lately, the favourites. Base's classes only, no style of the explorer's own ----------
  const when2 = (iso) => {
    const d = new Date(iso), now = new Date(), day = (x) => new Date(x.getFullYear(), x.getMonth(), x.getDate()).getTime();
    const time = d.toLocaleTimeString(lang, { hour: '2-digit', minute: '2-digit' });
    const diff = Math.round((day(now) - day(d)) / 86400000);
    return diff === 0 ? t('files.fx.today', time) : diff === 1 ? t('files.fx.yesterday', time) : d.toLocaleDateString(lang, { weekday: 'short', day: '2-digit', month: '2-digit' });
  };
  /** A link that stays in this tab of the explorer; with a modifier key the browser's own way applies. A middle click opens a tab of the explorer. */
  const linkTo = (a, run, tab) => {
    a.addEventListener('click', (ev) => { if (ev.ctrlKey || ev.metaKey || ev.shiftKey) return; ev.preventDefault(); run(); });
    if (tab) a.addEventListener('auxclick', (ev) => { if (ev.button === 1) { ev.preventDefault(); newTab(tab); } });
    return a;
  };
  const section = (title, ...kids) => el('section', { class: 'stack' }, el('h2', { class: 'ct', text: title }), ...kids);
  const RECENT_SHOWN = 6, RECENT_WIDTH = 162;      // a tile of base's file grid and its gap: a wide screen shows as many as one row holds
  const CAT = { pdf: 8, doc: 0, xls: 3, arc: 7, txt: 4, md: 4, vid: 2, aud: 5 };      // base's colour of a kind of file
  /** A file opened lately as a tile of files (base's ftile): its thumbnail or the ending of its name, the name and when it was opened. */
  function recentTile(r) {
    const name = titleOf(r.place, r.path), e = { name, path: r.path, openable: false, size: 0 };
    const where = [placeName(r.place), ...partsOf(r.place, parentOf(r.path))].join(' › ');
    const ending = () => el('span', { class: `ft-pic file cat-${CAT[badgeOf(name)] ?? 6}` }, el('b', { text: extOf(name).slice(0, 5).toUpperCase() }));
    let pic;
    if (thumbOf(e)) {
      const img = el('img', { alt: '', loading: 'lazy', decoding: 'async', width: '120', height: '120', src: thumbUrl(r.place, r.path) });
      pic = el('span', { class: 'ft-pic' }, img);
      img.addEventListener('error', () => pic.replaceWith(ending()));
    } else pic = ending();
    const a = el('a', { class: 'ftile', href: url(r.place, parentOf(r.path)), title: `${where} › ${name}` }, pic, el('span', { class: 'ft-name', text: name }), el('span', { class: 'ft-meta', text: when2(r.at) }));
    return el('li', {}, linkTo(a, () => open(e, r.place)));
  }
  function favChip(p) {
    const name = titleOf(p.place, p.path) || placeName(p.place);
    const a = el('a', { class: 'chip', href: url(p.place, p.path), title: `${placeName(p.place)} · ${name}` }, icon('star'), name);
    holdable(a, (x, y) => openMenu(nodeItems(p.place, p.path), x, y, a));
    return linkTo(a, () => go(p.place, p.path), { place: p.place, path: p.path });
  }
  function renderStart() {
    const d = S.startData ?? { drives: [], recent: [] };
    const places = S.places.map((p) => placeTile(p, d.drives.find((x) => x.place === p.id)));
    if (d.driveOffer) {
      const offer = driveTile('external', t('files.drive.title'), '/drive/connect?go=1', { rests: true, act: ['plug', t('files.fx.tap_connect')] });
      Object.assign(offer.link, { target: '_blank', rel: 'opener' });
      offer.link.addEventListener('click', () => { S.drivePending = true; });
      places.push(offer);
    }
    const recent = d.recent.slice(0, wide.matches ? Math.max(RECENT_SHOWN, Math.floor(startBox.clientWidth / RECENT_WIDTH)) : RECENT_SHOWN).map(recentTile);
    // no counts, no hint texts, and a section with nothing in it is not shown (the owner's calm start page)
    startBox.replaceChildren(...[
      section(t('files.fx.start_places'), placesGrid(places)),
      recent.length ? section(t('files.fx.start_recent'), el('ul', { class: 'fgrid' }, recent)) : null,
      S.pins.length ? section(t('files.fx.start_favorites'), el('div', { class: 'chips' }, S.pins.map(favChip))) : null].filter(Boolean));
    askUsage();
  }
  /** The grid of the places: two in a row on a phone (base's file grid, 132 px and more), about 220 px each on a wide screen (the catalogue's grid; base has no tile grid of its own name yet). */
  function placesGrid(tiles) {
    const grid = el('div', { class: phone() ? 'fgrid' : 'cat-grid' }, tiles);
    if (!phone()) grid.style.gridTemplateColumns = 'repeat(auto-fill, minmax(220px, 1fr))';          // few places stay narrow on a wide screen, they are not stretched over it (the owner: narrower, more in a row)
    grid.style.gridAutoRows = '1fr';          // every tile as high as the highest, in every row (the owner: all the same size)
    return grid;
  }
  matchMedia('(max-width: 899px)').addEventListener('change', () => { if (startBox.querySelector('[data-place]')) renderStart(); });          // only the start page itself, never the bin or the links in its box
  /**
   * One place as a tile (base's card with one row, the whole tile one link). Every tile has the same three lines: the name with its tag, the meter and one line of words. The meter and the line keep their place when nothing is known, so the tiles are
   * all as high and nothing moves when the answer of a machine arrives (SHELL-02). The icon stands on the app's colour; on the pale plate when the place rests and a tap wakes or connects it first (`rests`).
   */
  function driveTile(ic, name, href, { tag = null, line = '', rests = false, act = null, ai = null } = {}) {
    const bar = el('i', { class: 'mfill meter-w-0' });
    const meter = el('div', { class: 'meter-row bare' }, el('span', { class: 'meter' }, bar));
    meter.style.visibility = 'hidden';
    const words = el('span', { class: 'rm', text: line || '\u00a0' });
    // under the name: the meter and the words, or a button when a tap has to do something first (wake, connect, sign in). The whole tile is the link, so the button is only drawn; its place is as high either way, nothing moves when one takes the other's place
    const foot = el('div', { class: 'stack s' }, meter, words);
    foot.style.minHeight = '40px';
    const showAct = (a) => foot.replaceChildren(...(a ? [el('div', { class: 'line' }, el('span', { class: 'btn sm' }, icon(a[0]), el('span', { text: a[1] })))] : [meter, words]));
    if (act) showAct(act);
    // the tag stands in the name's line, never beside the text column (it would squeeze the meter); a tile without one keeps a hidden one, so the line is as high in every tile
    const mark = tag ?? el('span', { class: 'badge' }, '\u00a0');
    if (!tag) mark.style.visibility = 'hidden';
    // the icon's line holds the tag at its end; the name stands below over the whole width (it wraps between words, never cut beside a tag), then the meter and the words
    const top = el('div', { class: 'line between' }, el('span', { class: 'ico' + (rests ? ' themed' : '') + (phone() ? ' m' : '') }, icon(ic)), mark);
    const link = el('a', { class: 'row wrap', href }, el('div', { class: 'g' }, el('div', { class: 'stack s' }, top, ai ? el('div', { class: 'line' }, el('span', { class: 'rn', text: name }), ai) : el('span', { class: 'rn', text: name }), foot)));
    const card = el('section', { class: 'card flush' }, el('ul', { class: 'list' }, el('li', {}, link)));
    Object.assign(card, { link, meter, bar, words, showAct });
    return card;
  }
  /** A place as a tile: an own place knows what it holds (decision 65); a machine is asked once afterwards (askUsage) and fills its tile; a NAS that sleeps leads to the question whether to wake it (decision 71) and is not asked. */
  function placeTile(p, u) {
    const machine = !p.local && !isDrive(p.id);
    if (p.asleep) {
      const href = `/files/wake?place=${encodeURIComponent(p.id)}`;
      const asleep = driveTile(placeIcon(p.id), placeName(p.id), href, { rests: true, ai: aiMark(p.id, '/'), act: ['power', t('files.fx.tap_wake')], tag: el('span', { class: 'badge wait' }, icon('moon'), t('files.fx.asleep')) });
      holdable(asleep.link, (x, y) => openMenu([{ label: t('files.fx.open'), icon: 'folder', run: () => location.assign(href) }, ...aiItems(p.id, '/')], x, y, asleep.link));
      return asleep;
    }
    const card = driveTile(placeIcon(p.id), placeName(p.id), url(p.id, '/'), { ai: aiMark(p.id, '/'), line: isDrive(p.id) ? t('files.fx.drive_readonly') : '' });
    linkTo(card.link, () => go(p.id, '/'), { place: p.id, path: '/' });
    card.dataset.place = p.id;
    const own = () => (machine ? machineItems(p.id) : isDrive(p.id) ? [manageItem()] : []);
    holdable(card.link, (x, y) => openMenu([{ label: t('files.fx.open'), icon: 'folder', run: () => go(p.id, '/') }, { label: t('files.fx.open_tab'), icon: 'external', run: () => newTab({ place: p.id, path: '/' }) }, ...aiItems(p.id, '/'), ...own()], x, y, card.link));
    card.fill = (v, asked) => {
      if (isDrive(p.id)) return;
      const known = v?.totalBytes > 0 && v.freeBytes != null;
      const share = known ? Math.min(100, Math.max(0, Math.round((v.totalBytes - v.freeBytes) / v.totalBytes * 100))) : 0;
      card.meter.style.visibility = known ? '' : 'hidden';
      card.meter.classList.toggle('warn', share > 90);
      card.bar.className = `mfill meter-w-${share > 0 ? Math.max(2, share) : 0}`;
      if (known) for (const [k, val] of [['role', 'meter'], ['aria-label', t('files.fx.free_of', bytes(v.freeBytes), bytes(v.totalBytes))], ['aria-valuemin', '0'], ['aria-valuemax', '100'], ['aria-valuenow', String(share)]]) card.meter.setAttribute(k, val);
      const free = known ? phone() ? t('files.fx.free_n', bytes(v.freeBytes)) : t('files.fx.free_of', bytes(v.freeBytes), bytes(v.totalBytes)) : '';
      const said = free || (v?.usedBytes != null ? t('files.fx.usage_used', bytes(v.usedBytes)) : '') || v?.line;          // the words say what the bar shows
      card.words.textContent = said || '\u00a0';
      card.showAct(machine && asked && !said ? ['key', t('files.fx.usage_login')] : null);
    };
    card.fill(machine ? S.usage.get(p.id) : u, machine && S.usage.has(p.id));
    return card;
  }
  /** Asks every machine for its space ONCE after the start page shows (one door call each, the server keeps the answer a minute); the answer fills the card that is already there. */
  function askUsage() {
    for (const p of S.places.filter((x) => !x.local && !isDrive(x.id) && !x.asleep && !S.usage.has(x.id) && !S.asking.has(x.id))) {
      S.asking.add(p.id);
      api(`/api/files/usage?place=${encodeURIComponent(p.id)}`).then((v) => v ?? null, () => null).then((v) => {
        S.usage.set(p.id, v);
        for (const c of startBox.querySelectorAll('[data-place]')) if (c.dataset.place === p.id) c.fill(v, true);
      });
    }
  }

  // ---------- the recycle bin (decision 51): one list for My files and Shared ----------
  async function loadBin() {
    S.bin.sel.clear();
    try {
      const lists = await Promise.all(S.places.filter((x) => x.local).map(async (p) => (await api(`/api/files/trash?place=${encodeURIComponent(p.id)}`)).items.map((i) => ({ ...i, place: p.id }))));
      S.bin.items = lists.flat().sort((a, b) => (a.deleted < b.deleted ? 1 : a.deleted > b.deleted ? -1 : 0));
    } catch (e) { S.bin.items = []; fail(e); }
  }
  const dayRel = new Intl.RelativeTimeFormat(lang, { numeric: 'auto' });
  /** "today", "yesterday", "9 days ago": by calendar day, in the person's language (no words of our own). */
  const ago = (iso) => {
    const day = (x) => new Date(x.getFullYear(), x.getMonth(), x.getDate()).getTime();
    return dayRel.format(Math.round((day(new Date(iso)) - day(new Date())) / 86400000), 'day');
  };
  /** The folder a thing came from, by name: the place for the top folder. */
  const fromName = (place, path) => (parentOf(path) === '/' ? placeName(place) : nameOf(parentOf(path)));
  /** The picture of a bin entry: the folder, a badge with the type; a thumbnail is not offered for what is in the bin. */
  const binIco = (it) => (it.dir ? plainIco({ openable: true }) : typeBadge({ name: it.name }, badgeOf(it.name) || 'txt'));
  const viewHead = (title, hint, ...actions) => el('div', { class: 'fx-v-head' }, el('div', { class: 'fx-v-title' }, title ? el('h2', { class: 'fx-s-h', text: title }) : null, hint ? el('p', { class: 'fx-v-hint', text: hint }) : null), el('div', { class: 'fx-v-actions' }, actions));
  /** A list of the bin's or the links' kind in base's explorer table, as the folders have it: raised rows, the second line on a phone. `heads`: the columns between the name and the keys. */
  const sheet = (label, choose, heads, rows) => el('div', { class: 'panel table-panel t-explorer' + (choose ? ' has-select' : '') }, el('div', { class: 'table-wrap' }, el('table', { class: 'table rich', 'aria-label': label },
    el('thead', {}, el('tr', {}, choose ? el('th', { scope: 'col', class: 'c-sel' }, el('span', { class: 'sr-only', text: t('files.fx.select') })) : null, el('th', { scope: 'col', class: 'c-title', text: t('files.fx.col_name') }), heads.map((h) => el('th', { scope: 'col', class: 'c-col m-hide', text: h })),
      el('th', { scope: 'col', class: 'c-act' }, el('span', { class: 'sr-only', text: t('files.fx.more') })))),
    el('tbody', {}, rows))));
  const sheetRow = (box, ico, name, title, facts, keys, on = false) => el('tr', { class: 't-row' + (on ? ' sel selected' : ''), 'aria-selected': box ? String(on) : false }, box ? el('td', { class: 'c-sel' }, box) : null,
    el('td', { class: 'c-title' }, el('div', { class: 't-name line' }, ico, el('span', { class: 't-text fx-nm', text: name, title })), el('div', { class: 't-sub-m' }, facts.map((x) => el('span', { text: x })))),
    facts.map((x) => el('td', { class: 'c-col m-hide', text: x, title: x })), el('td', { class: 'c-act' }, el('div', { class: 't-acts' }, phone() ? el('span', { class: 't-more line' }, keys) : keys)));
  const sheetKey = (ic, label, run, danger = false) => { const b = btn(ic, label, (ev) => { ev.stopPropagation(); run(); }); b.className = 'btn tbl ghost icon-only' + (danger ? ' danger' : ''); return b; };
  function renderBin() {
    const items = S.bin.items, sel = S.bin.sel;
    for (const id of [...sel]) if (!items.some((i) => i.id === id)) sel.delete(id);
    const rows = items.map((it) => {
      const on = sel.has(it.id), box = el('input', { class: 't-check', type: 'checkbox', 'aria-label': it.name });
      box.checked = on;
      const r = sheetRow(box, binIco(it), it.name, it.name, [fromName(it.place, it.path), ago(it.deleted)], [sheetKey('undo', t('files.fx.bin_restore'), () => restoreBin([it.id]))], on);
      r.addEventListener('click', () => { if (sel.has(it.id)) sel.delete(it.id); else sel.add(it.id); renderBin(); });
      return r;
    });
    pName.textContent = sel.size ? t('files.fx.n_selected', num(sel.size)) : t('files.fx.nav_trash');
    paintHeadLines(); paintDock();
    startBox.replaceChildren(
      viewHead(side ? null : t('files.fx.nav_trash'), t('files.fx.bin_hint')),
      items.length ? sheet(t('files.fx.nav_trash'), true, [t('files.fx.place'), t('files.fx.col_deleted')], rows) : el('div', { class: 'fx-v-empty' }, icon('trash'), el('p', { text: t('files.fx.bin_none') })));
  }
  /** On a phone it stands in the bar's menu (a page's actions are up there), on a computer over the list. */
  const purgeSome = () => purgeBin({ ids: [...S.bin.sel] }, S.bin.sel.size === 1 ? t('files.fx.bin_purge_one') : t('files.fx.bin_purge_ask', num(S.bin.sel.size)));
  const emptyBin = () => purgeBin({ all: true }, t('files.fx.bin_empty_ask'));
  async function restoreBin(ids) {
    closeUndo();
    try {
      const r = await api('/api/files/trash/restore', { ids });
      if (r.restored?.length) toast(t('files.fx.restored_n', r.restored.length));
      if (r.error) fail({ code: r.error.includes('.') ? r.error : 'files.' + r.error }); else if (r.missing) fail({ code: 'files.trash_lost' });
    } catch (e) { fail(e); }
    await reload();
  }
  /** Deleting for good is asked once, and the base asks for the proof of the person (step-up) when the door says so. */
  async function purgeBin(body, text) {
    if (!await ask({ title: t('files.fx.delete_forever'), text, ok: t('files.fx.delete_forever'), danger: true })) return;
    try {
      if (body.all) { for (const p of S.places.filter((x) => x.local)) await api('/api/files/trash/delete', { place: p.id, all: true }); } else await api('/api/files/trash/delete', body);
      toast(t('files.fx.bin_deleted'));
    } catch (e) { fail(e); }
    await reload();
  }

  // ---------- shared links (decision 52): the list of the person's live links, and the line in the details ----------
  // The server keeps only the hash of a link's address (FILE-04), so an address can be copied only while this browser tab remembers it (sessionStorage, gone with the tab).
  const keepLinkUrl = (id, href) => { try { const m = JSON.parse(sessionStorage.getItem('files.linkurls') || '{}'); m[id] = href; sessionStorage.setItem('files.linkurls', JSON.stringify(m)); } catch { /* not remembered: no Copy button */ } };
  const linkUrlOf = (id) => { try { return JSON.parse(sessionStorage.getItem('files.linkurls') || '{}')[id] || ''; } catch { return ''; } };
  async function loadLinks() {
    try { S.links = (await api('/api/files/links')).sort((a, b) => (a.created < b.created ? 1 : -1)); } catch (e) { S.links = []; fail(e); }
  }
  /** The live links of the open folder's place by file path, for the line in the details (loaded after the folder; the pane repaints when they arrive). */
  async function loadLinkMap() {
    const place = S.place;
    if (!hasBin(place) || atStart()) { S.linkMap = new Map(); return; }
    try {
      const list = await api(`/api/files/links?place=${encodeURIComponent(place)}`);
      if (place !== S.place || atStart()) return;
      S.linkMap = new Map();
      for (const l of list) { if (!S.linkMap.has(l.path)) S.linkMap.set(l.path, []); S.linkMap.get(l.path).push(l); }
      detailsKey = ''; paintDetails();
    } catch { S.linkMap = new Map(); /* no line about links then */ }
  }
  const dayFmt = new Intl.DateTimeFormat(lang, { day: 'numeric', month: 'numeric', year: 'numeric' });
  const linkFacts = (l) => [fromName(l.place, l.path), t('files.fx.links_until', dayFmt.format(new Date(l.expires))), l.downloads ? t('files.fx.links_dl_n', l.downloads) : t('files.fx.links_dl_none')];
  function renderLinks() {
    const rows = S.links.map((l) => {
      const href = linkUrlOf(l.id);
      return sheetRow(null, fileIco({ name: l.name, path: l.path, openable: false }, l.place), l.name, l.path, linkFacts(l), [
        href ? sheetKey('copy', t('files.vw.share_copy'), async () => { try { await navigator.clipboard.writeText(href); toast(t('files.vw.share_copied')); } catch { toast(href, '', 8000); } }) : null,
        sheetKey('x', t('files.fx.links_end'), () => endLinks([l]), true)]);
    });
    startBox.replaceChildren(side ? '' : viewHead(t('files.fx.nav_links'), null),
      rows.length ? sheet(t('files.fx.nav_links'), false, [t('files.fx.place'), t('files.fx.links_col_until'), t('files.fx.links_col_loads')], rows) : el('div', { class: 'fx-v-empty' }, icon('globe'), el('p', { text: t('files.fx.links_none' ) })),
      ...(rows.length ? [el('p', { class: 'fx-v-hint', text: t('files.fx.links_hint') })] : []));   // replaceChildren(null) writes the text "null"
  }
  /** Ends links (the address stops opening at once); several at once are asked first. The change asks for the proof like making one. */
  async function endLinks(list) {
    if (list.length > 1 && !await ask({ title: t('files.fx.links_end'), text: t('files.fx.links_end_ask', list.length), ok: t('files.fx.links_end'), danger: true })) return;
    try {
      for (const l of list) await api(`/api/files/links/${encodeURIComponent(l.id)}`, undefined, 'DELETE');
      toast(t('files.fx.links_ended', list.length));
    } catch (e) { fail(e); }
    if (viewNow() === 'links') await reload(); else await loadLinkMap();
  }
  /** "N links active" with the button that ends them, in the details of a file. */
  const linksRow = (list) => el('div', { class: 'fx-d-links' }, icon('globe'), el('span', { class: 'fx-d-links-t', text: list.length === 1 ? t('files.fx.link_active_one') : t('files.fx.link_active_n', list.length) }),
    el('button', { type: 'button', class: 'btn ghost danger', text: t('files.fx.links_end'), onclick: () => endLinks(list) }));

  // ---------- actions ----------
  // a file that can be neither shown nor edited is downloaded (decision 56); a root place keeps the entry page (its read needs the proof and a ticket), and the entry page stays for use without script
  const isRootPlace = (place) => !!S.places.find((x) => x.id === place)?.root;
  const downloads = (e, place) => { const k = kindOf(e); return !(k === 'image' || k === 'media' || (k === 'text' && e.size <= 1048576)) && !isRootPlace(place); };
  const target = (e, place) => {
    const k = kindOf(e);
    if (downloads(e, place)) return `/api/files/download?${q(place, e.path)}`;
    return `${k === 'image' || k === 'media' ? '/files/view' : k === 'text' && e.size <= 1048576 ? '/files/edit' : '/files/entry'}?${q(place, e.path)}`;
  };
  /** Opens a folder here or a file in its viewer; a file is noted for the start page's "recent" first (the note never holds the opening up for long). */
  async function open(e, place = S.place) {
    if (e.openable) return go(place, e.path);
    await api('/api/files/opened', { place, path: e.path }).catch(() => { /* a missing note changes nothing */ });
    if (downloads(e, place)) { download(e, place); return; }
    keepScroll(place, parentOf(e.path));
    location.assign(target(e, place));
  }
  /** The viewer's and the editor's way back leads to the folder at the same place: how far it was scrolled is noted when a file opens and taken up once when the same folder shows again. */
  const PLACE_KEPT_MS = 3600000;
  function keepScroll(place, path) {
    try { sessionStorage.setItem('files.back', JSON.stringify({ place, path, top: listBox.scrollTop, y: scrollY, at: Date.now() })); } catch { /* the folder opens at its top */ }
  }
  function takeScroll() {
    let kept = null;
    try { kept = JSON.parse(sessionStorage.getItem('files.back') || 'null'); sessionStorage.removeItem('files.back'); } catch { return; }
    if (!kept || kept.place !== S.place || kept.path !== S.path || Date.now() - kept.at > PLACE_KEPT_MS) return;
    listBox.scrollTop = kept.top; scrollTo(0, kept.y);
    sync();
  }
  /** A folder in a new tab of the explorer, a file in a new browser tab. */
  function openInTab(e) {
    if (e.openable) return newTab({ place: S.place, path: e.path }, { background: true });
    window.open(target(e, S.place), '_blank', 'noopener');
  }
  function entryItems() {
    const sel = chosen(), one = sel.length === 1 ? sel[0] : null, w = canWrite(), any = sel.length > 0;
    const items = [];
    if (one) { items.push({ label: t('files.fx.open'), icon: one.openable ? 'folder' : 'eye', key: 'Enter', run: () => open(one) }); items.push({ label: t('files.fx.open_tab'), icon: 'external', key: KEY_CTRL + '+Enter', run: () => openInTab(one) }); items.push({ sep: true }); }
    items.push({ label: t('files.fx.cut'), icon: 'scissors', disabled: !w || !any, key: KEY_CTRL + '+X', run: () => clipSet('cut') });
    items.push({ label: t('files.fx.copy'), icon: 'copy', disabled: !any, key: KEY_CTRL + '+C', run: () => clipSet('copy') });
    items.push({ label: t('files.fx.paste'), icon: 'inbox', disabled: !w || !S.clip, key: KEY_CTRL + '+V', run: () => paste(one?.openable ? one.path : S.path) });
    items.push({ label: t('files.fx.rename'), icon: 'edit', disabled: !w || !one, key: 'F2', run: () => rename(one) });
    items.push({ sep: true });
    if (one?.openable) { const p = S.pins.some((x) => x.place === S.place && x.path === one.path); items.push({ label: p ? t('files.fx.unpin') : t('files.fx.pin'), icon: 'star', run: () => pin(S.place, one.path, !p) }); items.push(...aiItems(S.place, one.path)); }
    if (any && !isRootPlace(S.place)) items.push({ label: t(one && !one.openable ? 'files.fx.download' : 'files.fx.download_zip'), icon: 'download', run: () => fetchFiles(sel) });
    else if (one && !one.openable) items.push({ label: t('files.fx.download'), icon: 'download', run: () => download(one) });
    // sharing is for one file of an own place (the links door is theirs)
    if (one && !one.openable && S.places.find((x) => x.id === S.place)?.local) {
      items.push({ label: t('files.fx.share'), icon: 'upload', run: () => share(one) });
    }
    items.push({ label: t('files.fx.copy_path'), icon: 'copy', disabled: !one, run: () => copyPath(one) });
    items.push({ sep: true });
    items.push({ label: t('files.fx.delete'), icon: 'trash', disabled: !w || !any, danger: true, key: KEY_DEL, run: () => remove(sel) });
    items.push({ sep: true });
    items.push({ label: t('files.fx.properties'), icon: 'info', disabled: !any, key: 'Alt+Enter', run: () => showDetails() });
    return items;   // New and Upload are in the menu on empty space and the "New" button only (one way per thing)
  }
  /** "More" of a selection on a phone (decision 56): only what a phone needs, no keys, no New or Upload (the + has them); Cut, Copy and Delete are in the pill. */
  function phoneEntryItems() {
    const sel = chosen(), one = sel.length === 1 ? sel[0] : null, w = canWrite();
    const files = sel.filter((e) => !e.openable);
    const items = [];
    if (one && !one.openable && hasBin(S.place)) items.push({ label: t('files.fx.share'), icon: 'upload', run: () => share(one) });
    if (files.length) items.push({ label: t('files.fx.download'), icon: 'download', run: () => files.forEach((e, i) => setTimeout(() => download(e), i * 400)) });
    if (one && w) items.push({ label: t('files.fx.rename'), icon: 'edit', run: () => rename(one) });
    if (one?.openable) items.push(...aiItems(S.place, one.path));
    items.push({ label: t('files.fx.properties'), icon: 'info', run: () => showDetails() });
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
    { sep: true }, ...newItems(), { sep: true }, ...aiItems(S.place, S.path), { label: t('files.fx.refresh'), icon: 'refresh', run: () => reload() },
  ];

  function download(e, place = S.place) {
    const a = el('a', { href: `/api/files/download?${q(place, e.path)}`, download: e.name });
    document.body.append(a); a.click(); a.remove();
  }
  /** Download of what is chosen: one file as it is, a folder or several things as one ZIP (decision 115): the server looks through them first, so a problem is a message and not a broken file. */
  async function fetchFiles(sel) {
    if (sel.length === 1 && !sel[0].openable) { download(sel[0]); return; }
    toast(t('files.fx.zip_making'));
    try {
      const z = await api('/api/files/zip', { place: S.place, paths: sel.map((e) => e.path) });
      const a = el('a', { href: `/api/files/zip?ticket=${encodeURIComponent(z.ticket)}`, download: z.name });
      document.body.append(a); a.click(); a.remove();
      toast(t('files.fx.zip_ready', z.name, z.files.toLocaleString(lang), bytes(z.bytes)) + (z.left ? ' ' + t('files.fx.zip_left', z.left.toLocaleString(lang)) : ''), '', z.left ? 10000 : undefined);
    } catch (e) { fail(e); }
  }
  async function copyPath(e) {
    try { await navigator.clipboard.writeText(e.path); toast(t('files.fx.path_copied')); } catch { toast(e.path, '', 8000); }
  }
  /** "Share" is one entry (decision 57): where the device can share files it offers two choices, the file itself (the share sheet) or a link; elsewhere the link dialog opens at once. */
  const canShareFiles = () => { try { return typeof navigator.share === 'function' && typeof navigator.canShare === 'function' && navigator.canShare({ files: [new File([''], 'a.txt', { type: 'text/plain' })] }); } catch { return false; } };
  function share(e) {
    if (!canShareFiles() || e.size > 64 * 1048576) { linkDialog(e); return; }
    const dlg = el('dialog', { class: 'fx-dialog fx-sheet', 'aria-label': t('files.fx.share') });
    const pick = (ic, label, run) => el('button', { type: 'button', class: 'fx-tabsheet-go', onclick: () => { dlg.close(); run(); } }, icon(ic), el('span', { text: label }));
    dlg.append(el('h2', { text: t('files.fx.share') }), el('div', { class: 'fx-tabsheet-list' }, pick('upload', t('files.fx.share_file'), () => shareFile(e)), pick('globe', t('files.fx.link_create'), () => linkDialog(e))));
    dlg.addEventListener('click', (ev) => { if (ev.target === dlg) dlg.close(); });
    dlg.addEventListener('close', () => dlg.remove());
    root.append(dlg); dlg.showModal();
  }
  async function shareFile(e) {
    try {
      const r = await fetch(`/api/files/download?${q(S.place, e.path)}`, { credentials: 'same-origin' });
      if (r.ok) {
        const file = new File([await r.blob()], e.name, { type: r.headers.get('Content-Type') || 'application/octet-stream' });
        if (navigator.canShare({ files: [file] })) { await navigator.share({ files: [file] }); return; }
      }
    } catch (x) { if (x?.name === 'AbortError') return; /* the person closed the sheet */ }
    linkDialog(e);
  }
  /** The link for others (decision 72): making it hands a file out, so it is a critical step the server asks as a page of its own ("Really?" is the button of its form); the script only goes there. */
  function linkDialog(e) { location.assign(`/files/link?place=${encodeURIComponent(S.place)}&path=${encodeURIComponent(e.path)}`); }
  function clipSet(mode) {
    S.clip = { mode, place: S.place, paths: [...S.sel] };
    for (const r of rowsOf()) dress(r);
    if (phone()) { S.sel.clear(); S.anchor = S.cursor = -1; paintChrome(); paintSel(); } else toast(t(mode === 'cut' ? 'files.fx.cut_n' : 'files.fx.copied_n', S.clip.paths.length));
    paintClip();
  }
  async function paste(dir) {
    if (!S.clip) return;
    const clip = S.clip;
    if (await transfer(clip.place, clip.paths, S.place, dir, clip.mode === 'cut') === false) return;          // not replaced after all: what was cut waits on
    if (clip.mode === 'cut' && S.clip === clip) S.clip = null;
    paintClip(); paintChrome();
  }
  const clipCancel = () => { S.clip = null; for (const r of rowsOf()) r.classList.remove('cut'); paintClip(); paintChrome(); paintSel(); };
  /** The paste bar: what waits, where to open, and "Paste here" for the open folder (not at the start page, in a read only folder or a view). */
  function paintClip() {
    const c = S.clip, n = c?.paths.length ?? 0;
    clipbar.hidden = !c;
    root.classList.toggle('fx-clip', !!c);
    if (!c) { clipbar.replaceChildren(); return; }
    clipbar.replaceChildren(
      el('span', { class: 'fx-clip-t' }, el('strong', { text: t(c.mode === 'cut' ? (n === 1 ? 'files.fx.clip_cut_one' : 'files.fx.clip_cut_n') : (n === 1 ? 'files.fx.clip_copy_one' : 'files.fx.clip_copy_n'), n) }), el('span', { text: t('files.fx.clip_hint') })),
      btn('x', t('files.fx.cancel'), () => clipCancel(), 'fx-clip-x'),
      el('button', { type: 'button', class: 'btn go fx-clip-go', text: t('files.fx.paste_here'), disabled: !canWrite(), onclick: () => paste(S.path) }));
  }

  /** Copy or move: the server makes a job; it is followed here until it ends. */
  async function transfer(fromPlace, paths, toPlace, toDir, move) {
    if (move && fromPlace === toPlace && paths.every((p) => parentOf(p) === toDir)) return;
    const what = { place: fromPlace, paths, targetPlace: toPlace, targetDir: toDir, move }, label = JOB_WORDS[move ? 'move' : 'copy'];
    try {
      // what would be replaced is counted first, also inside folders that are merged, so the question says it (decision 127)
      const looking = toast(label, '', 0), taken = await api('/api/files/taken', what).finally(() => looking.remove());
      if (taken.files) {
        const one = taken.files === 1, text = (one ? t('files.fx.replace_text', taken.first) : t('files.fx.replace_n', num(taken.files))) + ' '
          + t(taken.bin ? (one ? 'files.fx.replace_bin' : 'files.fx.replace_bin_n') : one ? 'files.fx.replace_gone' : 'files.fx.replace_gone_n');
        if (!await ask({ title: t(one ? 'files.fx.replace_title' : 'files.fx.replace_title_n'), text, ok: t('files.fx.replace'), danger: !taken.bin })) return false;
      }
      const { job } = await api('/api/files/copy', { ...what, overwrite: taken.files > 0 || taken.merges });
      if (await follow(job, label)) toast(t(move ? 'files.fx.moved' : 'files.fx.pasted'));
    } catch (e) { fail(e); }
    // what arrived in the open folder is chosen; a copy into its own folder makes other names, so nothing is chosen then
    const here = toPlace === S.place && toDir === S.path && (fromPlace !== toPlace || paths.some((p) => parentOf(p) !== toDir));
    await refreshAfter(here ? paths.map((p) => join(toDir, nameOf(p))) : null);
  }
  const JOB_WORDS = { copy: t('files.fx.copying'), move: t('files.fx.moving'), delete: t('files.fx.deleting') }, followed = new Set();
  /** A job until it ends: how far it is, and "Cancel" once it takes longer than a moment (decision 126). */
  async function follow(job, label) {
    followed.add(job);
    const n = toast(label, '', 0, { label: t('files.fx.cancel'), keep: true, run: () => api('/api/files/job-cancel', { id: job }).catch(fail) }), [said, stop] = n.children;
    stop.hidden = true;
    const late = setTimeout(() => { stop.hidden = false; }, 1000);
    try {
      for (;;) {
        const j = await api(`/api/files/job?id=${job}`);
        said.textContent = [j.total ? `${label} ${num(j.done)}/${num(j.total)}` : label, j.bytesTotal ? `${Math.min(100, Math.floor(j.bytes / j.bytesTotal * 100))} %` : ''].filter(Boolean).join(' · ');
        if (j.state === 'failed') throw { code: j.error ? (j.error.includes('.') ? j.error : 'files.' + j.error) : 'files.failed' };
        if (j.state === 'cancelled') { toast(t('files.fx.cancelled'), 'warn'); return; }
        if (j.state === 'done' || j.state === 'ok') {
          if (j.skippedExisting) toast(t('files.fx.skipped', j.skippedExisting), 'warn', 7000);
          return true;
        }
        await new Promise((r) => setTimeout(r, 350));
      }
    } finally { clearTimeout(late); n.remove(); }
  }
  /** What was started before this page opened (a reload, another window, the AI) and still runs: followed here too. */
  async function followRunning() {
    for (const j of await api('/api/files/job').catch(() => [])) if (!followed.has(j.id)) follow(j.id, JOB_WORDS[j.kind] ?? j.kind).catch(fail).then(() => { if (!document.querySelector('dialog[open]') && !S.sel.size && !S.filter) refreshAfter(); });
  }
  /** Reloads the open folder; `select` names the paths of what was made or changed: they are chosen and scrolled into view (user test F07, F08, F12). */
  async function refreshAfter(select = null) {
    S.kids.clear();
    await go(S.tabs[S.tab].place, atStart() ? '' : S.path, { push: false, select });
  }
  function showChosen() {
    const first = S.rows.findIndex((e) => S.sel.has(e.path));
    if (first < 0) return;
    S.anchor = S.cursor = first; paintSel();
    reveal(first);
  }

  async function rename(e) {
    const name = await ask({ title: t('files.fx.rename'), label: t('files.fx.name'), value: e.name, ok: t('files.fx.rename'), select: 'name',
      check: async (v) => {
        v = v.trim();
        if (!v || v === e.name) return v ? t('files.fx.same_name') : t('files.fx.name_required');
        try { await api('/api/files/rename', { place: S.place, path: e.path, name: v, overwrite: false }); return null; } catch (x) { return errText(x); }
      } });
    if (name == null) return;
    toast(t('files.renamed'));
    await refreshAfter([join(parentOf(e.path), name.trim())]);
  }
  async function newFolder() {
    const name = await ask({ title: t('files.fx.new_folder'), label: t('files.fx.name'), ok: t('files.fx.create'),
      check: async (v) => { v = v.trim(); if (!v) return t('files.fx.name_required'); try { await api('/api/files/mkdir', { place: S.place, dir: S.path, name: v }); return null; } catch (x) { return errText(x); } } });
    if (name == null) return;
    toast(t('files.folder_made'));
    await refreshAfter([join(S.path, name.trim())]);
  }
  async function newFile() {
    const name = await ask({ title: t('files.fx.new_file'), label: t('files.fx.name'), ok: t('files.fx.create'), value: '',
      check: async (v) => { v = v.trim(); if (!v) return t('files.fx.name_required'); try { await sendFile(new File([], v), S.place, S.path, false); return null; } catch (x) { return errText(x); } } });
    if (name == null) return;
    toast(t('files.fx.file_made'));
    await refreshAfter([join(S.path, name.trim())]);
  }
  // Delete (decision 50): in My files and Shared the items go to the recycle bin at once, no question, and a note offers "Undo" for 8 seconds; a machine has no bin, so it keeps the question with "cannot be undone".
  const hasBin = (place) => !!S.places.find((x) => x.id === place)?.local;
  const deleteDoor = (place, paths, recursive, permanent) => api('/api/files/delete', permanent ? { place, paths, recursive, permanent: true } : { place, paths, recursive });
  async function remove(sel) {
    const folders = sel.some((e) => e.openable), paths = sel.map((e) => e.path), place = S.place;
    if (!hasBin(place)) {
      const text = sel.length === 1 ? t('files.fx.delete_one', sel[0].name) : t('files.fx.delete_many', sel.length);
      const yes = await ask({ title: t('files.fx.delete'), text: text + ' ' + (folders ? t('files.fx.delete_folders') : '') + ' ' + t('files.fx.delete_final'), ok: t('files.fx.delete'), danger: true });
      if (!yes) return;
    }
    try {
      let d;
      try { d = await deleteDoor(place, paths, folders); } catch (e) {
        // the bin lies on another disk than the folder: ask once, then delete for good (the server never does that by itself)
        if (e.code !== 'files.trash_other_disk') throw e;
        if (!await ask({ title: t('files.fx.delete'), text: errText(e), ok: t('files.fx.delete_forever'), danger: true })) return;
        d = await deleteDoor(place, paths, folders, true);
      }
      await finishDelete(d);
    } catch (e) { fail(e); }
    await refreshAfter();
  }
  /** After the delete door answered: follow the job, and offer "Undo" for exactly the ids the door returned (also when the job failed half way). */
  async function finishDelete(d) {
    try { await follow(d.job, t('files.fx.deleting')); } catch (e) { fail(e); }
    if (d.trash?.length) undoNote(d.trash);
  }
  const UNDO_MS = 8000;
  let undoToast = null;
  /** A restore (from the bin or by Undo) closes the note "N in the recycle bin · Undo": pressing it again would restore again. */
  function closeUndo() { undoToast?.remove(); undoToast = null; S.undo = null; }
  function undoNote(ids) { closeUndo(); S.undo = ids; undoToast = toast(t('files.fx.trashed_n', ids.length), '', UNDO_MS, { label: t('files.fx.undo'), run: () => undoDelete(ids) }); }
  /** "Undo": gives back exactly the items of that delete; what came back in the open folder is chosen. */
  async function undoDelete(ids) {
    closeUndo();
    try {
      const r = await api('/api/files/trash/restore', { ids });
      if (r.restored?.length) toast(t('files.fx.restored_n', r.restored.length));
      if (r.error) fail({ code: r.error.includes('.') ? r.error : 'files.' + r.error });
      await refreshAfter((r.restored ?? []).filter((x) => x.place === S.place && parentOf(x.path) === S.path).map((x) => x.path));
    } catch (e) { fail(e); }
  }
  async function pin(place, path, on) {
    try { await api('/api/files/pin', { place, path, pinned: on }); S.pins = await api('/api/files/pins'); renderTree(); if (atHome()) renderStart(); } catch (e) { fail(e); }
  }
  /** "Properties": the details pane on a computer (turned on), the small dialog on a phone (decision 61). */
  function showDetails() {
    if (phone()) { detailsDialog(); return; }
    setPane('details');
    detailsKey = ''; paintChrome(); paintDetails();
  }
  /** "Properties" on a phone: a small dialog in the kit's dialog look; the foot is one row, Close first, the main button last. Escape and Close shut it and focus goes back to the list. */
  function detailsDialog() {
    if (atStart()) return;
    const sel = chosen();
    const dlg = el('dialog', { class: 'sheet blocking size-s fx-details-dlg', 'aria-labelledby': 'fx-det-title' });
    const facts = (rows) => el('dl', { class: 'fx-facts' }, rows.filter((r) => r[1]).flatMap(([a, b]) => [el('dt', { text: a }), el('dd', { text: b })]));
    const closeBtn = el('button', { type: 'button', class: 'btn ghost', text: t('files.fx.close'), onclick: () => dlg.close() });
    const main = (label, run) => el('button', { type: 'button', class: 'btn go', text: label, onclick: () => { dlg.close(); run(); } });
    const nItems = (n) => (n === 1 ? t('files.fx.n_item_one') : t('files.fx.n_items', n));
    let body, foot = null;
    if (sel.length === 1) {
      const e = sel[0], kind = kindOf(e);
      const plain = () => (e.openable ? el('div', { class: 'fx-d-icon' }, icon('folder', 'fx-d-big')) : typeBadge(e, 'txt'));
      let pic = plain();
      if (!e.openable && thumbOf(e)) {
        // the thumb door first; a picture it cannot make is shown by the preview door when small enough, else by the badge
        pic = el('img', { class: 'fx-d-thumb', alt: '', src: thumbUrl(S.place, e.path) });
        pic.addEventListener('error', () => {
          if (pic.dataset.tried || e.size > S.previewMb * 1048576) { pic.replaceWith(plain()); return; }
          pic.dataset.tried = '1'; pic.src = `/api/files/preview?${q(S.place, e.path)}`;
        });
      } else if (kind === 'image' && !e.openable && e.size <= S.previewMb * 1048576) pic = el('img', { class: 'fx-d-thumb', alt: '', src: `/api/files/preview?${q(S.place, e.path)}` });
      const where = [placeName(S.place), ...partsOf(S.place, parentOf(e.path))].join(' › ');
      const links = e.openable ? null : S.linkMap.get(e.path);
      body = [el('div', { class: 'fx-dd-head' }, pic, el('div', { class: 'fx-d-name', text: e.name })),
        e.openable
          ? facts([[t('files.fx.entries_label'), '…'], [t('files.fx.place'), where]])
          : facts([[t('files.fx.type'), typeLabel(e)], [t('files.fx.size'), e.size < 1024 ? bytes(e.size) : `${bytes(e.size)} (${e.size.toLocaleString(lang)} B)`], [t('files.fx.modified'), dated(e.modified, e.changedBy)], [t('files.fx.col_made'), dated(e.made, e.madeBy)], [t('files.fx.place'), where]]),
        links?.length ? el('div', { class: 'fx-d-links' }, icon('globe'), el('span', { class: 'fx-d-links-t', text: links.length === 1 ? t('files.fx.link_active_one') : t('files.fx.link_active_n', links.length) }),
          el('button', { type: 'button', class: 'btn ghost', text: t('files.fx.links_view'), onclick: () => { dlg.close(); go(LINKS, ''); } })) : null];
      if (e.openable) {      // the entries of a folder come from the list door, after the dialog is up
        const dd = body[1].querySelector('dd');
        api(`/api/files/list?${q(S.place, e.path)}`).then((d) => { dd.textContent = nItems(d.entries.length); }).catch(() => { dd.textContent = ''; });
      }
      foot = main(e.openable || !downloads(e, S.place) ? t('files.fx.open') : t('files.fx.download'), () => open(e));
    } else if (sel.length > 1) {
      const total = sum(sel.filter((e) => !e.openable));
      body = [el('div', { class: 'fx-dd-head' }, el('div', { class: 'fx-d-icon' }, icon('file', 'fx-d-big')), el('div', { class: 'fx-d-name', text: t('files.fx.n_selected', sel.length) })),
        facts([[t('files.fx.size'), bytes(total)]])];
    } else {
      body = [el('div', { class: 'fx-dd-head' }, el('div', { class: 'fx-d-icon' }, icon('folder', 'fx-d-big')), el('div', { class: 'fx-d-name', text: titleOf(S.place, S.path) || placeName(S.place) })),
        facts([[t('files.fx.entries_label'), nItems(S.entries.length)], [t('files.fx.place'), [placeName(S.place), ...partsOf(S.place, S.path)].join(' › ')]])];
      foot = main(t('files.fx.open'), () => go(S.place, S.path));
    }
    dlg.append(el('div', { class: 'sheet-head' }, el('h2', { class: 'sheet-title', id: 'fx-det-title', text: t('files.fx.properties') })), el('div', { class: 'sheet-body' }, body), el('div', { class: 'sheet-foot' }, el('div', { class: 'sheet-foot-end' }, closeBtn, foot)));
    dlg.addEventListener('close', () => { dlg.remove(); if (!document.activeElement || document.activeElement === document.body) listBox.focus({ preventScroll: true }); });
    root.append(dlg);
    dlg.showModal();
    (foot || closeBtn).focus();
  }



  // ---------- upload ----------
  function sendFile(file, place, dir, overwrite, onProgress) {
    return new Promise((resolve, reject) => {
      const x = new XMLHttpRequest();
      x.open('POST', `/api/files/upload?place=${encodeURIComponent(place)}&dir=${encodeURIComponent(dir)}&name=${encodeURIComponent(file.name)}${overwrite ? '&overwrite=' + overwrite : ''}`);
      x.setRequestHeader('X-Base', '1');
      if (onProgress) x.upload.addEventListener('progress', (ev) => ev.lengthComputable && onProgress(ev.loaded / ev.total));
      x.addEventListener('load', () => {
        if (x.status >= 200 && x.status < 300) { resolve(); return; }
        let code = 'files.failed';
        try { code = JSON.parse(x.responseText).error || code; } catch { /* no JSON */ }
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
    const n = toast('', '', 0), place = S.place, own = ownPlace();          // the place the upload began in: the person may open another one meanwhile
    let done = 0;
    const made = [];
    try {
      for (const f of files) {
        const label = t('files.fx.uploading', f.name);
        const show = (p) => { n.textContent = `${label} ${Math.round(p * 100)}% (${done + 1}/${files.length})`; };
        show(0);
        try { await sendFile(f, place, dir, false, show); done++; made.push(join(dir, f.name)); } catch (e) {
          if (e.code === 'files.exists') {
            // an own place keeps the former file in the bin; a machine has none, and a bin on another disk cannot take it (the server says so then): the question tells that the file is gone
            const gone = `${t('files.fx.replace_text', f.name)} ${t('files.fx.replace_gone')}`, sure = (text) => ask({ title: t('files.fx.replace_title'), text, ok: t('files.fx.replace'), danger: text === gone });
            const replace = async () => {
              try { await sendFile(f, place, dir, own ? '1' : 'final', show); return true; } catch (x) { if (x.code !== 'files.trash_other_disk') throw x; }
              if (!await sure(gone)) return false;
              await sendFile(f, place, dir, 'final', show);
              return true;
            };
            if (await sure(own ? t('files.fx.replace_text', f.name) : gone)) { try { if (!await replace()) continue; done++; made.push(join(dir, f.name)); } catch (x) { fail(x); } }
          } else { fail(e); }
        }
      }
    } finally { n.remove(); removeEventListener('beforeunload', guard); }
    if (done) toast(t('files.fx.uploaded', done));
    await refreshAfter(place === S.place && dir === S.path ? made : null);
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
  let menu = null, menuFrom = null, menuScrim = null, menuDone = null;
  function closeMenu() { if (menu) { menu.remove(); menuScrim?.remove(); menuScrim = null; menu = null; menuFrom?.focus?.({ preventScroll: true }); menuFrom = null; const done = menuDone; menuDone = null; done?.(); } }
  /** `done` runs once when the menu goes: after the chosen line's work, or when it is closed without one; a line marked `keep` skips it. */
  function openMenu(items, x, y, from, above = false, done = null) {
    closeMenu();
    menuFrom = from; menuDone = done;
    menu = el('div', { class: 'fx-menu', role: 'menu' });
    for (const it of items) {
      if (it.sep) { menu.append(el('div', { class: 'fx-sep-h', role: 'separator' })); continue; }
      if (it.head) { menu.append(el('div', { class: 'fx-menu-h', role: 'presentation', text: it.head })); continue; }
      menu.append(el('button', { type: 'button', role: it.checked != null ? 'menuitemradio' : 'menuitem', 'aria-checked': it.checked != null ? String(it.checked) : false, class: 'fx-mi' + (it.danger ? ' danger' : ''), disabled: it.disabled, onclick: () => { const after = it.keep ? null : menuDone; menuDone = null; closeMenu(); it.run(); after?.(); } },
        it.icon ? icon(it.icon) : icon('check', 'fx-mi-check' + (it.checked ? ' on' : '')), el('span', { class: 'grow', text: it.label }), it.key ? el('kbd', { text: it.key }) : null));
    }
    if (phone()) {      // a sheet from below with a scrim (decision 61); the position of the click does not matter
      menu.classList.add('fx-menu-sheet');
      menuScrim = el('div', { class: 'fx-menu-scrim' }); root.append(menuScrim, menu);
      menu.querySelector('button:not(:disabled)')?.focus();
      return;
    }
    root.append(menu);
    const r = menu.getBoundingClientRect();
    menu.style.left = Math.max(8, Math.min(x, innerWidth - r.width - 8)) + 'px';
    menu.style.top = Math.max(8, above ? y - r.height : Math.min(y, innerHeight - r.height - 8)) + 'px';
    menu.querySelector('button:not(:disabled)')?.focus();
  }
  document.addEventListener('pointerdown', (ev) => { if (menu && !menu.contains(ev.target)) closeMenu(); }, true);
  addEventListener('blur', closeMenu);
  addEventListener('resize', () => { closeMenu(); paintChrome(); paintSel(); });
  const blank = (ev) => !ev.target.closest('[data-i], thead, .table-foot, button, a, input');
  listBox.addEventListener('contextmenu', (ev) => { if (!atStart() && blank(ev)) { ev.preventDefault(); S.sel.clear(); paintSel(); openMenu(emptyItems(), ev.clientX, ev.clientY, listBox); } });
  listBox.addEventListener('click', (ev) => { if (blank(ev) && S.sel.size) { S.sel.clear(); paintSel(); } });

  // ---------- keys ----------
  document.addEventListener('keydown', (ev) => {
    if (menu) {
      const items = [...menu.querySelectorAll('button:not(:disabled)')], at = items.indexOf(document.activeElement);
      if (ev.key === 'Escape') { ev.preventDefault(); closeMenu(); }
      else if (ev.key === 'ArrowDown') { ev.preventDefault(); items[(at + 1) % items.length]?.focus(); }
      else if (ev.key === 'ArrowUp') { ev.preventDefault(); items[(at - 1 + items.length) % items.length]?.focus(); }
      return;
    }
    if (document.querySelector('dialog[open]') || ev.target.closest('input:not(.t-check), textarea, select') || !root.contains(ev.target) && !ev.target.contains(root)) {
      if (ev.target === filterIn && ev.key === 'Escape') { resetFilter(); renderList(); listBox.focus(); }
      return;
    }
    if (atStart() || S.waits) return;
    const mod = ev.ctrlKey || ev.metaKey, n = S.rows.length;
    const moveTo = (i) => {
      i = Math.max(0, Math.min(n - 1, i));
      if (ev.shiftKey) { if (S.anchor < 0) S.anchor = Math.max(S.cursor, 0); range(i); } else { S.sel = new Set([S.rows[i].path]); S.anchor = i; }
      S.cursor = i; paintSel();
      reveal(i);
    };
    const sel = chosen();
    switch (true) {
      case ev.key === 'ArrowDown' && n > 0: ev.preventDefault(); moveTo(S.cursor + 1); break;
      case ev.key === 'ArrowUp' && n > 0: ev.preventDefault(); moveTo(S.cursor < 0 ? 0 : S.cursor - 1); break;
      case ev.key === 'Home' && n > 0: ev.preventDefault(); moveTo(0); break;
      case ev.key === 'End' && n > 0: ev.preventDefault(); moveTo(n - 1); break;
      case ev.key === 'Enter' && sel.length === 1 && ev.altKey: ev.preventDefault(); showDetails(); break;
      case ev.key === 'Enter' && sel.length === 1 && mod: ev.preventDefault(); openInTab(sel[0]); break;
      case ev.key === 'Enter' && sel.length === 1: ev.preventDefault(); open(sel[0]); break;
      case ev.key === 'Backspace': ev.preventDefault(); goUp(); break;
      case ev.key === 'Delete' && sel.length > 0 && canWrite(): ev.preventDefault(); remove(sel); break;
      case ev.key === 'F2' && sel.length === 1 && canWrite(): ev.preventDefault(); rename(sel[0]); break;
      case mod && ev.key.toLowerCase() === 'z' && S.undo && canWrite(): ev.preventDefault(); { const ids = S.undo; S.undo = null; undoDelete(ids); } break;
      case mod && ev.key.toLowerCase() === 'a': ev.preventDefault(); if (S.partial) { S.wantsAll = true; break; } S.sel = new Set(S.rows.map((e) => e.path)); S.anchor = 0; paintSel(); break;
      case mod && ev.key.toLowerCase() === 'c' && sel.length > 0: ev.preventDefault(); clipSet('copy'); break;
      case mod && ev.key.toLowerCase() === 'x' && sel.length > 0 && canWrite(): ev.preventDefault(); clipSet('cut'); break;
      case mod && ev.key.toLowerCase() === 'v' && S.clip && canWrite(): ev.preventDefault(); paste(sel.length === 1 && sel[0].openable ? sel[0].path : S.path); break;
      case mod && ev.key.toLowerCase() === 'f': ev.preventDefault(); filterIn.focus(); break;
      case ev.key === 'Escape': if (S.sel.size) { S.sel.clear(); paintSel(); } break;
      default:
    }
  });

  // ---------- start ----------
  // base's page head is the heading of a computer (decision 89): the name of what is shown, its height the same for every folder; a phone keeps the name in its bar, so the head is not drawn and base's title stays empty there
  // (decision 130: in base's menu frame that heading is the title of its first row)
  const rowTitle = document.querySelector('.shell:not(.topbar) > .shell-body > .shell-head > .shell-title');
  if (!rowTitle) document.querySelector('.shell-title')?.replaceChildren();
  const headTitle = rowTitle ?? document.querySelector('.shell-main .page-head .page-title'), startTitle = headTitle?.textContent ?? '';
  const frame = root.closest('.fx-page');
  /** The explorer fills the window under whatever base draws above it (bar, head): measured, so it is as high as the window at every size, on a phone too. */
  function fitFrame() {
    if (!frame?.parentElement) return;
    const above = frame.getBoundingClientRect().top + scrollY, below = parseFloat(getComputedStyle(frame.parentElement).paddingBottom) || 0;
    frame.style.setProperty('--fx-h', `calc(100dvh - ${Math.ceil(above + below)}px)`);
  }
  const pageHead = document.querySelector('.shell-main .page-head');
  if (pageHead) pageHead.hidden = !!rowTitle || !wide.matches;
  function paintHead() {
    if (!headTitle) return;
    if (pageHead) pageHead.hidden = !!rowTitle || !wide.matches;
    const view = viewNow();
    headTitle.textContent = view ? t('files.fx.nav_' + view) : atStart() ? startTitle : titleOf(S.place, S.path) || placeName(S.place);
    headTitle.title = headTitle.textContent;
    fitFrame();
  }
  addEventListener('resize', () => { detailsKey = ''; paintChrome(); paintDetails(); });
  wide.addEventListener('change', () => paintChrome());
  // the window of Google Drive says that it was connected or ended: the places are asked again, never the whole page (an upload may run); the page that opened the window goes to the new place
  if ('BroadcastChannel' in window) new BroadcastChannel('files-pick').addEventListener('message', async (e) => {
    if (e.data !== 'drive-connected' && e.data !== 'drive-gone') return;
    const mine = S.drivePending;
    S.drivePending = false;
    const before = new Set(S.places.map((x) => x.id));
    try { S.places = (await api('/api/files/places')).places; } catch (err) { fail(err); return; }
    const there = S.places.some((x) => x.id === S.place), fresh = S.places.find((x) => isDrive(x.id) && !before.has(x.id));
    if (isDrive(S.place) && !there) await go('', '/');
    else if (e.data === 'drive-connected' && mine && fresh) await go(fresh.id, '/');
    else if (e.data === 'drive-connected' && isDrive(S.place)) await go(S.place, S.path);
    else if (atStart()) await go('', '/', { push: false });
    else render();
  });
  (async () => {
    try {
      const [pl, pins, released] = await Promise.all([api('/api/files/places'), api('/api/files/pins'), api('/api/files/ai').catch(() => [])]);
      S.places = pl.places; S.previewMb = pl.previewMb; S.pins = pins; S.released = released;
    } catch (e) { fail(e); return; }
    // the tabs of this browser; an address with a place (the way back from the viewer or the editor) takes over the open one
    const known = (l) => l && typeof l.place === 'string' && typeof l.path === 'string' && (!l.place || specialOf(l) || S.places.some((p) => p.id === l.place));
    S.tabs = (savedTabs?.tabs ?? []).filter(known).slice(0, 12).map(mkTab);
    if (!S.tabs.length) S.tabs.push(mkTab(START));
    S.tab = Math.max(0, Math.min(S.tabs.length - 1, Number(savedTabs?.i) || 0));
    const p = new URLSearchParams(location.search);
    if (p.get('place')) S.tabs[S.tab] = mkTab({ place: p.get('place'), path: p.get('path') || '/' });
    else if (p.get('view') === 'start') S.tabs[S.tab] = mkTab(START);      // the way back from "add a machine"
    else if (['trash', 'links'].includes(p.get('view'))) S.tabs[S.tab] = mkTab({ place: '#' + p.get('view'), path: '' });
    const tab = S.tabs[S.tab];
    await go(tab.place, tab.path || '/', { push: false });
    // the viewer deleted its last picture and came back here: its "Undo" goes on in this page (the ids it was given, at most a minute old)
    try {
      const gone = JSON.parse(sessionStorage.getItem('files.undo') || 'null');
      sessionStorage.removeItem('files.undo');
      if (gone?.ids?.length && Date.now() - gone.at < 60000) undoNote(gone.ids);
    } catch { /* nothing stored */ }
    // "Copy" and "Cut" of the viewer: it came back to the folder with the file on the clipboard, which only this page holds
    try {
      const clip = JSON.parse(sessionStorage.getItem('files.clip') || 'null');
      sessionStorage.removeItem('files.clip');
      if (clip?.path && clip.place === S.place && Date.now() - clip.at < 60000) { S.sel = new Set([clip.path]); clipSet(clip.mode === 'cut' ? 'cut' : 'copy'); paintSel(); }
    } catch { /* nothing stored */ }
    listBox.focus({ preventScroll: true });
    takeScroll();
    followRunning();
  })();
  // a page the browser kept alive and shows again (Back) has its place already
  addEventListener('pageshow', (ev) => { if (ev.persisted) sessionStorage.removeItem('files.back'); });
})();
