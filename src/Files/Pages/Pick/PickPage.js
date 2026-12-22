// The script of the pick and save windows (decision 74). The page works without it (links and a form); this only talks to the window that holds the page.
// A message for the app goes to ONE origin, the one the server wrote into data-origin from the connected app (never "*"), and to the parent when the page is in a frame, else to the window that opened it.
(() => {
  const root = document.querySelector('[data-pick]');
  if (!root) return;
  const kind = root.dataset.pick;
  const origin = root.dataset.origin || '';

  // The app believes a message only from the window it opened itself: this page in its frame, or its own popup. A popup that THIS page opened from inside the frame (PickPopupLink, when the cookie does not reach the frame) is not one of them,
  // so it hands its message to the frame (same origin), and the frame sends it on.
  const framed = window.parent !== window;
  const TYPES = ['base.files.pick', 'base.files.save', 'base.files.cancel'];
  if (framed && origin) {
    window.addEventListener('message', (e) => {
      if (e.origin === location.origin && e.source !== window.parent && e.data && e.data.v === 1 && TYPES.includes(e.data.type)) window.parent.postMessage(e.data, origin);
    });
  }

  function send(message) {
    if (!origin) return false;
    if (framed) { window.parent.postMessage(message, origin); return true; }
    const opener = window.opener;
    if (!opener || opener === window) return false;
    let frame = false;
    try { frame = opener.location.origin === location.origin && opener.parent !== opener; } catch (e) { /* another origin: this is the app's window */ }
    opener.postMessage(message, frame ? location.origin : origin);
    if (frame) setTimeout(() => window.close(), 100);          // the app does not know this window and cannot close it
    return true;
  }

  // The sign-in runs in a window of its own (never in a frame): when that window comes back signed in, it says so to the frames of this app in the same browser; a frame that waited loads again, answers, and the window closes itself.
  // A frame on another site hears nothing (the browser keeps the channel apart) and gets no cookie: then nobody answers, and the person chooses in the window.
  const signed = root.dataset.signed === '1';
  if ('BroadcastChannel' in window) {
    const channel = new BroadcastChannel('files-pick');
    // "Google verbinden" ran in a window of its own (/drive/connect); when it says it is done, the page that offered it loads again and shows the files
    if (root.dataset.drive === 'connect') channel.addEventListener('message', (e) => { if (e.data === 'drive-connected') location.reload(); });
    if (framed) {
      channel.addEventListener('message', (e) => { if (e.data !== 'signed-in') return; if (signed) channel.postMessage('goes-on'); else location.reload(); });
      if (signed) channel.postMessage('goes-on');
    } else if (signed && !root.dataset.result) {
      channel.addEventListener('message', (e) => { if (e.data === 'goes-on') window.close(); });
      channel.postMessage('signed-in');
    }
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
