// PointerMenu (C#: PointerMenu, SurfaceMenu): the right click, the long press and the menu key on whatever is no table row (a table does its own, Table.js; an AppGrid and a <b-context> too). The menu is the entry's own "⋯" list, or the one that
// waits in its <template data-menu>; on one of several chosen entries it is the menu of the chosen (selection-menu.js); on the empty room of the page it is the page's <template data-menu-surface>. The browser keeps its menu in fields and on marked words.
import { openMenuAt } from './menu-at.js';
import { browsersOwn, bulkButtons, openFloating, openSelectionMenu } from './selection-menu.js';

const LONG_PRESS = 500, SLOP = 8;
const HOST = '[data-menu-host], li.row';
const OWN = 'b-context, b-appgrid, b-table tr.t-row, b-table thead';          // they open their own
const CONTROL = 'a, button, input, label, select, textarea, summary, [role="button"], .menu, dialog, .dialog, .sheet, header, .shell-head, .pill, .action-bar, .selection-bar, .side, .win-side, nav';

const surface = () => document.querySelector('template[data-menu-surface]');

function chosenOf(host) {
  const box = host.querySelector(':scope > input.t-check, :scope > * > input.t-check');
  if (!box?.checked) return null;
  const form = box.getAttribute('form');
  const boxes = [...document.querySelectorAll('input.t-check:checked')].filter((b) => b.getAttribute('form') === form);
  return boxes.length > 1 ? bulkButtons(form, null) : null;
}

/** A copy of a waiting menu with the host's value and name where {v} and {n} stand (in an address they are encoded there as %7Bv%7D). */
function filled(template, host) {
  const copy = template.content.firstElementChild.cloneNode(true);
  const values = [['v', host.dataset.menuValue ?? ''], ['n', host.dataset.menuName ?? '']];
  for (const el of [copy, ...copy.querySelectorAll('*')]) {
    for (const a of el.attributes) {
      let v = a.value;
      for (const [mark, value] of values) v = v.replaceAll(`%7B${mark}%7D`, encodeURIComponent(value)).replaceAll(`{${mark}}`, value);
      if (v !== a.value) a.value = v;
    }
  }
  return copy;
}

/** Opens the menu that belongs to `target` at (x, y); false: there is none, the browser's own stays. */
function open(target, x, y) {
  const host = target.closest(HOST);
  if (host) {
    const chosen = chosenOf(host);
    if (chosen?.length) { openSelectionMenu(chosen, x, y); return true; }
    const own = host.querySelector(':scope b-menu > details');
    if (own) { openMenuAt(own, x, y); return true; }
    const name = host.dataset.menuHost;
    const waiting = name && document.querySelector(`template[data-menu="${CSS.escape(name)}"]`);
    if (waiting) { openFloating(filled(waiting, host), x, y); return true; }
    return false;
  }
  const room = surface();
  if (!room || target.closest(CONTROL)) return false;
  openFloating(room.content.firstElementChild.cloneNode(true), x, y);
  return true;
}

// the empty room: inside the page's main part, or the body itself (a short page ends above the window's end)
const inRoom = (t) => t === document.body || t === document.documentElement || !!t.closest('.shell-main, main');
const mine = (t) => t instanceof Element && !t.closest(OWN) && (t.closest(HOST) || (surface() && inRoom(t)));

let timer = 0, from = null, swallow = false;
const cancel = () => { clearTimeout(timer); timer = 0; from = null; };

if (!window.basePointerMenu) {
  window.basePointerMenu = true;
  addEventListener('contextmenu', (e) => {
    if (e.defaultPrevented || !mine(e.target) || browsersOwn(e)) return;
    cancel();
    let { clientX: x, clientY: y } = e;
    if (x === 0 && y === 0) { const r = e.target.getBoundingClientRect(); x = r.left + 24; y = r.bottom; }          // a key makes the browser's event with no place
    if (open(e.target, x, y)) e.preventDefault();
  });
  addEventListener('keydown', (e) => {
    if (e.defaultPrevented || !(e.key === 'ContextMenu' || (e.shiftKey && e.key === 'F10')) || !mine(e.target) || browsersOwn(e)) return;
    const main = document.querySelector('.shell-main, main');
    const r = (e.target === document.body && main ? main : e.target).getBoundingClientRect();
    if (open(e.target === document.body && main ? main : e.target, r.left + 24, e.target === document.body ? r.top + 24 : r.bottom)) e.preventDefault();
  });
  addEventListener('pointerdown', (e) => {
    if (e.pointerType === 'mouse' || !mine(e.target) || e.target.closest('.menu, input, button, select, textarea, dialog')) return;
    from = [e.clientX, e.clientY];
    const target = e.target;
    timer = setTimeout(() => {
      const [x, y] = from;
      cancel();
      if (!open(target, x, y)) return;
      swallow = true;          // the release after the long press must not follow the link under the finger
      setTimeout(() => { swallow = false; }, 800);
    }, LONG_PRESS);
  }, true);
  addEventListener('pointermove', (e) => { if (from && Math.hypot(e.clientX - from[0], e.clientY - from[1]) > SLOP) cancel(); }, true);
  for (const name of ['pointerup', 'pointercancel', 'scroll']) addEventListener(name, cancel, true);
  // the release must not make the mouse events a tap makes: they would move the focus to the entry under the finger, and the menu that lost it would close
  addEventListener('touchend', (e) => { if (swallow && e.cancelable) e.preventDefault(); }, { capture: true, passive: false });
  addEventListener('click', (e) => {
    if (!swallow) return;
    swallow = false;
    if (e.target.closest?.('.menu')) return;
    e.preventDefault();
    e.stopPropagation();
  }, true);
}
