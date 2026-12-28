# The drive: `/dav`

Files over WebDAV (RFC 4918, class 1 and 2), so a computer's own file manager opens them. The plan is [PLAN-DRIVE.md](PLAN-DRIVE.md); steps 1 and 2 (the door) are built. There is no settings page yet, so nobody can make a key in the app.

Code: `Service/Dav` (the door), `Logic/Dav` (addresses, XML, locks), `Data/Dav/DavPaths.cs` (the key, the list of doors).

## What it shows

`/dav` holds `My files` and `Shared`, always under these English names. No machine, no NAS, no Google Drive, no recycle bin.

## Methods

OPTIONS, PROPFIND (depth 0 and 1; anything else is refused), GET with one range, HEAD, PUT, MKCOL, DELETE, MOVE, COPY, LOCK, UNLOCK, PROPPATCH.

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

Windows and macOS themselves; only their requests as they are known were imitated in tests. Windows also asks `OPTIONS /` and `PROPFIND /` outside `/dav`, which the app does not answer.
