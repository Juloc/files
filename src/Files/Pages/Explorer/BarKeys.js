// BarKeys.js: what the pages of one file (viewer, editor) do with base's frame: the lines of the "⋮", the way back beside the heading, the places. On a phone the bar at the bottom holds the places, so the settings and the
// administration, which stand in base's own bar there, are lines of the "⋮" (decisions 113 and 132).
const foot = [...document.querySelectorAll('.shell > .pill .shell-tabs a.tab')].filter((a) => !a.getAttribute('href').startsWith('/files')).map((a) => ({ icon: a.getAttribute('href').startsWith('/settings') ? 'sliders' : 'shield', label: a.textContent.trim(), run: () => location.assign(a.href) }));

/** The settings and the administration as lines of the "⋮" on a phone, none on a computer: { icon, label, run }. */
export const gearLines = (narrow) => (narrow.matches ? foot : []);

/** The way back beside the heading on a computer: base draws its arrow there (decision 1061), so the page's own stays for a phone; a window of a desk or the top bar frame has no such arrow and keeps the page's own. A second head row goes. */
export function headBack(narrow) {
  const back = document.querySelector('.shell-head.has-back > a.icon-only'), row = document.querySelector('.shell-main > .page-head');
  const paint = () => { if (back) back.style.display = narrow.matches || document.querySelector('.head-arrow') ? '' : 'inline-grid'; if (row) row.style.display = 'none'; };
  narrow.addEventListener('change', paint);
  paint();
}

/**
 * The places beside one file (decision 132): base's "Start" is not where the person is, the place of the file is; and a phone has the explorer's bar of places at the bottom, made from the rows the server wrote (data-bar).
 */
export function placeBar() {
  const side = document.getElementById('fx-side'), nav = document.querySelector('.shell > .pill .shell-tabs'), home = nav?.querySelector('a.tab');
  if (!side || !home) return;
  side.closest('.side')?.querySelector('.nav:not(.nav-foot) > .nav-item')?.removeAttribute('aria-current');
  const tabs = [...side.querySelectorAll('[data-bar]')].map((row) => {
    const tab = home.cloneNode(true);
    tab.href = row.href;
    if (row.hasAttribute('aria-current') || row.dataset.on) tab.setAttribute('aria-current', 'page'); else tab.removeAttribute('aria-current');
    tab.querySelector('.icon').replaceWith(row.querySelector('.icon').cloneNode(true));
    tab.lastElementChild.textContent = row.dataset.bar || row.textContent.trim();
    return tab;
  });
  home.removeAttribute('aria-current');
  home.parentElement.replaceChildren(home, ...tabs);
}

/** Whether a name is cut, to the fraction of a pixel (scrollWidth is rounded: a name cut by half a pixel already ends in dots). */
export function isCut(node) {
  const all = document.createRange(), style = getComputedStyle(node);
  all.selectNodeContents(node);
  return node.clientWidth > 0 && all.getBoundingClientRect().width > node.getBoundingClientRect().width - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight) + 0.05;
}

/** On a phone a cut name gets the room of the bell too, unless the bell has something new to say; answers the line that stands for it in the "⋮", else null. */
export function bellRoom(name, narrow) {
  const bell = document.querySelector('.shell-head > .mb-bell');
  if (!bell) return null;
  bell.style.display = '';
  if (!narrow.matches || bell.textContent.trim() || !isCut(name)) return null;
  bell.style.display = 'none';
  return { icon: 'bell', label: bell.title || bell.ariaLabel, run: () => bell.click() };
}

let shown = [];
document.addEventListener('base-head-line', (ev) => shown[ev.detail?.index]?.run?.());
/** Puts the page's lines ({ icon, label, danger?, run } or '-') into base's "⋮", in place of those before. */
export function setLines(lines) {
  shown = lines;
  customElements.whenDefined('b-headlines').then(() => window.baseHeadMenu?.set(lines.map((l) => (l === '-' ? l : { icon: l.icon, label: l.label, danger: l.danger }))));
}

/** The keys of the page's bar with this <c>data-vw</c>: base draws the same act in the pill, the top bar and their "⋮". */
export const keys = (act) => document.querySelectorAll(`[data-vw="${act}"]`);

/** Gives the element that fills the window the height that is left: under what base draws above it, over what stands under it (the pill) and what base keeps free at the foot. */
export function pillRoom(node, property) {
  const frame = node.closest('.fx-page');
  if (!frame?.parentElement) return;
  const under = frame.getBoundingClientRect().bottom - node.getBoundingClientRect().bottom, foot = parseFloat(getComputedStyle(frame.parentElement).paddingBottom) || 0;
  frame.style.setProperty(property, `calc(100dvh - ${Math.ceil(node.getBoundingClientRect().top + scrollY + under + foot)}px)`);
}

/** The buttons that post a form whose answer is a question: with script the question is a window over the page (base's DialogHost), not a page of its own. */
export function windowKeys(selector) {
  for (const b of document.querySelectorAll(selector)) b.dataset.dialog = '';
}
