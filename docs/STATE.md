# State of Files

## Done

- Made from base 2.0.0-dev.40 (copy in `base/`, unchanged; see decisions 18 to 22; no stopgap left in `app.css`); the start app's example feature is gone.
- **The script explorer** (decision 16, 2026-12-08): `/files` is a desktop-style explorer (tree with pins, address bar, table or tiles, menu, keys, drag and drop, upload, viewer `/files/view`, text editor `/files/edit`); the server-written pages stay as the first state without script. JSON doors `ExplorerDoors` over the same services; `SaveText` (new, step-up, history `save`); pins `002_pins.sql`. Left out: Word, Excel and PDF libraries (pending the owner's card), syntax colours (decision 17).
- The file explorer carried over from JulOS (its step 8): the app's own places (decision 15: My files per person and Shared, both writable), download, preview, upload (raw door and form), make folder, rename, copy, move, delete as jobs, text and image view, history (`files_audit`, `001_files.sql`), settings (`files.write`, `files.max_mb`, `files.preview_mb`), step-up on every change, one-time ticket for root reads. Namespace `Files.Explorer`, code in `Data|Logic|Service|Integrations|Pages/Explorer/`.
- `/` redirects to `/files` (decision 12); the shared folder is made at the start (decision 11); accent `#141518`.
- Own storage writable (decision 15): `LocalFiles`/`LocalRoots`, writes in `FileBrowser`, `LocalPlacesTests` (two people, escapes, temp name).
- **Viewer previews** (decision 23, 2026-12-09): PDF, Word (.docx), Excel (.xlsx) and .csv in the viewer with the old JulOS libraries vendored in `src/Files/Vendor/` (`ViewPage.js`, `ViewOffice.js`); Word needs `StyleNonce` on the viewer page.
- Tests: 94 (`VendorTests` is new) (`ExplorerDoorsTests`, `ExplorerScriptTests` are new) green against a throwaway PostgreSQL; `check-app.sh --head` clean.

## Next step

Machines through JulOS. `IHostFiles` is the seam (`NoHostFiles` is registered until something else is); an implementation must list the places of a person and open one (SSH logon, strict host key, a password typed per attempt, root places), see decision 7. Open questions for the owner: where the connections to machines are kept (a vault in JulOS, so Files holds no secrets), how Files learns the list of hosts, and whether an agent path replaces SSH. Also open: a quota per person for the own places, and what happens to `people/<id>` when a person is deleted.

## How to start and test

- Run without Docker: a PostgreSQL, then `BASE_DB="Host=...;Database=...;Username=...;Password=..." BASE_DATA=/some/dir dotnet run --project src/Files` (the setup code is in the log).
- Tests: `BASE_TEST_DB="Host=localhost;Port=5433;Username=postgres;Database=files_test" dotnet test --project tests/Files.Tests`.
- Before a push: `base/tools/check.sh` (needs Docker for the walkthrough).
- Publish: not done; release and push are the orchestrator's with the owner's yes.

## Not verified

- The office previews (decision 23) were driven in headless Chromium on 2026-12-09 with made-up files (3-page PDF, small .docx, two-sheet .xlsx, .csv) at 1440 and 375 px, no console or policy errors; not tried: big files (5000 rows, a PDF of hundreds of pages), password PDFs, images and tables inside a .docx, a hostile .docx, the .csv code pages, Firefox and Safari, a real device.

- The walkthrough (Docker, pictures at 375/820/1440 px, light and dark) has not run; the seeds `scripts/walkthrough-*` were checked only by the page budget test and by hand.
- Driven in headless Chromium against a throwaway instance on 2026-12-08: browse, selection, menu, keys, drag, upload, step-up round trip, viewer, editor, phone (375 px); not driven: the question before leaving an unsaved editor (`beforeunload` and `confirm`), a video, Firefox and Safari, a real touch screen (long press was simulated), the walkthrough pages for `/files/view` and `/files/edit` (they need files, the seed is SQL), dark mode of the desktop. `UploadPage.js` and `JobPage.js` were never run in a browser (as in JulOS).
- The two own places were not looked at in a browser at 375 px / wide, light and dark by the walkthrough; the walkthrough seed is SQL only, so no file is seeded there and the lists of the own places show the empty state.
- `O_NOFOLLOW` differs on arm64 (handled by the architecture, never run there); `renameat2` needs glibc 2.28.
- No real machine, no SFTP: the machine places are tested only with `FakeHostFiles`.
- Videos and sounds open in the browser's own player in a tab (the base has no inline tag for them).
