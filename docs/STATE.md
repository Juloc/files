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

Stand 13 Dec, 23:25. **On `dev` now:** the machines server side, the machine screens (U1), the tidy branch and the review fixes A1-1..7 (SFTP) and A3-1..6 (own places, transfers, bin). The full build and tests are green on GitHub (run 49171513308; `base/tools/check-gh.sh` works for Files since `build.yml` has `workflow_dispatch`). Never looked at in a browser; not tried against a real JulOS, SSH server or NAS.

In this order:
1. **Look** at the machine screens (logon card and dialog, changed-key warning, drives with space, add page without JulOS) at 375 and 1440, light and dark (pictures: branch `files-mockups-machines`, f1-f3, g1-g2).
2. **Fix A2-1..4/7 and A4-1..7** (`docs/reviews/2026-12-13-FIXES.md`): two builders on separate branches from `dev` (A2 touches the JulOS link and connections, A4 the explorer services; no shared files). A2-1 and A4-1 are medium.
3. **Review A6 to A8** (server pages, explorer script, viewer scripts), never done.
4. **NAS wake question: built on branch `files-nas-wake` (15 Dec, decision 71), not looked at in a browser, not tried against a real NAS app.** Was: base's `WakeAsk` is in base v2.0.1-dev.10 (sync with `--pre`); the NAS app's API for other apps is in the nas repo, docs/DEVELOPMENT.md "For other apps" (connect once as app `files` with scopes nas.status + nas.wake; status poll only while the question is open; a lease after the click, renewed every 5 min while a NAS folder is open).
5. Pictures over 40 MP: base's `PictureLimits.MaxFor` (JPEG up to 200 MP, shrink-on-load) is on base dev; switch `ThumbCache` to it at the next sync instead of its own 40 MP limit.

Also open: keep or delete a deleted person's folder (decision 66, waits for base's hook); A5 (links, thumbs) waits for the base parts that replace them. The branches `files-machines*`, `files-sftp-fixes`, `files-local-fixes`, `files-bundle-1213` are merged and can be deleted; `files-mockups-machines` holds the pictures.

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
