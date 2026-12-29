// The computer was allowed and fetches its key within seconds (AllowComputerPage.cs): the page loads itself again until the server says "connected". The mark is written only while it waits, so a finished or ended request stops this by itself.
if (document.querySelector('[data-computer-allowed]')) setTimeout(() => location.reload(), 2000);
