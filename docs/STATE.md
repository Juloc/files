# State of Files

## Done

- **0.1.1 is released** (2026-12-13, base 2.0.0-dev.74): the Windows 11 explorer with tabs, panes (navigation, details, preview) and view modes (Details, List, Tiles), recycle bin with undo, share links, thumbnails, search, viewer with office previews, text editor, phone layout. Everything before is in [history/STATE-until-0.1.1.md](history/STATE-until-0.1.1.md).
- Tests green against a throwaway PostgreSQL at the 0.1.1 release.
- **SFTP engine built on branch `files-sftp`, not merged** (13 Dec): `SftpHostFiles` with SSH.NET 2026.0.1, the seam `IFileConnections` (its vault side `VaultFileConnections` is registered in the app on the branch `files-machines-wire`), host key check, pool, tested against a throwaway OpenSSH container; no page uses it yet, review-light still to run.
- **On base 2.0.0** (2026-12-13, with xunit.v3 4.0.4): `base/tools/check.sh` green with the walkthrough; pictures looked at (start wide light, phone dark, history phone and wide dark). Nothing visible changed for Files, so no 0.1.2 (the base fixes are chart, flush-card titles, leading dots, `?nodesk=1`).

- **Former people's folders: no code in Files** (13 Dec, decision 66): the own list, `KeepFormerPerson`, `DeleteFormerPerson` and their doors were removed (no stopgaps); it waits for base's hook in the delete dialog. The used-bytes of the own places (decision 65) stay.
- **JulOS link and connections built, server side only** (13 Dec, branch `files-julos-link`, decision 64, plan steps 1 and 2): rights `hosts` and `vault`, the client, the `files_connections` table and `ReadConnectionSecret` for the engine (the five form services of that slice are gone, decision 69: `AddMachine`, `RemoveMachine`, `ReadMachineMode` replace them); tested with JulOS in memory, not against a real JulOS. No screen yet (waits for the owner's look).

- **SFTP engine fixes of the first review** (13 Dec, branch `files-sftp-fixes`, decision 68 b, g, h, i): one connection per person, place and logon serves overlapping requests in turn, no leak after a cancelled logon, a link at the destination goes as a link, honest comment on secrets in memory, a failed remembered password is not retried, a typed password always logs on afresh, bounded listings; tested against the throwaway OpenSSH container (`check.sh --quick`), not on a real machine.
- **Own places, transfers and bin fixed after review A3** (13 Dec, branch `files-local-fixes`, decisions 2, 15, 47): delete by count and depth only, operations list up to 10 000, restore under a file answers `restore_parent_file`, empty-the-bin takes all rows, the sweep removes old `.files-*.part`, a move over a mount copies and deletes; tested in `LocalFixesTests`. A3-7 (into itself through a link) not fixed, not verified.

## Waiting

- **Phone ⋮ stopgap stays** (decision 63): base's ⋮ part works only for server-drawn pages; the base chief builds one for browser-built pages after v2.0.0, then Files switches and drops its own.
- **Open small faults:** pictures over 40 megapixels show their badge only after about two seconds; panes and view modes are kept per browser, not per account (base has no store for personal prefs yet).

## Next step

Stand 13 Dec, 17:15 (paused until midnight by the coordinator's limit stop).

- Branch `files-bundle-1213` = `files-machines` + `files-machines-u1` (machine screens) + `files-machines-tidy` (orphan list and dead form services removed). **Never compiled**: U1's and the bundle's quick checks never got a devq slot. First: `check.sh --quick` on this branch, fix, then full check with walkthrough and look at the pages (375/1440, light/dark).
- Review wave of 13 Dec: `docs/reviews/2026-12-13-*.md`; checked findings in `docs/reviews/2026-12-13-FIXES.md`. Reviewed: A1 SFTP, A2 credentials, A3 local places, A4 services, A5 links/thumbs. Not reviewed: server pages (A6), explorer script (A7, stopped), viewer scripts (A8).
- Fix builders, paused with one WIP commit each, never compiled: `files-sftp-fixes` 4cf9f4c (A1-1..7; pool now serialises one connection per person, place and login, because SSH.NET promises no thread safety), `files-local-fixes` 870c2b3 (A3-1..6). Not briefed yet: A2-1..4/7 and A4-1..7 (after the bundle compiles, they touch the same files). A5 waits for the base parts that replace links and thumbs.
- Then merge all into `files-machines`, full check, merge into `dev`.

Also open: keep or delete a deleted person's folder (decision 66, waits for base hook); NAS wake dialog (waits for the NAS door).

## How to start and test

- Run without Docker: a PostgreSQL, then `BASE_DB="Host=...;Database=...;Username=...;Password=..." BASE_DATA=/some/dir dotnet run --project src/Files` (the setup code is in the log).
- Tests: `BASE_TEST_DB="Host=localhost;Port=5433;Username=postgres;Database=files_test" dotnet test --project tests/Files.Tests`.
- Before a push: `base/tools/check.sh` (needs Docker for the walkthrough).
- Release: the `release` skill, only after the owner's yes (C-04); images are built on GitHub.


## Not verified (short; details in the history file)

- No real device, Firefox or Safari; no real touch screen.
- Machine places in the app only with `FakeHostFiles`; the SFTP engine is tested against one OpenSSH container only (no NAS, no Windows server, no connect timeout case, no `sftp_unavailable` case).
- The public link page `/s/<token>` not looked at in a browser; big office files, password PDFs and hostile .docx not tried.
- `UploadPage.js` and `JobPage.js` never run in a browser; the walkthrough seed has no files, so own places show the empty state.
