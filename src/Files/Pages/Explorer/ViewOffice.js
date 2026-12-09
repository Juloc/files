// ViewOffice.js: the pure rules of the Word, Excel and csv preview (ported from the old JulOS, viewer-office.js). No DOM, no network, nothing is run:
//  - the limits and the check of a ZIP directory BEFORE anything is unpacked (zip bomb): only the table of contents is read,
//  - a small csv reader, the cutting of big tables, the text of a single cell,
//  - the rules by which the output of docx-preview is cleaned before it is shown.
// Imported by ViewPage.js (a file beside it, CODE-06).

export const MiB = 1024 * 1024;
/** What the preview shows of a table (rows and columns per sheet, characters per cell) and what an Office archive may unpack to */
export const LIMITS = { rows: 5000, cols: 50, cellChars: 2000, zipEntries: 5000, unpackedDocx: 200 * MiB, unpackedXlsx: 64 * MiB };

/* ---------- ZIP: read the directory at the end without unpacking ---------- */
const EOCD = 0x06054b50, CENTRAL = 0x02014b50, MAX_COMMENT = 0xffff;

/**
 * Reads the directory of a ZIP (Uint8Array): { ok: true, entries, unpacked (sum of the stated unpacked sizes), zip64 } or { ok: false } (no ZIP, cut off, directory outside the file).
 * The directory may lie; both unpackers (JSZip, fflate) check the size while unpacking against it and stop on a difference. Zip64 does not occur in Office files of this size: counts as too large.
 */
export function zipStats(bytes) {
  const n = bytes ? bytes.length : 0;
  if (n < 22) return { ok: false };
  const dv = new DataView(bytes.buffer, bytes.byteOffset, n);
  let end = -1;
  for (let i = n - 22; i >= Math.max(0, n - 22 - MAX_COMMENT); i--) if (dv.getUint32(i, true) === EOCD) { end = i; break; }
  if (end < 0) return { ok: false };
  const entries = dv.getUint16(end + 10, true), cdSize = dv.getUint32(end + 12, true), cdOffset = dv.getUint32(end + 16, true);
  if (entries === 0xffff || cdSize === 0xffffffff || cdOffset === 0xffffffff) return { ok: true, entries, unpacked: Infinity, zip64: true };
  if (cdOffset + cdSize > end) return { ok: false };
  let at = cdOffset, unpacked = 0, zip64 = false;
  for (let i = 0; i < entries; i++) {
    if (at + 46 > end || dv.getUint32(at, true) !== CENTRAL) return { ok: false };
    const size = dv.getUint32(at + 24, true);
    if (size === 0xffffffff || dv.getUint32(at + 20, true) === 0xffffffff) zip64 = true;
    unpacked += size;
    at += 46 + dv.getUint16(at + 28, true) + dv.getUint16(at + 30, true) + dv.getUint16(at + 32, true);
  }
  if (at > end) return { ok: false };
  return { ok: true, entries, unpacked: zip64 ? Infinity : unpacked, zip64 };
}

/** 'invalid' (no readable ZIP), 'unpacked' (too many entries or too large unpacked) or null; kind: 'word' | 'sheet' */
export function zipRefusal(stats, kind) {
  if (!stats || !stats.ok) return 'invalid';
  const limit = kind === 'word' ? LIMITS.unpackedDocx : LIMITS.unpackedXlsx;
  return stats.entries > LIMITS.zipEntries || stats.unpacked > limit ? 'unpacked' : null;
}

/* ---------- text and csv ---------- */
/** Bytes as text: UTF-16 with a mark, else UTF-8, and when that is none, Windows-1252 (how Excel saves "CSV" without UTF-8) */
export function decodeText(bytes) {
  if (bytes.length >= 2 && bytes[0] === 0xff && bytes[1] === 0xfe) return new TextDecoder('utf-16le').decode(bytes);
  if (bytes.length >= 2 && bytes[0] === 0xfe && bytes[1] === 0xff) return new TextDecoder('utf-16be').decode(bytes);
  try { return new TextDecoder('utf-8', { fatal: true }).decode(bytes); } catch { return new TextDecoder('windows-1252').decode(bytes); }
}

/** The delimiter from the first line (outside quotes): comma, semicolon or tab, the most frequent; else comma */
export function detectDelimiter(text) {
  const count = { ',': 0, ';': 0, '\t': 0 };
  let quoted = false;
  for (let i = 0; i < text.length && i < 100000; i++) {
    const ch = text[i];
    if (ch === '"') quoted = !quoted;
    else if (!quoted && (ch === '\n' || ch === '\r')) break;
    else if (!quoted && ch in count) count[ch]++;
  }
  const best = Object.keys(count).reduce((a, b) => (count[b] > count[a] ? b : a), ',');
  return count[best] ? best : ',';
}

/**
 * Reads csv (RFC 4180: quotes with "" inside, line breaks in fields, \r\n, \n or \r) into { rows, totalRows, totalCols }. rows has at most maxRows rows of at most maxCols fields;
 * the rest is only counted, not kept. An empty last line does not count.
 */
export function parseCsv(text, { maxRows = LIMITS.rows, maxCols = LIMITS.cols, delimiter } = {}) {
  const sep = delimiter || detectDelimiter(text);
  const rows = [];
  let totalRows = 0, totalCols = 0, row = [], field = '', quoted = false, started = false, atStart = true, cols = 0;   // atStart: at the start of a field
  const keep = () => totalRows < maxRows && cols < maxCols;       // is this field kept?
  const endField = () => { if (keep()) row.push(field); field = ''; cols++; atStart = true; };
  const endRow = () => {
    endField();
    if (cols > totalCols) totalCols = cols;
    if (totalRows < maxRows) rows.push(row);
    totalRows++; row = []; cols = 0; started = false; atStart = true;
  };
  for (let i = 0; i < text.length; i++) {
    const ch = text[i];
    if (quoted) {
      if (ch === '"') { if (text[i + 1] === '"') { if (keep()) field += '"'; i++; } else quoted = false; }
      else if (keep()) field += ch;
    } else if (ch === '"' && atStart) { quoted = true; started = true; atStart = false; }
    else if (ch === sep) { started = true; endField(); }
    else if (ch === '\n' || ch === '\r') { if (ch === '\r' && text[i + 1] === '\n') i++; endRow(); }
    else { started = true; atStart = false; if (keep()) field += ch; }
  }
  if (started || field !== '' || cols > 0) endRow();                 // the last line without a line break
  return { rows, totalRows, totalCols };
}

/* ---------- cut and show tables ---------- */
/** Cuts a table (rows of cells) to the limits: { rows, totalRows, totalCols, cut } (cut: something is missing) */
export function cutTable(data, { maxRows = LIMITS.rows, maxCols = LIMITS.cols } = {}) {
  const all = Array.isArray(data) ? data : [];
  let totalCols = 0;
  for (const r of all) if (Array.isArray(r) && r.length > totalCols) totalCols = r.length;
  const rows = all.slice(0, maxRows).map((r) => (Array.isArray(r) ? r.slice(0, maxCols) : []));
  return { rows, totalRows: all.length, totalCols, cut: all.length > maxRows || totalCols > maxCols };
}

/** The letter of a column as in Excel: 0 = A, 25 = Z, 26 = AA */
export function colName(i) {
  let n = i + 1, s = '';
  while (n > 0) { const r = (n - 1) % 26; s = String.fromCharCode(65 + r) + s; n = Math.floor((n - 1) / 26); }
  return s;
}

/**
 * A cell as text (only text: the page sets it with textContent). Numbers without floating-point noise (0.1+0.2 = 0.3) and in the language's number format, dates as YYYY-MM-DD (with the time only when it is not zero),
 * booleans as TRUE/FALSE, anything long cut. Formulas arrive as their result (the reader never calculates).
 */
export function fmtCell(v, lang = 'en', maxChars = LIMITS.cellChars) {
  let s;
  if (v === null || v === undefined) return '';
  if (v instanceof Date) {
    if (Number.isNaN(v.getTime())) return '';
    const iso = v.toISOString();
    s = iso.slice(11, 19) === '00:00:00' ? iso.slice(0, 10) : iso.slice(0, 10) + ' ' + iso.slice(11, 16);
  } else if (typeof v === 'number') {
    if (!Number.isFinite(v)) return String(v);
    s = Number(v.toPrecision(15)).toLocaleString(lang, { useGrouping: false, maximumFractionDigits: 15 });
  } else if (typeof v === 'boolean') s = v ? 'TRUE' : 'FALSE';
  else s = String(v);
  return s.length > maxChars ? s.slice(0, maxChars) + '…' : s;
}

/* ---------- Word: the rules of the cleaning ---------- */
/** These elements never get into the page (they load, run or take input): they are removed with their content */
const DROP = new Set(['script', 'iframe', 'frame', 'frameset', 'object', 'embed', 'applet', 'link', 'meta', 'base', 'form', 'input', 'button', 'select', 'textarea', 'option', 'audio', 'video', 'source', 'track',
  'canvas', 'noscript', 'template', 'slot', 'portal', 'dialog', 'math', 'foreignobject', 'animate', 'animatetransform', 'animatemotion', 'set', 'use', 'title', 'head', 'html', 'body']);
export const dropTag = (name) => DROP.has(String(name).toLowerCase());

/** An address that is an image FROM THE FILE (data:image/...; no network, no blob:, no javascript:) */
export const isDataImage = (v) => /^\s*data:image\/[a-z0-9.+-]+[;,]/i.test(String(v));
/** A style value without loading or running anything (url() only with data:image, no @import, expression, javascript:) */
export function safeStyle(v) {
  const s = String(v);
  if (/@import|expression\s*\(|javascript:|behavior\s*:|-moz-binding|<|\\/i.test(s)) return false;
  for (const m of s.matchAll(/url\s*\(\s*(['"]?)([^)]*)/gi)) if (!isDataImage(m[2])) return false;
  return true;
}
/** An attribute stays or goes: events (on...) never, addresses only as an embedded image, style only when clean */
export function keepAttr(name, value) {
  const n = String(name).toLowerCase();
  if (n.startsWith('on')) return false;
  if (['href', 'src', 'xlink:href', 'srcset', 'action', 'formaction', 'background', 'poster', 'data', 'ping', 'dynsrc', 'lowsrc', 'cite', 'longdesc'].includes(n)) return isDataImage(value);
  if (n === 'style') return safeStyle(value);
  if (['srcdoc', 'sandbox', 'target', 'rel', 'is', 'contenteditable', 'autofocus', 'tabindex', 'id', 'name', 'for', 'form'].includes(n)) return false;
  return true;
}
/** The CSS of docx-preview: no @import, url() only with data:image, no "<" (so nothing breaks out of the style element) */
export function cleanCss(css) {
  return String(css).replace(/<|\\3c/gi, ' ').replace(/@import[^;]*;?/gi, '').replace(/expression\s*\(/gi, '(').replace(/url\s*\(\s*(['"]?)([^)]*)\)/gi, (m, _q, u) => (isDataImage(u) ? m : 'none'));
}
/** The display width of a page from the CSS length of its section ("595.3pt", "21cm", "794px") in px; else 794 (A4) */
export function cssLengthPx(v) {
  const m = /^\s*(\d+(?:\.\d+)?)\s*(px|pt|cm|mm|in|pc)?\s*$/i.exec(String(v || ''));
  if (!m) return 794;
  const k = { px: 1, pt: 96 / 72, cm: 96 / 2.54, mm: 96 / 25.4, in: 96, pc: 16 }[(m[2] || 'px').toLowerCase()];
  const px = Number(m[1]) * k;
  return px >= 100 && px <= 20000 ? px : 794;
}
