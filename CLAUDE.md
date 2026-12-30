# Files: start here

A small self-hosted file explorer: browse, search, upload, share and preview the person's files, on the phone and at the desk.

Built on the shared framework. base version: **2.0.1-dev.186** (the copy in `base/`, never edited here).

**Read first:** [base/START.md](base/START.md) (how an app is built; until this copy has it, [base/RULES-INDEX.md](base/RULES-INDEX.md)), then [docs/STATE.md](docs/STATE.md) (what runs, what is open).

## Special here

- These are people's files: deleting goes to the recycle bin (30 days) with "Undo"; never a direct delete.
- No path leaves its place (`RemotePath.Normalize`); tests stand in `FilePureTests` and `FilesTests`.
- Public share links, thumbnails and the raw doors for file bytes have their own guard: a change there is a security change.
- Other machines and the NAS are reached by SFTP with stored secrets (SSH.NET is the extra package); Google Drives are read only.
- Other apps rely on the doors `files.pick` and `files.save` (the person chooses in an embedded page).
- The explorer is plain pages (decision 144): a folder, sort, view or page is a link and loads its page; `FilesPage.js` only adds what a page cannot do and never draws the list. The viewers and the editor are script, and `Vendor/` holds their third-party scripts.

## Where things are

| Path | What |
|---|---|
| `src/Files/Logic/Explorer` | rules of the file operations |
| `src/Files/Integrations` | SFTP explorer, Drive, NAS, JulOS |
| `src/Files/Logic/Links`, `src/Files/Logic/Pick` | share links and the pick and save doors |
| `src/Files/Workers` | bin and thumbnail sweepers |
| `src/Files/Vendor` | third-party viewers |
| `src/Files/Migrations` | numbered SQL, only added |

## Look up when needed

- [docs/DECISIONS.md](docs/DECISIONS.md): why things are as they are
- [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md): build and test
- [docs/PLAN-SEARCH.md](docs/PLAN-SEARCH.md): search over everything, not built
- [docs/PLAN-MACHINES.md](docs/PLAN-MACHINES.md): folders on other machines; code points to it
- [docs/LESSONS.md](docs/LESSONS.md): mishaps
