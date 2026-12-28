// Taken.js: what was copied or cut in the explorer, kept for this sign-in in this browser (localStorage, so other tabs and windows of the app have it): the place, the folder, the names in it, copy or cut, and the time. Never file contents.
// It is data from the browser: a paste posts it to the same door as "Copy to" and "Move to", which checks every path and right. Forgotten after an hour, at sign-out, and by another sign-in.
export const KEY = 'files.taken';
const HOUR = 3600000;

/** The entry for full paths chosen under <dir> (a search's hits may lie deeper). */
export function make({ who, place, dir, paths, cut, folders }, now) {
  const under = dir.replace(/\/?$/, '/');
  return { who, place, dir, names: paths.map((p) => (p.startsWith(under) ? p.slice(under.length) : p)), cut, folders, at: now };
}

/** The stored text as an entry, or null: none, broken, older than an hour, or another sign-in's. */
export function read(text, who, now) {
  try {
    const e = JSON.parse(text);
    const ok = e && e.who === who && typeof e.place === 'string' && typeof e.dir === 'string' && Array.isArray(e.names) && e.names.length && e.names.every((n) => typeof n === 'string' && n) && now - e.at >= 0 && now - e.at < HOUR;
    return ok ? e : null;
  } catch { return null; }
}

/** The full paths of an entry. */
export const pathsOf = (e) => e.names.map((n) => (n.startsWith('/') ? n : e.dir.replace(/\/?$/, '/') + n));

/** The suffix of the text that says what was taken: one, n, folder, items. */
export const kindOf = (e) => (e.names.length === 1 ? (e.folders ? 'folder' : 'one') : e.folders ? 'items' : 'n');

export const stored = (who) => { try { return read(localStorage.getItem(KEY), who, Date.now()); } catch { return null; } };
export function store(entry) {
  try { if (entry) localStorage.setItem(KEY, JSON.stringify(entry)); else localStorage.removeItem(KEY); return true; } catch { return false; }
}

/** The page a paste of cut entries leads to carries "cut=1": they are gone from where they were, so the list is emptied, once. */
export function forgetCut() {
  const url = new URL(location.href);
  if (!url.searchParams.has('cut')) return;
  store(null);
  url.searchParams.delete('cut');
  history.replaceState(history.state, '', url);
}
