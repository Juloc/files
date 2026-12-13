# State of Files

## Done

- **0.1.1 is released** (2026-12-13, base 2.0.0-dev.74): the Windows 11 explorer with tabs, panes (navigation, details, preview) and view modes (Details, List, Tiles), recycle bin with undo, share links, thumbnails, search, viewer with office previews, text editor, phone layout. Everything before is in [history/STATE-until-0.1.1.md](history/STATE-until-0.1.1.md).
- Tests green against a throwaway PostgreSQL at the 0.1.1 release.
- **On base 2.0.0** (2026-12-13, with xunit.v3 4.0.4): `base/tools/check.sh` green with the walkthrough; pictures looked at (start wide light, phone dark, history phone and wide dark). Nothing visible changed for Files, so no 0.1.2 (the base fixes are chart, flush-card titles, leading dots, `?nodesk=1`).

## Waiting

- **No release while any stopgap is in the app** (the owner, 2026-12-13; dev pre-releases for testing stay allowed). Files has five from 0.1.1 (path share links, path thumbnails, the "fills the window" page option, the calm phone bar, page items in the bar's ⋮); the list is with the base chief. Each goes when base tags its real part.

- **Phone ⋮ stopgap stays** (decision 63): base's ⋮ part works only for server-drawn pages; the base chief builds one for browser-built pages after v2.0.0, then Files switches and drops its own.
- **Open small faults:** pictures over 40 megapixels show their badge only after about two seconds; panes and view modes are kept per browser, not per account (base has no store for personal prefs yet).

## Next step (hand-over of 13 Dec, 18:30, move to the dev VM)

Nothing of the machines work is on `dev` yet. Everything is pushed; nothing is only on the old PC.

Branches:
- `files-machines`: machines server side (JulOS link, SFTP engine with SSH.NET, two modes, logon with remember, trust on first use, add/remove machine, usage door). Quick checks green.
- `files-bundle-1213` (the one to go on with) = `files-machines` + `files-machines-u1` (machine screens: logon card and dialog, changed-key warning, drives with space, add page without JulOS) + `files-machines-tidy` (orphan list and dead form services removed; its own quick check green) + `docs/reviews/2026-12-13-*` (review wave, confirmed fixes in `...-FIXES.md`) + a longer STATE. **Never compiled as a whole; U1 was never compiled at all.** Expect the door-count test to need 30 (U1 adds `POST /api/files/list`).
- `files-sftp-fixes` (WIP, never compiled): review fixes A1-1..7; the pool serialises one connection per person, place and login.
- `files-local-fixes` (WIP, never compiled): review fixes A3-1..6.
- `files-mockups-machines`: the approved machine pictures (f1-f3, g1-g2).
- `files-machines-s1`, `-wire`, `files-sftp`, `files-julos-link`: already merged into `files-machines`; can be deleted.

Order: quick check on `files-bundle-1213` and fix; merge the two fix branches, check; brief builders for A2-1..4/7 and A4-1..7; review A6-A8 (not done); full check with walkthrough, look at 375/1440 light/dark; merge into `dev`. Not tested against a real JulOS or NAS.

Also open: keep or delete a deleted person's folder (decision 66, waits for base hook); NAS wake dialog (waits for the NAS door); 5 stopgaps wait for base parts (no release before). No open owner questions, no running deploys.

## How to start and test

- Run without Docker: a PostgreSQL, then `BASE_DB="Host=...;Database=...;Username=...;Password=..." BASE_DATA=/some/dir dotnet run --project src/Files` (the setup code is in the log).
- Tests: `BASE_TEST_DB="Host=localhost;Port=5433;Username=postgres;Database=files_test" dotnet test --project tests/Files.Tests`.
- Before a push: `base/tools/check.sh` (needs Docker for the walkthrough).
- Release: the `release` skill, only after the owner's yes (C-04); images are built on GitHub.


## Not verified (short; details in the history file)

- No real device, Firefox or Safari; no real touch screen.
- Machine places only with `FakeHostFiles`; no real SSH or SFTP.
- The public link page `/s/<token>` not looked at in a browser; big office files, password PDFs and hostile .docx not tried.
- `UploadPage.js` and `JobPage.js` never run in a browser; the walkthrough seed has no files, so own places show the empty state.
