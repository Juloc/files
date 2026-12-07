// UploadPage.js: what the upload page does with script (CODE-06). The form of the file drop already works without it (it posts the files to the page, which takes what a form carries: 256 MiB in all).
// With script each chosen file is sent as the RAW body to the upload door instead, one after the other, with a progress bar: a file is never read into memory here (the browser streams the File), and the server
// takes up to the setting "largest file". A refusal comes back to this page as ?failed=<code>, which the page shows in words; a fresh proof is asked on the confirm page, which leads back here.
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

  const query = (file) => `${door}?place=${encodeURIComponent(meta.dataset.place)}&dir=${encodeURIComponent(meta.dataset.dir)}&name=${encodeURIComponent(file.name)}`;

  // the answer of the door: null when the file arrived, else the code of the refusal ("stepup.needed" is the base's: a fresh proof is due)
  const send = (file) => new Promise((resolve) => {
    const request = new XMLHttpRequest();
    request.open('POST', query(file));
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
      const code = await send(file);
      if (code === null) continue;
      if (code === 'stepup.needed') { location.assign(meta.dataset.confirm); return; }
      location.assign(`${location.pathname}?place=${encodeURIComponent(meta.dataset.place)}&dir=${encodeURIComponent(meta.dataset.dir)}&failed=${encodeURIComponent(code.replace(/^files\./, ''))}`);
      return;
    }
    location.assign(meta.dataset.back);
  });
})();
