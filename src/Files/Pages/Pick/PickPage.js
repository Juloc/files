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

  if (kind === 'save' && !root.dataset.result) naming();

  // The file's name never stands in an address. A save window without a result says it is ready: a frame to the app that holds it, a window the frame opened to that frame. Only an answer from exactly that window AND origin is taken,
  // as text (never as HTML), at most 150 characters. What the person typed over it is kept for the life of this frame (window.name stays over the loads inside it).
  function naming() {
    const field = root.querySelector('input[name="name"]');
    const row = root.querySelector('[data-save-name]');
    const clean = (v) => String(v).replace(/[\u0000-\u001f\u007f]/g, '').slice(0, 150);
    let received = '';
    const typed = () => { try { const kept = JSON.parse(window.name); return typeof kept.typed === 'string' ? kept.typed : null; } catch (e) { return null; } };
    if (field) field.addEventListener('input', () => { window.name = JSON.stringify({ typed: field.value }); });
    const show = () => {
      if (row && received) row.textContent = received;
      if (field) field.value = typed() ?? (received || field.value);
    };
    show();
    const isName = (d) => !!d && d.type === 'base.files.name' && d.v === 1 && typeof d.name === 'string';
    const isReady = (d) => !!d && d.type === 'base.files.ready' && d.v === 1;

    // who may tell this window the name: the frame's parent (the app), or, for a window the frame of this app opened, that frame
    let teller = null, tellerOrigin = '';
    if (framed) { teller = window.parent; tellerOrigin = origin; }
    else if (window.opener && window.opener !== window) {
      try { if (window.opener.location.origin === location.origin && window.opener.parent !== window.opener) { teller = window.opener; tellerOrigin = location.origin; } } catch (e) { /* another origin: no frame of ours */ }
    }
    window.addEventListener('message', (e) => {
      if (teller && e.source === teller && e.origin === tellerOrigin && isName(e.data)) { received = clean(e.data.name); show(); return; }
      // a window this very frame opened asks for the name (same origin)
      if (!framed || e.origin !== location.origin || !e.source || !isReady(e.data)) return;
      let mine = false;
      try { mine = e.source.opener === window; } catch (x) { /* not ours */ }
      if (mine) e.source.postMessage({ type: 'base.files.name', v: 1, name: typed() ?? received }, location.origin);
    });
    if (teller && tellerOrigin) teller.postMessage({ type: 'base.files.ready', v: 1 }, tellerOrigin);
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
