# Plan: Files as a drive, and "Send to"

**Goal:** a computer shows a person's files as a drive in its own file manager, and a right click on a file sends it to Files. Afterwards the person opens it on any other device. No program has to be installed for the drive itself.

## What a person gets

1. **Settings, "Use as a drive":** a key "Connect a computer". It asks for a name ("Work laptop"), makes a key for this one computer and shows, for Linux and Windows, one command to copy. The list below shows each computer with its last use and a key to end it.
2. **The drive** shows two folders, "My files" and "Shared" (what the person may see in the app, never more). Open, save, copy, rename, new folder, delete. What is deleted or replaced goes to the recycle bin of the app, as in the browser.
3. **"Send to" in the right-click menu:** the chosen files land in the folder "Inbox" of "My files" (made on first use; an existing name gets a number, nothing is overwritten). The computer says "sent", and the person gets a notification with the file's name that opens it for download.

## How

- **WebDAV** (RFC 4918, class 1 and 2) under `/dav`, because file managers of Linux, Windows and macOS speak it without extra programs: OPTIONS, PROPFIND (depth 0 and 1; infinity is refused), GET with ranges, HEAD, PUT, MKCOL, DELETE, MOVE, COPY, LOCK and UNLOCK (locks in memory with a time limit; Windows and macOS write only with them), PROPPATCH answered as they expect. Own code, no package. XML is read with DTDs and external entities off and a small size limit.
- **It holds no rule of its own:** every request goes through the services of `Service/Explorer` and `Service/Trash` (`ListFolder`, `UploadFile`, `MakeFolder`, `RenameEntry`, `CopyEntries`, `DeleteEntries`), so rights, limits, the bin and the history are the same as in the browser. Machines, the NAS and Google Drive are not part of the drive in this step.
- **Sign-in:** Basic over HTTPS with the person's name and the key of the computer; the framework's access tokens are used (`TokenCallerReader`, hashed, can be ended, limited tries), with a scope that opens only `/dav` and nothing else of the app. A token of another kind does not open `/dav`. No cookie is read there, so no page can use it. Without HTTPS it answers 403.
- **Names:** as in the explorer (no `..`, no control characters, Unicode normalised for the comparison); names Windows cannot hold are listed but marked, not changed.
- **The commands** come from the app (`clients/`), short scripts a person can read, without administrator rights: 
  - Linux: store the key in the desktop's keyring, attach the drive (`gio mount davs://…`, or `davfs2` where it is there), add a bookmark, add "Send to" for Thunar (`~/.local/share/Thunar/sendto/`), Nautilus and Nemo. `--remove` takes everything away again.
  - Windows (PowerShell): `net use` with the key in the Windows credential store, and an entry in the "Send to" folder.
- "Send to" uploads by PUT in the background, shows progress for big files, and works without the drive.

## Order

1. The door with sign-in, PROPFIND, GET, and the tests against each other (person A never reaches what is B's).
2. Writing, the bin, locks.
3. The settings page and the notification.
4. The scripts.

## Tests

Sign-in (wrong key, ended key, key of another kind, no HTTPS, cookie alone), two persons against each other for every method, path tricks (`..`, encoded slashes, symlinks), size limit, an XML bomb, a broken upload leaves nothing behind, a replaced file is in the bin, two writers and a lock. Then by hand with real clients: `gio` or `davfs2` on Linux, `litmus` if it can be installed in the test environment.
