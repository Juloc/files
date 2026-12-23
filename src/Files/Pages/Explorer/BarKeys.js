// BarKeys.js: what the pages of one file (viewer, editor) do with base's top bar. On a phone the file's name has the room, so the settings and the administration are lines of base's "⋮" (decision 113).
const gears = () => [...document.querySelectorAll('.shell-head > .top-gear')];

/** The settings and the administration as lines of the "⋮" on a phone, none on a computer: { icon, label, run }. */
export const gearLines = (narrow) => (narrow.matches ? gears().filter((g) => !g.classList.contains('wide-only')).map((g, i) => ({ icon: i ? 'shield' : 'sliders', label: g.title, run: () => location.assign(g.href) })) : []);

/** Takes those keys out of a phone's bar and gives them back to a computer's. */
export function hideGears(narrow) {
  const paint = () => { for (const g of gears()) g.style.display = narrow.matches ? 'none' : ''; };
  narrow.addEventListener('change', paint);
  paint();
}

/** Puts the page's lines ({ icon, label, danger?, run } or '-') into base's "⋮". */
export function setLines(lines) {
  customElements.whenDefined('b-headlines').then(() => window.baseHeadMenu?.set(lines.map((l) => (l === '-' ? l : { icon: l.icon, label: l.label, danger: l.danger }))));
  document.addEventListener('base-head-line', (ev) => lines[ev.detail?.index]?.run?.());
}
