# State of Files

## Done

- **0.1.1 is released** (2026-12-13, base 2.0.0-dev.74): the Windows 11 explorer with tabs, panes (navigation, details, preview) and view modes (Details, List, Tiles), recycle bin with undo, share links, thumbnails, search, viewer with office previews, text editor, phone layout. Everything before is in [history/STATE-until-0.1.1.md](history/STATE-until-0.1.1.md).
- Tests green against a throwaway PostgreSQL at the 0.1.1 release.

## Waiting

- **base 2.0.0** (not tagged yet, last tag dev.74; Files 0.1.1 already runs on dev.74): then sync with `scripts/sync-base.sh`, run `base/tools/check.sh`, look at all sizes. A 0.1.2 only when the sync changes something visible; report "release-ready" to the coordinator, who releases with the owner's yes.
- **Phone ⋮ stopgap stays** (decision 63): base's ⋮ part works only for server-drawn pages; the base chief builds one for browser-built pages after v2.0.0, then Files switches and drops its own.
- **Open small faults:** pictures over 40 megapixels show their badge only after about two seconds; panes and view modes are kept per browser, not per account (base has no store for personal prefs yet).
- **Dependabot:** xunit.v3 4.0.3 to 4.0.4 waits on its branch; take it with the next base sync and test run.

## Next step

Machines through JulOS. `IHostFiles` is the seam (`NoHostFiles` is registered until something else is); an implementation must list the places of a person and open one (SSH logon, strict host key, a password typed per attempt, root places), see decision 7. Open questions for the owner: where the connections to machines are kept (a vault in JulOS, so Files holds no secrets), how Files learns the list of hosts, and whether an agent path replaces SSH. Also open: a quota per person for the own places, and what happens to `people/<id>` when a person is deleted.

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
