# State of Files

## Done

- **User-test server fixes, branch `files-ut-server`** (decision 34 ff., 2026-12-12): `GET /api/files/search` (F09). More below as each step lands. No screen yet.
- **Calm phone explorer, thumbnails, badges, + and share** (decision 29, 2026-12-11, branch `files-explorer`): the doors `/api/files/thumb` and `/api/files/links` (decisions 31 and 32) are used as they are; the explorer's link dialog is the viewer's (days chosen, the button makes the link, a request that waited for the proof resumes after it). Stopgap rules for the calm bar in `FilesPage.css` (base to take over, C-14).
- **Viewer on a phone** (decision 30, branch `files-viewer`): the bar lives in the top bar (stopgap for the base, C-14), swipe between files, exact fit, Share (share sheet, else a link through `/api/files/links`, a door another builder makes). See "Not verified" for what was driven.
- The public link page and the link dialog are calm (one name, one line "size · works until", no repeated sentence; a refused auto-copy says nothing). Thumbnails: up to 16 waiting per person (a folder of pictures asks for many at once), one retry in the page.
- **Thumbnails and share links, server side** (decisions 31, 32; branch `files-server`): `/api/files/thumb`, `/api/files/links` (make, list, take back), the public page `/s/<token>` and its bytes; `004_links.sql` (with the file's size and time); a link ends when the app removes or replaces its path (`LinkEnder` in `LocalFiles`) or the file differs from the one it was made for; the thumb cache is swept at start and daily (`ThumbSweeper`); `LinksTests`. No screen in the explorer or viewer yet (other builders). Not verified in a browser (see below).
- Synced to base 2.0.0-dev.62 (top bar frame, decision 25; admin tags and the pill save of the settings; no stopgap left in `app.css`); the start app's example feature is gone.
- **The explorer in the Windows 11 look** (decision 24, 2026-12-09, owner approved the mockups): tabs, command bar, address row, navigation pane, details view, details pane, status bar and the start page (drives with free space, favourites, recent files); phone with top bar, tabs sheet, selection cards, pill and bottom sheet. New: `003_recent.sql`, `StartServices.cs` (`ReadUsage`, `ReadRecent`, `NoteOpened`), the doors `/api/files/start` and `/api/files/opened`, `IHostFiles.UsageAsync` (optional, default none).
- **The script explorer** (decision 16, 2026-12-08): `/files` is a desktop-style explorer (tree with pins, address bar, table or tiles, menu, keys, drag and drop, upload, viewer `/files/view`, text editor `/files/edit`); the server-written pages stay as the first state without script. JSON doors `ExplorerDoors` over the same services; `SaveText` (new, step-up, history `save`); pins `002_pins.sql`. Left out: Word, Excel and PDF libraries (pending the owner's card), syntax colours (decision 17).
- The file explorer carried over from JulOS (its step 8): the app's own places (decision 15: My files per person and Shared, both writable), download, preview, upload (raw door and form), make folder, rename, copy, move, delete as jobs, text and image view, history (`files_audit`, `001_files.sql`), settings (`files.write`, `files.max_mb`, `files.preview_mb`), step-up on every change, one-time ticket for root reads. Namespace `Files.Explorer`, code in `Data|Logic|Service|Integrations|Pages/Explorer/`.
- `/` redirects to `/files` (decision 12); the shared folder is made at the start (decision 11); accent `#141518`.
- Own storage writable (decision 15): `LocalFiles`/`LocalRoots`, writes in `FileBrowser`, `LocalPlacesTests` (two people, escapes, temp name).
- **Viewer previews** (decision 23, 2026-12-09): PDF, Word (.docx), Excel (.xlsx) and .csv in the viewer with the old JulOS libraries vendored in `src/Files/Vendor/` (`ViewPage.js`, `ViewOffice.js`); Word needs `StyleNonce` on the viewer page.
- Tests: 95 (the start page test is new; `VendorTests`) (`ExplorerDoorsTests`, `ExplorerScriptTests` are new) green against a throwaway PostgreSQL; `check-app.sh --head` clean.

## Next step

Machines through JulOS. `IHostFiles` is the seam (`NoHostFiles` is registered until something else is); an implementation must list the places of a person and open one (SSH logon, strict host key, a password typed per attempt, root places), see decision 7. Open questions for the owner: where the connections to machines are kept (a vault in JulOS, so Files holds no secrets), how Files learns the list of hosts, and whether an agent path replaces SSH. Also open: a quota per person for the own places, and what happens to `people/<id>` when a person is deleted.

## How to start and test

- Run without Docker: a PostgreSQL, then `BASE_DB="Host=...;Database=...;Username=...;Password=..." BASE_DATA=/some/dir dotnet run --project src/Files` (the setup code is in the log).
- Tests: `BASE_TEST_DB="Host=localhost;Port=5433;Username=postgres;Database=files_test" dotnet test --project tests/Files.Tests`.
- Before a push: `base/tools/check.sh` (needs Docker for the walkthrough).
- Publish: not done; release and push are the orchestrator's with the owner's yes.

## Not verified

- Thumbnails and share links (decisions 31, 32) are tested over HTTP only (`LinksTests`); the public page `/s/<token>` was not looked at in a browser (375 px and wide, light and dark, without script), and machine places are not shared on purpose.

- The top bar and the settings areas (decision 25) were driven in headless Chromium on 2026-12-10 at 1440 (light) and 375 px (dark), no console errors; not checked: a real device, a non-admin person's settings, the viewer and editor pages with the top bar, the walkthrough (`base/tools/check.sh`, needs Docker). Base gaps: the foot place "Einstellungen" stands inside the group System of the wide settings menu (the base puts own areas before the foot place); the list of areas on a phone has no group titles; the first settings entry on a wide screen is an empty "choose an area" page.

- The Windows 11 explorer (decision 24) was driven in headless Chromium on 2026-12-09 at 1440 and 375 px (light PC, dark phone) with made-up files: tabs (new, switch, close, middle click, reload), back and forward, up to Start, favourites, sort and view menus, new folder, rename, delete, upload, open and the recent list, the selection on the phone, the sheet, the no-script page; pictures in `design/bilder/files-win11-built/`. Not checked: a real device, dark mode of the PC, Firefox and Safari, the used size of an own place (left out), a machine drive (only `FakeHostFiles`), drag and drop onto a tab (not built), the tabs row inside the top bar (needs the base's frame option, E3), the phone without the base's bottom bar. The page still shows the base's app frame, so the phone has two top bars until E3 arrives.

- The office previews (decision 23) were driven in headless Chromium on 2026-12-09 with made-up files (3-page PDF, small .docx, two-sheet .xlsx, .csv) at 1440 and 375 px, no console or policy errors; not tried: big files (5000 rows, a PDF of hundreds of pages), password PDFs, images and tables inside a .docx, a hostile .docx, the .csv code pages, Firefox and Safari, a real device.

- The walkthrough ran on 2026-12-10 (`base/tools/check.sh`, on the dev machine): red with 15 faults. 13 were the base's and are fixed in base 2.0.0-dev.62 (decisions 461, 462: the empty wide pages, no heading without script on two base pages, the phone pill check in the top bar frame); the 2 of Files (`/files` on a phone jumped while the script took over, 0.078) are fixed too (measured 0 locally). Not run again in Docker since.
- Driven in headless Chromium against a throwaway instance on 2026-12-08: browse, selection, menu, keys, drag, upload, step-up round trip, viewer, editor, phone (375 px); not driven: the question before leaving an unsaved editor (`beforeunload` and `confirm`), a video, Firefox and Safari, a real touch screen (long press was simulated), the walkthrough pages for `/files/view` and `/files/edit` (they need files, the seed is SQL), dark mode of the desktop. `UploadPage.js` and `JobPage.js` were never run in a browser (as in JulOS).
- The two own places were not looked at in a browser at 375 px / wide, light and dark by the walkthrough; the walkthrough seed is SQL only, so no file is seeded there and the lists of the own places show the empty state.
- `O_NOFOLLOW` differs on arm64 (handled by the architecture, never run there); `renameat2` needs glibc 2.28.
- No real machine, no SFTP: the machine places are tested only with `FakeHostFiles`.
- Videos and sounds open in the browser's own player in a tab (the base has no inline tag for them).
