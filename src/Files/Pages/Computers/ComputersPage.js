// The answer that shows a new key (ComputersPage.cs): "Back" and a reload must not bring it up again. The entry of the history becomes a plain visit of the page, and a page that is left is emptied,
// so a browser that keeps it in memory has nothing to show.
const once = document.querySelector('[data-key-once]');
if (once) {
  const page = once.dataset.keyOnce;
  history.replaceState(history.state, '', page);
  addEventListener('pagehide', () => document.querySelectorAll('b-copy').forEach((e) => { e.textContent = ''; }));
  addEventListener('pageshow', (event) => { if (event.persisted) location.replace(page); });
}

// The command runs in a terminal beside the browser: when the person comes back after a while, the page is loaded again, so the card of the computer that waits is there (docs/DRIVE.md). Never while a window is open or a number is being typed.
let left = 0;
addEventListener('blur', () => { left = Date.now(); });
addEventListener('focus', () => {
  if (left > 0 && Date.now() - left > 2000 && document.querySelector('[data-computers-look]') && !document.querySelector('dialog[open]')
    && ![...document.querySelectorAll('input[name="number"]')].some((field) => field.value)) location.reload();
});
