# The drive: `/dav`

Files over WebDAV (RFC 4918, class 1 and 2), so a computer's own file manager opens them, and "Send to" in its right-click menu. The plan is [PLAN-DRIVE.md](PLAN-DRIVE.md); the door, the settings page and the script for Linux are built, Windows is not.

Code: `Service/Dav` (the door, the inbox, the script's door), `Logic/Dav` (addresses, XML, locks, the inbox's notification), `Data/Dav` (the key, the list of doors, the inbox's name), `Service/Dav/linux.sh`, `Pages/Computers`.

## What it shows

`/dav` holds two folders: `Eigene Dateien` and `Gemeinsam` for a person whose language is German, else `My files` and `Shared`. All four names are addresses, whatever the language, and an answer speaks of a folder by the name it was asked with. No machine, no NAS, no Google Drive, no recycle bin. (In the browser the two places are called "Meine Dateien" and "Geteilt".)

## Methods

OPTIONS, PROPFIND (depth 0 and 1; anything else is refused), GET with one range, HEAD, PUT, MKCOL, DELETE, MOVE, COPY, LOCK, UNLOCK, PROPPATCH.

## Send to: `PUT /dav/inbox/<name>`

The same key and the same guard as the drive; it is no folder of the drive (listing or reading it is 404).

- The file lands in the inbox folder of My files: `Eingang` or `Inbox` by the person's language, made on first use. The name chosen then stays (`files_drive_inbox`); a removed folder is made again, and a FILE of that name stays as it is (the folder gets a number).
- A taken name gets a number (`a (2).txt`), nothing is overwritten. The answer is 201 with the name the file has, as text.
- Hidden names (a dot in front) are 403, names that are no plain file name 400, `Content-Range` 400, too large 413. At most 3 transfers at once per person (503).
- ONE notification (`files.inbox`) when no further file arrived for 20 seconds and none is on its way: one file opens its page (with the download), several open the folder. In memory: a restart within those seconds loses the notification, never a file.

## The page "Use as a drive" (`/files/computers`)

Every signed-in person, their own computers only (base's `ListOwnKeys`, `CreateOwnKey`, `RevokeOwnKey`, decision 1088). A key lives 365 days; a computer that ends within 14 days is named on top of the page. The command and the key are shown once, in the answer to the post. Without an https address (`site.address`) the page says so and makes no key.

## The script for Linux (`GET /clients/linux.sh`)

Open to everybody: it holds no secret, only the app's https address (never the request's `Host`). `sh -c "$(curl -fsSL <app>/clients/linux.sh)"`; `... files --remove` takes it all away.

- The key is typed unseen, checked with one `PROPFIND`, kept by `secret-tool`, else in `~/.config/files-drive/key` (0600). curl reads it from standard input (`-q -K -`), so it is in no process list; no `~/.curlrc` is read.
- "Send to": `~/.local/share/Thunar/sendto/`, and a script each for Nautilus and Nemo (their menu "Scripts"). Several files, any name, progress by `notify-send` from 20 MB, folders are refused with a sentence.
- Drive: `gio mount davs://files@<host>/dav/`, one line in `~/.config/gtk-3.0/bookmarks` (only its own line is added or removed), reconnect by `~/.config/autostart/`. Without `gvfs-backends` it says so and sets "Send to" up all the same. Nothing is installed.
- The folders it makes are written down, so `--remove` takes away exactly those that are empty.

## Every check

| Check | Where |
|---|---|
| HTTPS only; a request with `Origin` or `Sec-Fetch-Site` (a browser) is 403; the session cookie is never read | base `KeyDoor` |
| A live key of the scope `drive` (Bearer, or Basic with the key as password); wrong ones counted per address; 1200 calls a minute per key | base `KeyDoor` |
| The person has the right of the scope (a session's: every signed-in person uses the explorer); a read-only key only reads | base `KeyDoor` |
| A drive key opens nothing else: not the tool door, no page, no other door | the scope is part of the key's stored hash |
| Every access goes through `ListFolder`, `ReadEntry`, `OpenDownload`, `UploadFile`, `MakeFolder`, `RenameEntry`, `CopyEntries`, `DeleteEntries` as the person of the key; the door touches no file | `Service/Dav` |
| A drive key opens My files and Shared only; My files is derived from the key's person | `PlaceAccess.OpenForAsync` |
| The address is read as sent: `..` and `.` (however written), encoded slashes, control characters and broken encoding are 400 | `DavTarget` |
| Names with a dot are unreachable; links that lead outside a place are invisible and never replaced | `DavTarget`, `FileBrowser` |
| `Destination` must be on this scheme, host and port and below `/dav`, and is read like the address | `DavDoor.Destination` |
| XML: no DTD (so no entity), no resolver, at most 64 KiB and 16 levels; a PROPFIND names at most 64 properties of 4 KiB together; names are written as text | `DavXml` |
| GET is always `attachment`, `application/octet-stream`, `nosniff`, `default-src 'none'; sandbox` | `DavDoor.Get` |
| PUT: at most `files.max_mb`; streamed to a temporary name and renamed when whole; a body shorter than announced is thrown away; `Content-Range` is refused | `DavDoor.Put`, `UploadFile` |
| What is deleted or replaced goes to the recycle bin; a folder is never replaced or merged; a link is never replaced | the services |
| Every change writes the history first (`started`), as in the browser | the services |

## Locks

Exclusive write locks, in memory, 10 minutes unless asked, at most 1 hour, at most 100 per person. A lock keeps out every OTHER key (also one of the same person), whatever token that sends; the holder needs no token. The browser and the tools never ask, so a lock never locks a person out. A restart ends all locks.

## Where it differs

- MOVE or COPY onto a folder, or a folder onto a file, is 409 even with `Overwrite: T`: the client deletes first.
- A lock or an upload of nothing makes an empty file first; replacing an EMPTY file through the drive leaves nothing in the bin.
- macOS' `._name` and `.DS_Store` are accepted and thrown away (they are hidden names, which Files never keeps).
- PROPPATCH answers 200 and keeps nothing: a file's times are not taken from the client.
- The drive has its own counts per person, apart from the browser's: its calls are limited by the key's 1200 a minute, not by the browser's 60 transfers a minute. At most 3 downloads or uploads and 3 copies at once (then 503).
- A name sent in the other Unicode form finds the stored one.

## Not checked

A real `gio mount`, a real keyring and the menus of Thunar, Nautilus and Nemo: the script is tested with a home of its own and stand-ins for `gio`, `secret-tool` and `notify-send`. Windows and macOS themselves; only their requests as they are known were imitated in tests. Windows also asks `OPTIONS /` and `PROPFIND /` outside `/dav`, which the app does not answer.
