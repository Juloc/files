// FilesPage.js: what the explorer's pages cannot do by themselves (decision 144). Every folder, sort, view and page is a plain link and the server writes it; this script never draws a list. It adds: files dropped from the computer (with progress),
// rows dragged onto a folder, a few keys (Escape closes the search), "Copy path" of a row, the renewal of a woken NAS and the "Undo" that the viewer leaves behind. After a change the page loads again where it was.
import { placeBar, windowKeys } from './BarKeys.js';

placeBar();          // a phone's bar of places (decision 114)

const at = document.getElementById('fx-at');          // what the server says about the folder: its place, path, whether it may be written, the words
if (at) {
  const { place, dir } = at.dataset, writable = at.dataset.write === '1';
  const t = (key, ...args) => (at.getAttribute('data-t-' + key.replace(/[._]/g, '-')) ?? key).replace(/\{(\d)\}/g, (_, i) => String(args[i] ?? ''));
  const errText = (code) => at.getAttribute('data-t-err-files-' + code.replace(/^files\./, '').replace(/_/g, '-')) ?? t('err.files.failed');
  const query = (o) => new URLSearchParams(o).toString();
  const boxes = () => [...document.querySelectorAll('input.t-check[form="bulk-p"][name="p"]')];
  const bulk = () => document.getElementById('bulk-p');

  // ---------- a form post as the page's own forms do it: the chosen paths, the token, the server's checks ----------
  function post(action, fields) {
    const token = bulk()?.querySelector('input[name="_token"]');
    if (!token) return;
    const form = document.createElement('form');
    form.method = 'post';
    form.action = action;
    for (const [name, value] of [[token.name, token.value], ...fields]) {
      const input = document.createElement('input');
      input.type = 'hidden'; input.name = name; input.value = value;
      form.append(input);
    }
    document.body.append(form);
    form.submit();
  }

  // "Copy to" and "Move to" (of the chosen rows and of one row) ask in a window over the folder; so does "Delete" where there is no recycle bin
  windowKeys(['copy', 'move', ...(at.dataset.own === '1' ? [] : ['delete'])].flatMap((v) => [`button[form="bulk-p"][value="${v}"]`, `button[form="bulk-p"][value^="${v}:"]`]).join(', '));

  // ---------- upload: files dropped into the folder or onto one of its folders ----------
  const note = document.createElement('div');
  note.className = 'toast still fx-note';
  note.setAttribute('role', 'status');
  const bar = document.createElement('progress');
  bar.max = 100;
  const words = document.createElement('span');
  note.append(words, bar);

  const send = (file, into, overwrite) => new Promise((resolve) => {
    const x = new XMLHttpRequest();
    x.open('POST', `/api/files/upload?${query({ place, dir: into, name: file.name, ...(overwrite ? { overwrite } : {}) })}`);
    x.setRequestHeader('X-Base', '1');
    x.upload.addEventListener('progress', (ev) => { if (ev.lengthComputable) bar.value = (100 * ev.loaded) / ev.total; });
    x.addEventListener('load', () => {
      if (x.status >= 200 && x.status < 300) { resolve(null); return; }
      let code = 'failed';
      try { code = JSON.parse(x.responseText).error || code; } catch { /* a body that is no JSON */ }
      resolve(code.replace(/^files\./, ''));
    });
    x.addEventListener('error', () => resolve('connection_lost'));
    x.send(file);
  });

  async function upload(files, into) {
    const stay = (ev) => { ev.preventDefault(); ev.returnValue = ''; };
    addEventListener('beforeunload', stay);
    document.body.append(note);
    const failed = [];
    for (const [i, file] of files.entries()) {
      words.textContent = `${t('files.fx.uploading', file.name)} (${i + 1}/${files.length})`;
      bar.value = 0;
      let code = await send(file, into);
      // an own place keeps the former file in the bin ('1'); a machine has none, and a bin on another disk cannot take it: the question then says that it is gone
      const own = at.dataset.own === '1', gone = () => confirm(`${t('files.fx.replace_text', file.name)} ${t('files.fx.replace_gone')}`);
      if (code === 'exists' && (own ? confirm(t('files.fx.replace_text', file.name)) : gone())) {
        code = await send(file, into, own ? '1' : 'final');
        if (code === 'trash_other_disk' && gone()) code = await send(file, into, 'final');
      }
      if (code && code !== 'exists' && code !== 'trash_other_disk') failed.push(`${file.name}: ${errText(code)}`);
    }
    removeEventListener('beforeunload', stay);
    note.remove();
    if (failed.length) alert(failed.join('\n'));
    location.reload();
  }

  // ---------- drag and drop: files from the computer, and rows onto a folder ----------
  const MOVE = 'application/x-fx';
  /** The folder a point of the page stands for: a folder row or tile, a step of the way or a place at the side; else the open folder itself over the list. */
  function folderAt(node) {
    const row = node.closest?.('tr.t-row, li.fx-tile');
    const entry = row?.querySelector('[data-dir]');
    if (entry) return { place, path: entry.dataset.dir, mark: row };
    const link = node.closest?.('.crumbs a, #fx-side a');
    if (link) {
      const to = new URL(link.href).searchParams;
      if (to.get('place')) return { place: to.get('place'), path: to.get('path') || '/', mark: link };
      return null;
    }
    const main = node.closest?.('.shell-main');
    return main ? { place, path: dir, mark: main, own: true } : null;
  }
  let marked = null;
  const mark = (node) => { marked?.classList.remove('fx-drop'); marked = node; node?.classList.add('fx-drop'); };

  addEventListener('dragover', (ev) => {
    const files = ev.dataTransfer.types.includes('Files'), rows = ev.dataTransfer.types.includes(MOVE);
    if (!files && !rows) return;
    ev.preventDefault();          // never let the browser open a dropped file in place of the page
    const to = folderAt(ev.target);
    const ok = to && writable && (files ? to.place === place : !to.own);
    ev.dataTransfer.dropEffect = !ok ? 'none' : rows && !(ev.ctrlKey || ev.altKey) ? 'move' : 'copy';
    mark(ok ? to.mark : null);
  });
  addEventListener('dragleave', (ev) => { if (!ev.relatedTarget) mark(null); });
  addEventListener('drop', (ev) => {
    const files = ev.dataTransfer.types.includes('Files'), moved = ev.dataTransfer.getData(MOVE);
    if (!files && !moved) return;
    ev.preventDefault();
    mark(null);
    const to = folderAt(ev.target);
    if (!to || !writable) return;
    if (moved) {
      const paths = JSON.parse(moved);
      if (to.own || (to.place === place && paths.includes(to.path))) return;
      post(`/files/bulk?${query({ place, dir })}`, [['do', ev.ctrlKey || ev.altKey ? 'copy' : 'move'], ['go', '1'], ['target_place', to.place], ['target_dir', to.path], ...paths.map((p) => ['p', p])]);
    } else if (to.place === place && ev.dataTransfer.files.length) upload([...ev.dataTransfer.files], to.path);
  });
  if (writable && !matchMedia('(pointer: coarse)').matches) {          // a finger held down chooses (base), it never drags
    for (const box of boxes()) {
      const row = box.closest('tr.t-row, li.fx-tile');
      row.draggable = true;
      row.addEventListener('dragstart', (ev) => {
        // the chosen rows go together; a row that is not chosen goes alone
        const paths = box.checked ? boxes().filter((b) => b.checked).map((b) => b.value) : [box.value];
        ev.dataTransfer.setData(MOVE, JSON.stringify(paths));
        ev.dataTransfer.effectAllowed = 'copyMove';
      });
    }
  }

  // ---------- "Copy path" of a row's menu (its link names the path after "#path=") ----------
  addEventListener('click', async (ev) => {
    const link = ev.target.closest?.('a[href^="#path="]');
    if (!link) return;
    ev.preventDefault();
    link.closest('details')?.removeAttribute('open');
    link.closest('[popover]')?.hidePopover();
    const path = decodeURIComponent(link.getAttribute('href').slice(6));
    const toast = document.createElement('div');
    toast.className = 'toast still fx-note';
    toast.setAttribute('role', 'status');
    let copied = true;
    try { await navigator.clipboard.writeText(path); } catch { copied = false; }
    toast.textContent = copied ? t('files.fx.path_copied') : path;          // not allowed here: the path stands there to be read
    document.body.append(toast);
    setTimeout(() => toast.remove(), copied ? 3000 : 8000);
  });

  // ---------- Escape in the search closes it: a search that was made leads back to the folder ----------
  addEventListener('keydown', (ev) => {
    if (ev.key !== 'Escape' || !ev.target.matches?.('.list-bar-search input')) return;
    ev.preventDefault();
    if (new URL(location.href).searchParams.get('q')) { location.assign(`/files?${query({ place, path: dir })}`); return; }
    ev.target.value = '';
    ev.target.blur();
    if (location.hash === '#list-bar-search') location.replace('#');
  });

  // ---------- keys over the list ----------
  addEventListener('keydown', (ev) => {
    if (ev.target.closest?.('input:not(.t-check), textarea, select, dialog') || document.querySelector('.menu-wrap[open]')) return;
    const all = boxes(), chosen = all.filter((b) => b.checked);
    if ((ev.ctrlKey || ev.metaKey) && ev.key.toLowerCase() === 'a') {
      if (!all.length) return;
      ev.preventDefault();
      for (const b of all) { b.checked = true; }
      all[0].dispatchEvent(new Event('change', { bubbles: true }));
    } else if (ev.key === 'Delete' && writable && chosen.length) {
      ev.preventDefault();
      post(`/files/bulk?${query({ place, dir })}`, [['do', 'delete'], ...chosen.map((b) => ['p', b.value])]);
    } else if (ev.key === 'F2' && writable && chosen.length === 1) {
      ev.preventDefault();
      location.assign(`/files/rename?${query({ place, path: chosen[0].value })}`);
    }
  });

  // ---------- a woken NAS stays awake while its folder is looked at (decision 71) ----------
  if (at.dataset.nas === '1') {
    setInterval(() => { if (!document.hidden) fetch('/api/files/nas/renew', { method: 'POST', credentials: 'same-origin', headers: { 'X-Base': '1', 'Content-Type': 'application/json' }, body: '{}' }).catch(() => { /* the NAS going to sleep tells it */ }); }, 300000);
  }

  // ---------- the viewer deleted its last picture and came back here: its "Undo" goes on in this page (the ids it was given, at most a minute old) ----------
  try {
    const gone = JSON.parse(sessionStorage.getItem('files.undo') || 'null');
    sessionStorage.removeItem('files.undo');
    if (gone?.ids?.length && Date.now() - gone.at < 60000) {
      const toast = document.createElement('div');
      toast.className = 'toast still fx-note';
      toast.setAttribute('role', 'status');
      const text = document.createElement('span');
      text.textContent = t('files.fx.trashed_n', gone.ids.length);
      const undo = document.createElement('button');
      undo.type = 'button'; undo.className = 'btn toast-action'; undo.textContent = t('files.fx.undo');
      undo.addEventListener('click', () => post(`/files?${query({ place, path: dir })}`, [['do', 'restore'], ...gone.ids.map((id) => ['id', id])]));
      toast.append(text, undo);
      document.body.append(toast);
    }
  } catch { /* nothing stored */ }
}
