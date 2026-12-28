// UploadPage.js: what the upload card does with script (CODE-06). The form of the file drop already works without it (it posts the files to the page, which takes what a form carries: 256 MiB in all).
// With script each chosen file is sent as the RAW body to the upload door instead, one after the other, with a progress bar: a file is never read into memory here (the browser streams the File), and the server
// takes up to the setting "largest file". A refusal comes back to the page as ?failed=<code>, which shows it in words. The card is a window over the folder or a page of its own, so the script listens on the
// document (before the window's own handler, which would post the form).
const send = (door, meta, file, overwrite, bar) => new Promise((resolve) => {
  const request = new XMLHttpRequest();
  request.open('POST', `${door}?place=${encodeURIComponent(meta.dataset.place)}&dir=${encodeURIComponent(meta.dataset.dir)}&name=${encodeURIComponent(file.name)}${overwrite ? `&overwrite=${overwrite}` : ''}`);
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

const busy = new WeakSet();

async function upload(form, meta, files) {
  const door = meta.dataset.door;
  const bar = document.createElement('progress');
  bar.max = 100;
  bar.value = 0;
  form.append(bar);
  const t = (key, name) => (meta.getAttribute(`data-t-${key}`) ?? key).replace('{0}', name ?? '');
  for (const file of files) {
    bar.value = 0;
    let code = await send(door, meta, file, '', bar);
    // a file of that name is there: the person decides (an own place keeps the former one in the bin; a machine has none)
    const gone = () => confirm(`${t('files-fx-replace-text', file.name)} ${t('files-fx-replace-gone')}`);
    if (code?.replace(/^files\./, '') === 'exists') {
      const own = meta.dataset.own === '1';
      if (!(own ? confirm(t('files-fx-replace-text', file.name)) : gone())) continue;
      code = await send(door, meta, file, own ? '1' : 'final', bar);
      if (code?.replace(/^files\./, '') === 'trash_other_disk' && gone()) code = await send(door, meta, file, 'final', bar);
    }
    if (code === null) continue;
    location.replace(`${form.getAttribute('action')}&failed=${encodeURIComponent(code.replace(/^files\./, ''))}`);
    return;
  }
  location.replace(meta.dataset.back);
}

document.addEventListener('submit', (event) => {
  const form = event.target;
  const meta = form.matches?.('form.drop-form') && form.parentElement.querySelector('.upload-meta');
  const files = meta && [...form.querySelector('input[type="file"]').files];
  if (!meta || !meta.dataset.door || !files.length) return;
  event.preventDefault();
  event.stopPropagation();
  if (busy.has(form)) return;
  busy.add(form);
  upload(form, meta, files);
}, true);
