// The window of "Google verbinden" once Google is connected (decisions 78 and 80): it tells the frames of this app that waited for it (the channel of the sign-in, same browser and origin) and, right after a connect, closes itself. A window
// the browser does not let a script close stays with what the page says.
(() => {
  const done = document.querySelector('[data-drive-done]');
  if (!done) return;
  if ('BroadcastChannel' in window) {
    const channel = new BroadcastChannel('files-pick');
    channel.postMessage('drive-connected');
    channel.close();
  }
  if (done.dataset.driveDone === 'close') setTimeout(() => window.close(), 200);
})();
