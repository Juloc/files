// JobPage.js: a running job reloads its page every second and a half (CODE-06). Without script the page has a "Reload" link; the job runs on the server either way. The marker is written only while the job runs, so a finished job stops the reload by itself.
(() => {
  if (document.querySelector('.job-watch')) setTimeout(() => location.reload(), 1500);
})();
