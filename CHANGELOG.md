# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## Unreleased

- The app's own storage is writable (decision 15): **My files** (a folder of your own that nobody else can see or reach) and **Shared** (one folder for everyone who is signed in), upload, make folders, rename, copy, move and delete in both, copy and move between them, search in both. The explorer opens My files. The switch "Write files" now applies to machines only; every change still needs a fresh proof and stands in the history.
- The file explorer, carried over from JulOS (its step 8, decisions 1 to 10 in `docs/DECISIONS.md`): `/files` for every signed-in person: the shared folder (read only, hidden names stay hidden, no link leaves it) and, behind the seam `IHostFiles`, the places of machines (none yet); browse, search, download, upload (raw door with script, a form without), make folder, rename, copy, move and delete (a job with its page, cancel), the text of a file, images, `/files/history` and `/files/settings` (the administrator: the switch "Write files" off by default, the largest file and preview). Every change needs a fresh proof; a read on a root place needs a one-time ticket. Migration `001_files.sql`.
- `/` is the explorer; the shared folder `shared` in the data folder is made at the start. The example feature of the start app is gone.
- Colour: the owner's black (`#141518`).

## 0.1.0

- Made from base 2.0.0-dev.21 with `new-app.sh`.
