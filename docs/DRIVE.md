# The drive: `/dav`

Files over WebDAV (RFC 4918, class 1 and 2), so a computer's own file manager opens them, and "Send to" in its right-click menu. The plan is [PLAN-DRIVE.md](PLAN-DRIVE.md); the door, the settings page and the script for Linux are built, Windows is not.

Code: `Service/Dav` (the door, the inbox, the script's door), `Logic/Dav` (addresses, XML, locks, the inbox's notification), `Data/Dav` (the key, the list of doors, the inbox's name), `Service/Dav/linux.sh`; connecting a computer: `Pages/Computers`, `Service/Computers`, `Logic/Computers`, `Data/Computers`.

## What it shows

`/dav` holds two folders, named as the two places are in the app, in the person's language (the same texts, `DavFolders`): `Meine Dateien` and `Geteilt` in German, `My files` and `Shared` in English. All names are addresses, whatever the language, and an answer speaks of a folder by the name it was asked with. No machine, no NAS, no Google Drive, no recycle bin.

## Methods

OPTIONS, PROPFIND (depth 0 and 1; anything else is refused), GET with one range, HEAD, PUT, MKCOL, DELETE, MOVE, COPY, LOCK, UNLOCK, PROPPATCH.

## Send to: `PUT /dav/inbox/<name>`

The same key and the same guard as the drive; it is no folder of the drive (listing or reading it is 404).

- The file lands in the inbox folder of My files: `Eingang` or `Inbox` by the person's language, made on first use. The name chosen then stays (`files_drive_inbox`); a removed folder is made again. A file of that name, or a link that leads outside, stays as it is (the folder gets a number). A lock of another key on the folder is 423.
- A taken name gets a number (`a (2).txt`), nothing is overwritten. The answer is 201 with the name the file has, as text.
- Hidden names (a dot in front) are 403, names that are no plain file name 400, `Content-Range` 400, too large 413. At most 3 transfers at once per person (503).
- ONE notification (`files.inbox`) when no further file arrived for 20 seconds and none is on its way, and at the latest 2 minutes after the first: count and the first 5 names; one file opens its page (with the download), several open the folder. It has a key, so a later one takes its place (also an unread one of an earlier batch). In memory: a restart meanwhile loses the notification, never a file.

## The page "Use as a drive" (`/files/computers`)

Every signed-in person, their own computers only (base's `ListOwnKeys`, `CreateOwnKey`, `RevokeOwnKey`, decision 1088). A key lives 365 days; a computer that ends within 14 days is named on the page. On top stands the one way to connect: the command, then "Allow". A computer that waits right now and comes from the person's own network stands above it as its card (at most 3); the page loads itself again when the person comes back to it from the terminal.

"Connect another way" is the way with a key: the command (with `--key`) and the key are shown once, in the answer to the post, and do not come back with "Back" (`ComputersPage.js`).

Without an https address (`site.address`, a plain host name), or when the page is open at another address than the stored one, the page says so and makes no key. A new key, whichever way it was made, is told to the person in a notification (`files.computer`, `ComputerNotice`), on all their devices.

## Connecting with one tap

After RFC 8628 (the device grant). No key is typed or shown.

1. The computer: `POST /clients/connect` with its `name`. The answer: `device` (256 random bits, only the computer has it), `number` (4 digits, no secret), `link` with a `code` (64 random bits), `wait` (3 seconds), `ends` (600), and the link as a QR code (`qr`, drawn by the script). Plain lines `word value`, because a shell script reads them.
2. The person opens the link where they are signed in (`/files/computers/allow?c=…`): the name, the number, where the request comes from, what the computer may do then, "Allow" and "Do not allow". "Allow" is a post with the form token and the press of a critical step, the same as for a key made by hand (AUTH-15); it writes down the person and their session, and no key. **A request that is not surely from the person's own network does not show the number: it is typed**, read from the computer; wrong ones are counted per person. From the own network it stays one tap. Where the person has a computer of that name, a ticked box offers to end its access; that happens in the moment the new key is made. Until the computer has fetched its key, "Do not allow" still takes the "Allow" back.
3. The computer: `POST /clients/connect/ask` with `device`, every 3 seconds. The answer is `state waiting`, `slower` (asked again within 2 seconds), `denied`, `expired`, `used`, or ONCE `state key` with the key, its name and whose files it opens. The key is made in that moment, with the rights, the 365 days, the limit of 10 and the line in the history of `CreateOwnKey`; the script says whose files they are.

| What could go wrong | What holds |
|---|---|
| A stranger starts requests | They only fill a table: 5 in 10 minutes per address (an IPv6 counts as its /64), 50 open in all, deleted when they are an hour old (at the next start, else by the daily sweep). Nobody is told. A browser is refused (`Origin`, `Sec-Fetch-Site`), so no web site can start one from a person's address |
| Somebody guesses a code | 64 random bits, 10 minutes, wrong ones counted per person (429); the code opens the card, never the key. Whoever allows connects the computer with their OWN files, and the computer says whose they are |
| Somebody guesses the secret of a computer | 256 random bits; wrong ones counted per address and slowed down, the right one never held up by them; the answer is the one of an ended request |
| Two fetch at once, or one twice | The row is held and used up in the transaction that makes the key: one gets it, every other question is told `used`, and the script says to disconnect the new computer |
| A person is led to allow a stranger's computer | The number stands only on the computer that asked: for a request from another network, or from nobody knows where, the card warns, does not show it and wants it typed, so a link alone opens nothing (no new sign-in: base decision 762); one from another network never stands on the person's page. The name is the computer's own word: cleaned of everything but letters, digits and `- _ . '`, at most 40, in quotes, never markup. The notification says that a computer is new; "Disconnect" ends it at once |
| The person signs out, is blocked, or ends the session from another device in between | The session that allowed, the person's right and the limit are asked again when the key is made (`ISessionGate`): no session, no key |
| Somebody reads the database, a backup or a log | The table holds the SHA-256 of `device` and of `code`, never a key; bodies are not logged; the key goes only into the one answer (`no-store`) |

**Where a request comes from** (`ComputerRequestRules.OwnAddress`, `From`): the same network is the same public address, the same IPv6 /64, or two private IPv4 addresses with the same first three numbers. An address that may stand for everybody is unknown: this machine, its gateway, 172.16.0.0/12 (Docker), or one with forwarded headers nobody read (a proxy that is not named in the settings).

## The script for Linux (`GET /clients/linux.sh`)

Open to everybody: it holds no secret, only the app's https address (never the request's `Host`). The page shows the one line that runs it (`ClientScripts.LinuxCommand`): it fetches with `curl`, else `wget`, follows no redirect, runs only a script that came, and otherwise says that it failed (with `--key`: not to paste the key into the shell). `--remove` at its end takes it all away, also what an address used before left, and says what could not be removed.

- Behind the command: nothing (one tap), `--name "Work laptop"` (else the computer's own name), `--key` (paste a key), `--remove`. Any other word is refused and not repeated: it may be a pasted key.
- One tap: it shows the link, a QR code where the terminal can (UTF-8, wide enough) and the number, then asks until the person answered. The secret of the request and the key go through standard input and variables only: no argument, no output, no log. It follows no redirect and shows no link to another address. Every way it ends says one sentence, also when nothing can be written after the key came (then: disconnect the new computer); interrupted, the computer is not connected and nothing is left.
- With `--key` the key is typed unseen. Either way it is checked with one `PROPFIND`, kept by `secret-tool`, else in `~/.config/files-drive/key` (0600; the script says so when the keyring refused). curl reads it from standard input (`-q -K -`), so it is in no process list; no `~/.curlrc` is read.
- "Send to": `~/.local/share/Thunar/sendto/`, and a script each for Nautilus and Nemo (their menu "Scripts"). Several files, any name, progress by `notify-send` from 20 MB, folders, names that are no UTF-8 and unclear selections (a line break in a name) are refused with a sentence. A script of the person's own with the same name is never touched.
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
| A drive key opens My files and Shared only, whatever service is called with it; My files is derived from the key's person | `PlaceAccess.OpenAsync`, the one opening with a caller |
| The address is read as sent: `..` and `.` (however written), encoded slashes, control characters and broken encoding are 400 | `DavTarget` |
| Names with a dot are unreachable; links that lead outside a place are invisible and never replaced | `DavTarget`, `FileBrowser` |
| `Destination` must be on this scheme, host and port and below `/dav`, and is read like the address | `DavDoor.Destination` |
| XML: no DTD (so no entity), no resolver, at most 64 KiB and 16 levels; a PROPFIND names at most 64 properties of 4 KiB together; names are written as text | `DavXml` |
| GET is always `attachment`, `application/octet-stream`, `nosniff`, `default-src 'none'; sandbox` | `DavDoor.Get` |
| PUT: at most `files.max_mb`; streamed to a temporary name and renamed when whole; a body shorter than announced is thrown away; `Content-Range` is refused | `DavDoor.Put`, `UploadFile` |
| What is deleted or replaced goes to the recycle bin, also the source of a move between the two places; a folder is never replaced or merged; a link is never replaced | the services |
| A name that was free is taken without replacing; a source that changed while it was copied stays (409); an empty former file leaves the bin only when what lies there is empty | `RenameEntry`, `FileTransfer.MoveAsync`, `FormerVersion` |
| Lock and key are asked again after a PUT's body has arrived, and before each step of a long COPY or MOVE | `DavDoor.Still` |
| A reserve stays free on the disk (the larger of 5 GB and 5 percent, settings `files.reserve_gb`, `files.reserve_percent`): 507; the browser and other apps are held to it too | `DiskReserve`, `LocalFiles` |
| PROPFIND: at most 3 at once per person (503), written in pieces, at most 64 MiB (507) | `DavDoor.PropFind`, `DavLimits` |
| An XML body arrives within 10 seconds (408) | `DavDoor.BodyAsync` |
| Every change writes the history first (`started`), as in the browser, with the name of the computer; new uploads never push deletions, moves and replacements out | the services, `FileAudit` |

## Locks

Exclusive write locks, in memory, 10 minutes unless asked, at most 1 hour, at most 100 per person. A lock keeps out every OTHER key (also one of the same person), whatever token that sends; the holder needs no token. The browser and the tools never ask, so a lock never locks a person out. A restart ends all locks.

## Where it differs

- MOVE or COPY onto a folder, or a folder onto a file, is 409 even with `Overwrite: T`: the client deletes first.
- A lock or an upload of nothing makes an empty file first; replacing an EMPTY file through the drive leaves nothing in the bin.
- macOS' `._name` and `.DS_Store` are accepted and thrown away (they are hidden names, which Files never keeps).
- PROPPATCH answers 200 and keeps nothing: a file's times are not taken from the client.
- The drive has its own counts per person, apart from the browser's: its calls are limited by the key's 1200 a minute, not by the browser's 60 transfers a minute. COPY and a move between the two places count with the browser's 120 changes a minute. At most 3 downloads or uploads and 3 copies at once (then 503).
- A name sent decomposed (macOS) finds the stored one, and locks hold for both forms; a new name is stored composed. This knows the Latin script (`DavNames`): the app runs without the system's Unicode tables.
- A long COPY or MOVE that is stopped on the way (lock, ended key, full disk) leaves what had already arrived at the target; no source is lost.

## What stays open

Two strangers behind one public address (a mobile network) count as one network: such a request could stand on the person's page, with its number and its card. 50 open requests keep further computers out for ten minutes; the way with a key goes on. A new password set in the very session that allowed leaves that session, so a request it allowed can still be fetched until its ten minutes are over. Starting the command again on a computer that is connected makes a new key; the old entry stays until it is disconnected.

A check and the step after it are not one operation: a lock taken in the last instant before a file gets its name is not seen (the replaced file is in the bin).

## Not checked

A real `gio mount`, a real keyring and the menus of Thunar, Nautilus and Nemo: the script is tested with a home of its own and stand-ins for `gio`, `secret-tool` and `notify-send`. Windows and macOS themselves; only their requests as they are known were imitated in tests. Windows also asks `OPTIONS /` and `PROPFIND /` outside `/dav`, which the app does not answer.
