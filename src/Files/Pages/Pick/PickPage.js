// The script of the pick and save windows (decision 74). The page works without it (links and a form); this only talks to the window that holds the page.
// A message goes to ONE origin, the one the server wrote into data-origin from the connected app (never "*"), and to the parent when the page is in a frame, else to the window that opened it.
(() => {
  const root = document.querySelector('[data-pick]');
  if (!root) return;
  const kind = root.dataset.pick;
  const origin = root.dataset.origin || '';

  /** The window the message is for: the parent frame, or the opener (a popup); an opener of this very origin is our own frame, so its parent is the app's window */
  function target() {
    let t = window.parent !== window ? window.parent : window.opener;
    if (!t || t === window) return null;
    try { if (t.location.origin === location.origin) t = t.parent !== t ? t.parent : t.opener; } catch (e) { /* another origin: this is the app's window */ }
    return t && t !== window ? t : null;
  }
  function send(message) {
    const t = target();
    if (!t || !origin) return false;
    t.postMessage(message, origin);
    return true;
  }

  // the answer of the main button: the server rendered it into the page
  if (root.dataset.result) {
    try {
      const result = JSON.parse(root.dataset.result);
      if (kind === 'pick') send({ type: 'base.files.pick', v: 1, files: result.files });
      else if (kind === 'save') send({ type: 'base.files.save', v: 1, slot: result.slot });
    } catch (e) { /* the page says it is done anyway */ }
    return;
  }

  const foot = root.querySelector('.pick-foot');
  const cancel = foot && foot.querySelector('a.btn');
  if (cancel) cancel.addEventListener('click', (e) => { if (send({ type: 'base.files.cancel', v: 1 })) e.preventDefault(); });

  // typing a name for a new folder chooses that row
  root.querySelectorAll('input[name="newdir"]').forEach((field) => field.addEventListener('input', () => {
    const radio = root.querySelector('input[name="dest"][value="new"]');
    if (radio) radio.checked = true;
  }));

  // the number of chosen files on the main button, and one file at most when the app asked for one
  if (kind === 'pick') {
    const boxes = [...root.querySelectorAll('input[name="p"]')];
    const main = foot && foot.querySelector('button');
    const multiple = new URLSearchParams(location.search).get('multiple') === '1';
    if (main) {
      const label = [...main.childNodes].reverse().find((n) => n.nodeType === 3);
      const base = label ? label.textContent.trim() : '';
      const update = () => {
        const n = boxes.filter((b) => b.checked).length;
        if (label) label.textContent = n > 0 ? `${base} (${n})` : base;
        main.disabled = n === 0;
      };
      boxes.forEach((b) => b.addEventListener('change', () => {
        if (!multiple && b.checked) boxes.forEach((o) => { if (o !== b) o.checked = false; });
        update();
      }));
      update();
    }
  }
})();
