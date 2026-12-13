# State of Files

## Done

- **0.1.1 is released** (2026-12-13, base 2.0.0-dev.74): the Windows 11 explorer with tabs, panes (navigation, details, preview) and view modes (Details, List, Tiles), recycle bin with undo, share links, thumbnails, search, viewer with office previews, text editor, phone layout. Everything before is in [history/STATE-until-0.1.1.md](history/STATE-until-0.1.1.md).
- Tests green against a throwaway PostgreSQL at the 0.1.1 release.
- **SFTP engine built on branch `files-sftp`, not merged** (13 Dec): `SftpHostFiles` with SSH.NET 2026.0.1, the seam `IFileConnections` (its vault side `VaultFileConnections` is registered in the app on the branch `files-machines-wire`), host key check, pool, tested against a throwaway OpenSSH container; no page uses it yet, review-light still to run.
- **On base 2.0.0** (2026-12-13, with xunit.v3 4.0.4): `base/tools/check.sh` green with the walkthrough; pictures looked at (start wide light, phone dark, history phone and wide dark). Nothing visible changed for Files, so no 0.1.2 (the base fixes are chart, flush-card titles, leading dots, `?nodesk=1`).

- **Former people's folders, server side only** (13 Dec, merged from `files-own-places`, decision 66): `ListFormerPeople`, `KeepFormerPerson`, `DeleteFormerPerson` and the three doors under `/api/files/people/former`, with the used-bytes of the own places (decision 65); tested (`FormerPeopleTests`, `UsedBytesTests`), no screen yet.
- **JulOS link and connections built, server side only** (13 Dec, branch `files-julos-link`, decision 64, plan steps 1 and 2): rights `hosts` and `vault`, the client, the `files_connections` table and the five services with `ReadConnectionSecret` for the engine; tested with JulOS in memory, not against a real JulOS. No screen yet (waits for the owner's look).

- **SFTP engine fixes of the first review** (13 Dec, branch `files-sftp-fixes`, decision 68 b, g, h, i): one connection per person, place and logon serves overlapping requests in turn, no leak after a cancelled logon, a link at the destination goes as a link, honest comment on secrets in memory, a failed remembered password is not retried, a typed password always logs on afresh, bounded listings; tested against the throwaway OpenSSH container (`check.sh --quick`), not on a real machine.

## Waiting

- **Phone ⋮ stopgap stays** (decision 63): base's ⋮ part works only for server-drawn pages; the base chief builds one for browser-built pages after v2.0.0, then Files switches and drops its own.
- **Open small faults:** pictures over 40 megapixels show their badge only after about two seconds; panes and view modes are kept per browser, not per account (base has no store for personal prefs yet).

## Next step

Machines, server side of decisions 69 and 70 built on branch `files-machines-s1` (two modes, logon with remember, trust on first use, add and remove a machine, usage door; tests green with `check.sh --quick`, no screens, no real JulOS, no `review-light` yet); the screens are next.

Machines through Files' own SFTP, secrets in the JulOS vault (decision 64, plan [PLAN-MACHINES.md](PLAN-MACHINES.md)). SSH.NET is approved (decision 67) and the engine is built; next the JulOS side of `IFileConnections`, the connections page and `review-light`. Also open: used space on the start page (decision 65); keep or delete a deleted person's folder (decision 66, base hook asked).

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
