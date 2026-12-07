# State of Files

## Done

- Made from base 2.0.0-dev.21 (copy in `base/`, unchanged); the start app's example feature is gone.
- The file explorer carried over from JulOS (its step 8): the app's own places (decision 15: My files per person and Shared, both writable), download, preview, upload (raw door and form), make folder, rename, copy, move, delete as jobs, text and image view, history (`files_audit`, `001_files.sql`), settings (`files.write`, `files.max_mb`, `files.preview_mb`), step-up on every change, one-time ticket for root reads. Namespace `Files.Explorer`, code in `Data|Logic|Service|Integrations|Pages/Explorer/`.
- `/` redirects to `/files` (decision 12); the shared folder is made at the start (decision 11); accent `#141518`.
- Own storage writable (decision 15): `LocalFiles`/`LocalRoots`, writes in `FileBrowser`, `LocalPlacesTests` (two people, escapes, temp name).
- Tests: 81 (80 of the explorer, `PageBudgetTests`) green against a throwaway PostgreSQL; `check-app.sh --head` clean.

## Next step

Machines through JulOS. `IHostFiles` is the seam (`NoHostFiles` is registered until something else is); an implementation must list the places of a person and open one (SSH logon, strict host key, a password typed per attempt, root places), see decision 7. Open questions for the owner: where the connections to machines are kept (a vault in JulOS, so Files holds no secrets), how Files learns the list of hosts, and whether an agent path replaces SSH. Also open: a quota per person for the own places, and what happens to `people/<id>` when a person is deleted.

## How to start and test

- Run without Docker: a PostgreSQL, then `BASE_DB="Host=...;Database=...;Username=...;Password=..." BASE_DATA=/some/dir dotnet run --project src/Files` (the setup code is in the log).
- Tests: `BASE_TEST_DB="Host=localhost;Port=5433;Username=postgres;Database=files_test" dotnet test --project tests/Files.Tests`.
- Before a push: `base/tools/check.sh` (needs Docker for the walkthrough).
- Publish: not done; release and push are the orchestrator's with the owner's yes.

## Not verified

- The walkthrough (Docker, pictures at 375/820/1440 px, light and dark) has not run; the seeds `scripts/walkthrough-*` were checked only by the page budget test and by hand.
- `UploadPage.js` and `JobPage.js` were never run in a browser (as in JulOS).
- The two own places were not looked at in a browser at 375 px / wide, light and dark by the walkthrough; the walkthrough seed is SQL only, so no file is seeded there and the lists of the own places show the empty state.
- `O_NOFOLLOW` differs on arm64 (handled by the architecture, never run there); `renameat2` needs glibc 2.28.
- No real machine, no SFTP: the machine places are tested only with `FakeHostFiles`.
- Videos and sounds open in the browser's own player in a tab (the base has no inline tag for them).
