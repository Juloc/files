# State of Files

## Now (23 Dec 2026)

**0.2.0-dev.8 on base 2.0.1-dev.86.** What came before, branch by branch, is in [history/STATE-until-0.2.0-dev.3.md](history/STATE-until-0.2.0-dev.3.md); why things are as they are in [DECISIONS.md](DECISIONS.md). The last release is 0.1.1.

What the app holds: My files and Shared, machines and the NAS by SFTP (with JulOS its machines come by themselves), several Google Drives read only, each a place of its own; start page, folder view, file view and editor after the owner's drafts, phone and wide; recycle bin, share links, ZIP download, search below folders, big folders (first entries at once, "page x of y"), who made and changed a file; the windows with which other apps pick and save files; the AI's tools in released folders, documents and scans included; two widgets; notices for long jobs and for the files of a deleted person.

**Tried by hand in a local copy (23 Dec, 375 and 1440 px, headless Chromium, throwaway SSH server, slow lines made up):** all of the above except what stands under "Not verified". **Tried with a throwaway JulOS (1.0.1-dev.36) and another app, 23 Dec:** one sign-in for all three, the machines from JulOS, the logon in its vault, Files as a window of the desk small and maximised, "Choose a file" and "Save in Files" to the byte, two accounts of a stand-in for Google. **Tried as an installation:** 0.2.0-dev.2 from the store's block behind a Caddy with a fresh sign-in through a JulOS (1.0.1-dev.34).

## Next step

1. The second look at the running app (23 Dec) found one heavy fault and several small ones; the heavy one and most of the small ones are fixed (decision 126). Open and small: the AI cannot search on machines, the history does not mark the steps of the AI, the start page leaves a very wide screen mostly empty.
2. The owner's yes for the installation; then Google Drive with the real Google, and each app connected to Files (`files.pick`, `files.save`).

## Waits in base

- Thumbnails by path (then `ThumbCache` goes), a frame with places at the bottom of a phone (the explorer writes base's bar itself).
- `Base.Ocr` finds its models only when the app starts in its own folder (the image does).

## Later (the owner knows)

Copies out of Google Drive (50 GB, going on after an interruption), a search index over all places and in the content, upload links, links with a password, sharing with one person, unpacking a ZIP, uploading a whole folder, labels, duplicates.

## Not verified

- The real Google, the real NAS with its app asleep, a Windows or Mac machine; a real phone, Safari and Firefox; the widgets inside JulOS; a real AI client through the hub.
- Writing over a slow line is bound by the delay: 38 MB took about four minutes at 150 ms and 1 MB/s. A line inside the house was not measured.

## How to start and test

- Run without Docker: a PostgreSQL, then `BASE_DB="Host=...;Database=...;Username=...;Password=..." BASE_DATA=/some/dir dotnet run --project src/Files` (the setup code is in the log). For scans start the built app in its own folder.
- Tests: `BASE_TEST_DB="Host=localhost;Port=5433;Username=postgres;Database=files_test" dotnet test --project tests/Files.Tests`; without the variable most are skipped.
- The full check runs on GitHub: `base/tools/check-gh.sh`. A dev tag must equal the version in `Directory.Build.props`; the image is built there, too.
- Release: the `release` skill, only after the owner's yes (C-04).
