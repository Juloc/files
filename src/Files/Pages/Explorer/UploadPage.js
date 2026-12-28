// UploadPage.js: what the upload page does with script (CODE-06). The form of the file drop already works without it (it posts the files to the page, which takes what a form carries: 256 MiB in all).
// With script each chosen file is sent as the RAW body to the upload door instead, one after the other, with a progress bar: a file is never read into memory here (the browser streams the File), and the server
// takes up to the setting "largest file". A refusal comes back to this page as ?failed=<code>, which the page shows in words.
(() => {
  const meta = document.querySelector('.upload-meta');
  const form = document.querySelector('form.drop-form');
  if (!meta || !form) return;
  const door = meta.dataset.door;
  const input = form.querySelector('input[type="file"]');
  if (!door || !input) return;

  const bar = document.createElement('progress');
  bar.max = 100;
  bar.value = 0;
  bar.hidden = true;
  form.append(bar);

  const query = (file, overwrite) => `${door}?place=${encodeURIComponent(meta.dataset.place)}&dir=${encodeURIComponent(meta.dataset.dir)}&name=${encodeURIComponent(file.name)}${overwrite ? `&overwrite=${overwrite}` : ''}`;
  const t = (key, name) => (meta.getAttribute(`data-t-${key}`) ?? key).replace('{0}', name ?? '');

  // the answer of the door: null when the file arrived, else the code of the refusal
  const send = (file, overwrite) => new Promise((resolve) => {
    const request = new XMLHttpRequest();
    request.open('POST', query(file, overwrite));
    request.setRequestHeader('X-Base', '1');
    request.upload.addEventListener('progress', (event) => { if (event.lengthComputable) bar.value = Math.round((100 * event.loaded) / event.total); });
    request.addEventListener('load', () => {
      if (request.status >= 200 && request.status < 300) { resolve(null); return; }
      let code = 'failed';
      try { code = JSON.parse(request.responseText).error || code; } catch { /* a body that is no JSON: the generic code */ }
      resolve(code);
    });
    request.addEventListener('error', () => resolve('connection_lost'));
    request.send(file);
  });

  form.addEventListener('submit', async (event) => {
    const files = [...input.files];
    if (!files.length) return;
    event.preventDefault();
    bar.hidden = false;
    for (const file of files) {
      bar.value = 0;
      let code = await send(file);
      // a file of that name is there: the person decides (an own place keeps the former one in the bin; a machine has none)
      const gone = () => confirm(`${t('files-fx-replace-text', file.name)} ${t('files-fx-replace-gone')}`);
      if (code?.replace(/^files\./, '') === 'exists') {
        const own = meta.dataset.own === '1';
        if (!(own ? confirm(t('files-fx-replace-text', file.name)) : gone())) continue;
        code = await send(file, own ? '1' : 'final');
        if (code?.replace(/^files\./, '') === 'trash_other_disk' && gone()) code = await send(file, 'final');
      }
      if (code === null) continue;
      location.assign(`${location.pathname}?place=${encodeURIComponent(meta.dataset.place)}&dir=${encodeURIComponent(meta.dataset.dir)}&failed=${encodeURIComponent(code.replace(/^files\./, ''))}`);
      return;
    }
    location.assign(meta.dataset.back);
  });
})();
