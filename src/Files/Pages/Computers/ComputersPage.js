// The answer that shows a new key (ComputersPage.cs): "Back" and a reload must not bring it up again. The entry of the history becomes a plain visit of the page, and a page that is left is emptied,
// so a browser that keeps it in memory has nothing to show.
const once = document.querySelector('[data-key-once]');
if (once) {
  const page = once.dataset.keyOnce;
  history.replaceState(history.state, '', page);
  addEventListener('pagehide', () => document.querySelectorAll('b-copy').forEach((e) => { e.textContent = ''; }));
  addEventListener('pageshow', (event) => { if (event.persisted) location.replace(page); });
}
