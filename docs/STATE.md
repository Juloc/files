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

- **Pick and save for other apps built on branch `files-pick-save`, not merged** (22 Dec, decisions 74 to 77, the contract `handover/plaene/dateien-pick-vertrag.md`): scopes `files.pick` and `files.save`, the windows `/pick` and `/save` (framed only by the connected app's origin, popup fallback), tickets and slots (migration 008), the doors `POST /api/files/v1/pick/redeem` and `PUT /api/files/v1/save/{slot}`, history lines "given to"/"saved from"; security and logic tests in `tests/Files.Tests/Pick/`. Changes after the independent review are on `files-drive`: subject required, no file name in an address, framing with hub and platform, active person, accept by the bytes, the link at the app's own address. It needs the base's matching half (the name handshake, sending `sub`).
- **Pick and save not verified:** never run against the real consumer (the base's `FilePick` is built elsewhere), no real second site (the cookie-less frame and the popup path are read from the code and tested only as pages), no machine or NAS place picked or saved to, the wake and logon questions of a machine only link to Files.

- **Google Drive built on branch `files-drive`, not merged** (22 Dec, decisions 78, 79): connect and disconnect per person on `/drive/connect`, the read-only place `drive`, `/pick?source=drive` (decisions 80 and 81 after the independent review); tests in `tests/Files.Tests/Drive/` against a made-up Drive behind a fake HTTP handler.
- **Pick and save windows on base parts, branch `files-lift`** (22 Dec, decision 83): base 2.0.1-dev.69, `EmbeddedPage` and `FileLines`; `PickPage.css` is gone. One place is left: the link that opens a window keeping its opener (`PickPopupLink`, two `ui-guard` hits `btn` and `go`) until base has such a link.
- **"Shared with me" in Drive** (22 Dec, decision 82): the first folder of the place, tested against the made-up Drive (`DriveSharedTests`); never looked at in a browser, never against the real Google.

- **Start page as tiles, branch `files-look`, not merged** (22 Dec, decision 84, draft `look/plan-dateien` 1A): base's classes written by the explorer's script, `fx-drive`, `fx-fav` and `fx-rec` CSS gone. Looked at 375 and 1280 px, light and dark, only as the script with the base CSS and made-up answers in a static page (no free queue slot for the app); **not looked at in the running app**. Missing data the draft shows: the size of a sleeping NAS and when it was last awake, "Erreichbar"/"Aus" of a machine, the size of a recent file; no "Hochladen" pill on Start (upload needs a folder).
- **Colour and folder view after draft 2A, branch `files-look`, not merged** (22 Dec, decisions 85 to 87): looked at 375, 800 and 1280 px, light and dark, only as the script with the base CSS and made-up answers in a static page; **not looked at in the running app** (no touch, drag and drop, context menu by long press or the dialogs tried). Waits in base: entries of the side menu filled by a script, with levels (decision 87; then `AppFrame.Menu` with the side bar and the phone's bottom bar of places); a tile that can be chosen (the tiles and the compact list are still the explorer's own). Missing data the draft shows: who changed a file.
- **Touch, file view (draft 3C), heading and WQHD, branch `files-look`, not merged** (22 Dec, decisions 88 to 90): looked at 375, 1280 and 2560 x 1440, light and dark, in a static page with the real server markup of the two pages (dumped by a throwaway test), the real scripts and made-up answers; long press, swipes, clicks, Ctrl and Shift and the menus driven by browser input events in headless Chromium. **Not looked at in the running app, not on a real phone, not in Safari or Firefox**; a drop of a dragged row was not driven. Waits in base: a full-window black stage and the look of the viewer's stage and table, a tile grid under its own name, `max-height` for a video in `MediaPlayer`, a way for a script's page to set the pill's and the sheet's lines without writing base's markup itself.
- **Drive not verified:** never run against the real Google (no client, no account); only the "not set up" states were looked at (375 and 1440, light and dark), the connected list and the connect flow are tested as pages only, so whether the connect window closes itself after Google is open; never run against the base's `FilePick`.
- **The AI's tools, branch `files-ai`, not merged** (22 Dec, decisions 73, 92, 93): the 16 reads and the write tools of the plan's table, reaching only what the person released ("Für die KI freigeben"); tests in `ToolReadTests`, `ToolReleaseTests`, `ToolWriteTests`.
- **The rules of the AI's access, same branch** (22 Dec, decisions 95 to 110, base 2.0.1-dev.71): a machine path only where every part can be seen; approvals by version; jobs read the releases at every step; undo by fingerprint; settings always ask; on machines and the NAS the AI asks before every change unless the person switches "Without asking" on `/files/ai` (asked twins `*_on_machine`); own places checked on the opened handle; a release of an own folder belongs to that folder (migrations 012 to 014); the marks for outside and foreign text. Tests in `AiGuardTests`, `ToolApprovalTests`, `ToolJobTests`, `ToolUndoTests`, `ToolFilterTests`, `ToolAskTests`, `ToolMarkTests`.
- **Waits in base for `/files/ai`:** a table switch that does not grey a row that is off (here off means "asks first"), and a switch column of the explorer's look wide enough for its words (the page is a plain table meanwhile).
- **Not verified for the AI:** no real model or client and no hub connected (so how the hub shows a preview and hands the versions back is not tried); a root place, machines and the NAS only through test fakes (a machine that takes names in any case only as a made-up one), Drive only against the made-up one; a machine reached by the real SFTP engine through a tool never tried; a release made before migration 013 in My files or Shared has to be made again. `/files/ai` looked at in the running app at 375 and 1280 px (English; light, at 375 also dark); the menu line and the entry page's card at desktop width only; not on a phone's long press, in German, Safari or Firefox.

## Waiting

- **Phone ⋮ stopgap stays** (decision 63): base's ⋮ part works only for server-drawn pages; the base chief builds one for browser-built pages after v2.0.0, then Files switches and drops its own.
- **Open small faults:** pictures over 40 megapixels show their badge only after about two seconds; panes and view modes are kept per browser, not per account (base has no store for personal prefs yet).

## Next step

Stand 15 Dec, afternoon. **On `dev` now:** base 2.0.1-dev.27; the machines (SFTP, JulOS link, machine screens) with the review fixes A1-A4; a port typed after the address (`nas.local:2222`); the NAS wake question (decision 71); only two critical steps under base's new AUTH-15 (create a link, remove a machine; decision 72): every other change runs at once, and those two are server pages whose dialog is the press. The full build and tests are green on GitHub.

**Looked at in a browser (15 Dec, local, throwaway SSH server):** add a machine (also with a port), the logon dialog (wrong and right password), the changed-key warning (phone, dark), drives with space (wide and phone), opening a machine, removing it; the link page (create, address shown once, copy button); no doubled Upload after the base sync. **Not looked at:** the wake page and the WakeAsk progress (it needs a connected NAS app); nothing tried against a real JulOS or NAS.

In this order:
1. **NAS wake against the real NAS app:** connect Files to the NAS app on `/settings/connect` ("Another app", scopes nas.status and nas.wake), then open a NAS folder while it sleeps; look at the question and the progress at 375 and 1440.
2. **Review A6 to A8** (server pages, explorer script, viewer scripts), never done.
3. **Small faults seen on 15 Dec:** the link and remove-machine steps now leave the explorer for their own page (works, but a dialog over the explorer would be nicer: needs base's form token in the script, ask the base chief); a new link's address is not kept by the script, so "Copy" in the links list works only for older links; on the phone the list of a machine opens a little scrolled; the start cards have no name for a screen reader.
4. Pictures over 40 MP: switch `ThumbCache` to base's `PictureLimits.MaxFor` (in base now).

Also open: keep or delete a deleted person's folder (decision 66, waits for base's hook); A5 (links, thumbs) waits for the base parts that replace them. `files-mockups-machines` holds the machine pictures.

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
