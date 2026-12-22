// The window of "Google verbinden" after the connect (decision 78): it tells the frames of this app that waited for it (the channel of the sign-in, same browser and origin) and closes itself. A window the browser does not let a script
// close stays with the line that says it is done.
(() => {
  if (!document.querySelector('[data-drive-done]')) return;
  if ('BroadcastChannel' in window) {
    const channel = new BroadcastChannel('files-pick');
    channel.postMessage('drive-connected');
    channel.close();
  }
  setTimeout(() => window.close(), 200);
})();
