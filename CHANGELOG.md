# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## Unreleased

- Long windows scroll on a phone, a loading bar in the JulOS window, right click wherever there is a menu, no letter behind app pictures
- A page for people on GitHub, with pictures; installs from one file
- The icon of the app is the family's picture everywhere, and the bar over its window has the page's colour (base 2.0.1-dev.192)
- Whoever loses access loses it here at once: devices, keys, links and what runs in the background
- A person whose access ends loses their share links, open choices for other apps and running copies at once

- A computer that asks to be connected as a drive: type the number it shows before "Allow", also when it is in your own network

- Several accounts on one computer: switch between them from the desk; every app shows only the person at the desk
- A page no longer fails now and then right after somebody clicked on; the newest shared parts
- A turned phone keeps the phone view, ways out of an app stay inside the desk, an open page notices a new version
- Language, light or dark, colour, density and time zone come from JulOS; each may still be set here
- Language, light or dark, colour, density and time zone come from JulOS; each may still be set here
- New framework: calmer pages; in JulOS on a phone a reload brings back this page
- Connect a computer with one tap: start the command there, open the link on your phone and allow it.
- Folders are real pages: the address names the folder, back and forward work, a tree at the side; upload, copy and move are windows; copy, cut and paste with Ctrl+C, X and V
- **Copy, cut and paste:** Ctrl+C, Ctrl+X and Ctrl+V, or "Copy" and "Cut" in a row's menu and in the selection bar, then "Paste" in any folder, on another machine or in another tab. A name that exists is asked about first.
- Use as a drive: connect a Linux computer, open your files in its file manager and send files with a right click
- **Connect a computer with one tap:** start the command on the computer, open its link on your phone, compare the number, press "Allow". No key is typed or shown any more; the way with a key is under "Connect another way". The computer says whose files it is connected to, and an old command with a key needs `--key` at its end. When the request does not come from your own network you type the number instead of comparing it, and a computer you connect again can take the place of its old entry.
- Base 2.0.1-dev.160.
- **Use as a drive** (settings): connect a Linux computer with one command. Your files stand in its file manager as a drive, and "Send to Files" in the right-click menu sends files into your folder "Inbox" with a notification. Every computer can be disconnected, and a new one is told in a notification. The two folders of the drive are named in your language. What is deleted or replaced over the drive goes to the recycle bin (docs/DRIVE.md). Windows is not set up yet.
- A part of the server's disk always stays free (5 GB or 5 percent, a setting): an upload or copy that would reach into it says so.
- Moving between "My files" and "Shared" keeps a copy of what was moved in the recycle bin, and leaves a file that changed during the move where it was.
- The history keeps deletions, moves and replacements even when many new files are uploaded.

## 0.2.0-dev.15 (pre-release)

- Pictures, previews and downloads also load when Files is open in a window of the desk.

## 0.2.0-dev.14 (pre-release)

- Pages no longer move while they load on a slow connection, and no page goes through a service worker any more; notifications stay.

## 0.2.0-dev.13 (pre-release)

- The app keeps its bar of places inside JulOS on a phone; wide windows on a computer.

## 0.2.0-dev.12 (pre-release)

- The newest shared base (2.0.1-dev.135): when JulOS refuses a permission, the page says why instead of showing the same page again.

## 0.2.0-dev.11 (pre-release)

- **One arrow in the folder view on a computer:** the round arrow before the heading (in a window of a desk: in its title bar) leads one folder up when you have gone in, else to where you came from. The arrows of the path row are gone there; the phone keeps its own.
- Base 2.0.1-dev.124.

## 0.2.0-dev.10 (pre-release)

- **Base 2.0.1-dev.119:** on a computer a round back arrow stands before the heading; a date can be typed; back leads to where you came from.
- **One arrow, not two:** the viewer and the editor no longer show a second back arrow on a computer. Escape in the viewer goes where Back goes.
- **A notice after saving:** renaming, a new folder or file, moving and pasting say that they are done.
- The end date of a shared link shows its year; the upload card no longer repeats its heading.

## 0.2.0-dev.9 (pre-release)

- **Google Drive is a page of the settings:** which accounts are connected, connect, disconnect. Before, it was a bare box in the middle of an empty page.
- After the connect the page says so and leads to the files; opened as a window it still closes itself.
- When Google Drive is still turned off in the Google project, the page says exactly that, with a key to the right page at Google and "Try again". What else is missing (a permission in JulOS, no Google client) is one sentence with one key.
- Connecting is one press, also in a window of the JulOS desk and in the installed app.
- Fixed: opened from the home screen of a phone the app showed the sign-in although the person was signed in (base 2.0.1-dev.112).

## 0.2.0-dev.8 (2026-12-24, pre-release)

- **Files may read and write on the NAS and on computers from the start;** "Read only" is chosen for each of them when you sign in there, and later in its menu. The switch "Write files" in the settings is gone; where it had been switched off, the computers added so far stay "Read only".
- The AI still asks before every change on the NAS and on computers.

## 0.2.0-dev.7 (2026-12-24, pre-release)

- **The NAS can be added with JulOS connected too:** "Add a machine" stands below the computers of JulOS.
- **A computer whose name is not found on the network** asks for its address when you sign in, once.
- **"Upload" on the start page:** the files go to My files, which open.

## 0.2.0-dev.6 (2026-12-23, pre-release)

- **One click in the store links everything:** the install block names the rights Files needs in JulOS (computers, vault, the Google client), so nobody has to connect it by hand.

## 0.2.0-dev.5 (2026-12-23, pre-release)

- **"Page 3 of 28" in long folders:** it stands in the pill, on a phone in the three dots, and jumps; 25, 50 or 100 per page.
- **The places stand in the menu at the left, as in every app;** the bar at the top of a computer is gone, and the settings open with their own menu. Tabs show once a second one is open.
- **New symbols** in every place (base).
- **Several Google accounts:** each connected Google Drive is a place of its own; "Connect another Google account" stands where the connection is managed.
- **Replacing loses nothing:** what a paste, a move or a rename replaces in your files or in Shared lies in the recycle bin, and the question says how many files it is. On the NAS and on computers it says that the old ones are gone for good.
- **A file keeps the menu:** beside an open file stand your places and the way back, on a phone the same bar at the bottom as in the folders.
- **No loose buttons:** the actions of the recycle bin and "Save" of the editor stand in the pill, on a phone in the bar.
- **"Choose all" works in big folders:** copying, deleting, downloading and restoring take up to 50,000 entries at once (they failed from 501 on).
- **The NAS stays usable while a copy runs;** before, it was "busy" until the copy was done.
- **The bin, the shared links and what the AI may see** look like the folders. Shift and a click on a box choose the range.
- **Fixed:** after logging on to a computer the start page no longer asks to log on for another minute; a long folder name has more than half of a phone's bar.

## 0.2.0-dev.4 (2026-12-23, pre-release)

- **A running copy, move or delete can be seen and stopped:** the note in the folder says how far it is and has "Cancel", also after a reload; on every other page the ring at your picture shows it.
- **Pasting onto a name that is there asks "Replace?"** instead of failing.
- **Calmer lists:** all rows look the same; the search field is round and has an x; a click on "Created" sorts.
- The app is called "Dateien" at the top of every page.
- **Phone:** notes no longer cover the bar at the bottom, the lines behind + are easy to hit, "Empty the recycle bin" stands in the menu at the top.
- Smaller faults: Ctrl+V works right after a click in the tree; names have room beside the details; the rows of a big folder no longer jump; the times in a ZIP are your local time; the bar of a place and its words say the same.
- The image carries the libraries of its own processor only, so it is much smaller than 0.2.0-dev.3.

## 0.2.0-dev.3 (2026-12-23, pre-release)

- **Phone:** a bar at the bottom with the places: Start, your files, Shared, the NAS and the recycle bin.
- **Download as ZIP:** a folder, or several files at once. On a computer a row shows Download, Rename and Delete directly.
- **Search below a folder** works on the NAS and your computers too; it stops after ten seconds and says so.
- **Created and changed, and by whom:** in your own files and in Shared the list shows both dates, in Shared with the name.
- **Deleting a person** asks what becomes of their files and their recycle bin: you alone get them, in your own files, or they are deleted for good.
- **Widgets for the JulOS desk:** the files you opened last, and how full the storage is.
- **Large photos** (JPEG up to 200 megapixels) have a preview picture, too.
- **The AI can read documents** in released folders: PDF (scans, too), Word, Excel and pictures with text.
- **A large copy, move or delete tells you when it is done or has failed,** also when you left the page.
- **Safer:** while a folder loads, Delete and the other keys do nothing; "Replace?" says when the old file is gone for good; an upload stays in the folder it began in.
- **Big folders show their first entries at once;** the rest follows by itself.
- **The same view everywhere:** view, order and panes belong to your account now, not to the browser.
- **The app has its new icon.** The settings save each change at once; there is no Save button.
- Base 2.0.1-dev.77: lists on a phone have no tray around their raised rows.

## 0.2.0-dev.2 (2026-12-23, pre-release)

- Base 2.0.1-dev.72: the new look; the sign-in and connect windows open with base's own link button; with JulOS's Google client, disconnecting in Files only forgets the account here, and the page says so.
- Start page: a real button to wake, connect or sign in; two places in a row on a phone, all tiles as high. File view: full screen by a button.
- **The colour of Files is the light yellow of its folder icon**, and the folder for everyone is called "Geteilt" in German.
- **A calmer folder view:** the list looks like the lists of the other apps, New, Upload and Share float at the bottom, and the details pane on the right comes only with its button. A click now opens a file or folder; tick its box to choose it.
- Tiles show their pictures and names again.
- **Touch:** holding a finger on a file, folder or place opens its menu; "Choose" there starts a selection. Ctrl and Shift choose as in Windows.
- **A new file view:** every file on a black stage, swipe to the next one, swipe up (or "Details") for its facts and share links; Share and Download sit at the bottom of a computer screen and in the bar of a phone. Closing leads back to the folder where you left it.
- **Large screens:** every page shows its name as a heading and uses the whole window; the places are narrower tiles, as many as fit in a row.
- **A calmer start page:** every place is a tile of the same size with its name, how full it is and one line. A sleeping NAS says so and a tap asks to wake it; Google Drive can be connected from its tile. Below stand the files you opened last and your favourites. The recycle bin and the shared links are in the menu ("⋮" on a phone).
- The pick and save windows other apps open are built from the shared parts of the app family now; they work as before.
- **Other apps can take files from Files and save into it:** an app connected to Files (settings, "Another app", rights `files.pick` and `files.save`) can open a small window of Files in which you choose files (never root places) or a folder and a name, and receives exactly those files, once, within ten minutes. Every hand-over appears in the history. You need an account that is connected with JulOS for this.
- **Google Drive in Files (read only):** connect your Google account once and your Drive stands beside your own folders; in the window other apps open you can choose files from it, too. What others share with you stands in its first folder, "Shared with me". Google documents, sheets and slides come as PDF. Files can never change anything in your Drive. You can see which account is connected and disconnect it at any time. An administrator has to set up Google on the settings page first (or JulOS provides it).
- **You decide what the AI may see:** nothing at first. In the menu of a place or folder choose "Release for the AI" (German "Für die KI freigeben"); it then reaches that folder and everything below, nothing else. "End AI release" takes it back, and the settings list every release.
- **Fixed:** PDF, Word and Excel files open again; one press makes one share link, not two; the bars of how full a place is show again; full screen makes a picture larger on a computer.
- **Replacing keeps the former file:** saving a text or uploading over a file in your own places puts the former one into the recycle bin.
- **Installing from the store:** the app trusts the proxy in front of it (`BASE_PROXY_TRUSTED: caddy`), as the sign-in through JulOS needs.
- **Phone:** the name of a folder or file has the room of the top bar; what does not fit is in the "⋮". The search field takes the whole bar.
- The text editor has a heading and asks once before it drops changes; the history shows each step once; Copy and Cut stand in the file view; the app is called "Dateien" in German everywhere.
- **Big folders:** a folder with tens of thousands of entries opens whole (up to 50,000) and stays quick: only the lines in sight are drawn, a folder is read once instead of twice, and leaving a slow folder does not hold up the next one.
- **Your yes holds for what you saw:** on machines and the NAS a copy, a move, a rename and a delete by the AI take only the entries as they were when you said yes. What came or changed since is left alone, and the job says how many. "Without asking" ends where a link leads out of the folder.
- **The AI can work with your released files:** read and search them, make folders and text files, rename, copy, move, pin, restore from the bin, and more, with your rights and never as root. What it changes you can undo with one press; saving a text keeps the former one in the recycle bin. Deleting, public links, removing a machine and overwriting a file on a machine ask you every time and show exactly what will happen. Google Drive is read only, and a sleeping NAS is never touched. Your yes holds for exactly the files you saw: if one was swapped or a folder got new content while the question was open, nothing happens. Ending a release also stops what the AI is just doing there, and what the AI moves does not stay released at its new place. A release in "My files" and "Geteilt" is for that very folder: delete it and make a new one of the same name outside Files, and the new one is not released. On machines and the NAS the AI asks you before every change; under Settings, "Released for the AI", you can switch "Without asking" on for a release there (deleting and replacing still ask).

## 0.2.0-dev.1 (2026-12-15, pre-release)

- **Machines:** open a NAS or another PC by SFTP from Files: with JulOS its machines appear by themselves, without JulOS add one by its address (another port after a colon, `nas.local:2222`). The first opening asks once for the user name and the password, "Remember the sign-in" keeps it. A machine that suddenly shows another identity is not opened without asking. Every drive shows its free space.
- **NAS asleep:** Files asks "Wake the NAS?" and opens the folder once it is up (needs the NAS app connected on the settings page).
- **Fewer questions:** changes run at once; only creating a share link and removing a machine ask "Really?" in place.
- Base 2.0.1-dev.27; fixes from the review of 13 Dec (connections, transfers, recycle bin, jobs).

## 0.1.1 (2026-12-13)

- Base 2.0.0-dev.74: the settings show each group once.
- **Phone:** the Bin and Shared links views no longer show their title twice (the bar names the view).
- **List view:** the entries no longer touch the left edge of the box.

## 0.1.0 (2026-12-13)

- **Panes and view modes like the Windows explorer:** the View menu has the modes Details, List and Tiles and the group Panes (navigation, details, preview; details and preview never together). Defaults: navigation on, no side pane, Details. The preview pane shows the chosen file large. On a phone, Properties opens a small dialog and Files' menus open as a sheet from below.
- **Nothing is lost by a slip** (user test of 12 December): deleting in My files or Shared asks nothing; the items go to a **recycle bin** at once and "Undo" (or Ctrl+Z) brings them back. The bin is a view of its own (restore, delete for good, empty it) and is emptied after 30 days. A machine keeps the question, because it has no bin.
- **Search finds files in every folder below**, and shows where each hit lives.
- **"Shared links"** lists all your live links, with copy and end.
- **The phone:** cut and paste across folders with a bar at the bottom, one "More" menu for what you selected, one ⋮ in the bar (the app's sort and view sit behind the sort icon), and the photo viewer has a black stage with Share, Info, Rename and Delete at the bottom. Deleting in the viewer goes to the next picture.
- **The wide screen:** one click selects and a double click opens, Back and Forward go folder by folder, the page fits the window, the details pane opens only when you ask for it below 1100 px, and there is one Share and one place to switch list and tiles.
- A file the viewer cannot show is downloaded instead of opening an empty page. Very large pictures show a badge instead of a broken tile.
- **Settings are one page**, personal first, then administration.
- Base 2.0.0-dev.72 (calm phone bar, phone shell, dialogs, settings in the app's menu).

## 0.1.0-dev.3 (2026-12-12, dev release)

- The store installs Files with its own database password, one volume and a read-only root (decision 33).

## 0.1.0-dev.2 (2026-12-12, dev release)

- **A calm explorer on the phone:** one bar (back, folder name, search, menu; the bell, settings and account are at the end of the menu), no second title, path row or "1 tab" chip, and selection circles only after a long press. Pictures show thumbnails (list and tiles), PDF, archives, text, Word, Excel, video and audio files a coloured badge. A + button (upload, new folder, new file). **Share** a file with your phone's share sheet, or make a link for others (1, 7 or 30 days). The start page has no counts or hint texts, and empty sections are not shown.
- **The viewer is calm on a phone** (decision 30): one bar with back, the file name, Share and a menu (download, open in a tab, notifications, settings, account); swipe left or right to go to the next or previous file of the folder; the picture fits the window on every width and the page no longer scrolls; **Share** sends the file to your phone's share sheet, or makes a link that works for 1, 7 or 30 days.
- Added (server, no screen yet): picture thumbnails by path (`/api/files/thumb`, cached on disk) and share links for one file that work without an account until they run out (1, 7 or 30 days; `/api/files/links`, the page `/s/<token>`; decisions 29 and 30). A link belongs to that file as it was: when the file is deleted, renamed, moved away, replaced or edited, the link stops working.
- Added: the image is published as `ghcr.io/juloc/files` on every version tag (dev tags too), and `store/install.json` lets the docker app's store install the app.
- Synced to base 2.0.0-dev.62: the base fixes the empty wide pages itself, so the stopgap in `app.css` is gone.
- The phone's top bar no longer jumps when the explorer opens on Start (the walkthrough measured 0.078; it knows the open tab before the first paint now).
- **Security:** synced to base 2.0.0-dev.54 and pinned `Microsoft.Bcl.Cryptography` 10.0.16 in `Directory.Packages.props` (10.0.2, brought in by the token library and Fido2, has a HIGH advisory, GHSA-jhxf-6qff-p2jg; base decision 443).
- Synced to base 2.0.0-dev.53 (decision 442): the base keeps the content beside the side menu itself, so the stopgap in `app.css` is gone; cards without a title get room above their first line.
- **Settings: tags and one save** (base 2.0.0-dev.52, decisions 440 and 441): areas only administrators see carry the tag "Admin"; Files and History have a one-line summary ("Limits and writing to machines", "Who changed what"); the save of the Files settings sits in the pill at the bottom (it still asks for the proof first and works without script). A stopgap in `app.css` keeps the content beside the side menu when a switch hint is long.

- **Top bar instead of side menu** (decision 25, base 2.0.0-dev.50): one bar with the tabs, the bell, the gear and you; no side menu, no bottom bar on the phone. The gear opens the settings with the areas Files, History and People (administrators). New icons for cut, sort and details.

- **The explorer looks and works like the Windows 11 explorer** (decision 24): tabs (Start and folders, remembered in your browser), a command bar (New, Upload, cut, copy, paste, rename, delete, Sort, View, Details), the address row with the filter, a navigation pane (Start, Favourites, Places, Computers), a details view with check boxes, a details pane (a preview of images, name, type, size, dates, place; a bottom sheet on a phone) and a status bar. The right-click menu has "Open in new tab" and "Add to favourites". **A start page** shows every place as a drive (free space of the storage, a bar that turns orange above 90 %), your favourites and the files you opened lately. On a phone: a top bar with the place, a "N tabs" chip, "N selected" with the size on top, selected rows as rounded cards and the actions in the pill at the bottom. New: migration `003_recent.sql`, the doors `/api/files/start` and `/api/files/opened`, and the optional `IHostFiles.UsageAsync` for machines.

- Synced to base 2.0.0-dev.40 (decision 432): the base's app check accepts `Vendor/` and leaves the vendored scripts out of the SEC-05 check.
- **The viewer shows PDF, Word, Excel and csv** like the old JulOS explorer (decision 23): a PDF is drawn page by page with zoom (pdf.js), a Word file (.docx) as pages (docx-preview), a spreadsheet (.xlsx) or .csv as a table with a tab per sheet (read-excel-file). The libraries are copied into `src/Files/Vendor/` and load only when such a file is opened. The viewer page declares `StyleNonce` for the Word view.
- Synced to base 2.0.0-dev.39 (decisions 430, 431): the history's state stays whole on the phone, and its columns use the base's widths (decision 22).
- Synced to base 2.0.0-dev.38 (decision 429): the history's Result column is a state column of the base, so the last stopgap in `app.css` is gone (decision 21).
- Synced to base 2.0.0-dev.37 (decision 428): the base shows the pill's bulk actions without script and wraps the pill, and fixed tags are 13em, so the pill stopgap in `app.css` is gone; only the history's widened Result column stays (see decision 20).
- Synced to base 2.0.0-dev.36 (decision 427): the base now carries the icon beside a name in a table link, fixed-width tags (11em) and the bulk actions inside the action pill without script, so the app's stopgaps for the icon and the tag (and the widened history columns) are gone; a small one for the no-script pill stays, see decision 19.
- Synced to base 2.0.0-dev.35 (the owner's UI rules): the settings swap the side menu and put "back" at its top, the explorer's list without script, the search results and the history are the base's `Table.Explorer` (34 px rows, zebra, no lines). `FilePaths` is now `ExplorerPaths` (the base has its own `FilePaths`); the app's texts that the base also has carry `#! override`; the two package versions of the base's thumbnails stand in `Directory.Packages.props`. The row-height stopgap in `app.css` is gone.

- **The explorer is a desktop-style explorer** (decisions 16 and 17): a folder tree with pinned folders, an address bar, a table (sortable, resizable columns) or tiles, a right-click menu, the keys you know (arrows, Enter, F2, Delete, Ctrl+C, X, V, A), drag and drop (move between folders, upload from your computer), upload with progress, and a layout for the phone with a pill for the selection. Images open in a viewer (zoom, fit, 1:1, previous and next); video, sound and PDF play in your browser; text files open in an editor (find, replace, undo, wrapping, a JSON check, saved over the file under a safe temporary name). Without script the pages work as before. New: `SaveText`, the pins (`002_pins.sql`) and the JSON doors the script uses.

- The app's own storage is writable (decision 15): **My files** (a folder of your own that nobody else can see or reach) and **Shared** (one folder for everyone who is signed in), upload, make folders, rename, copy, move and delete in both, copy and move between them, search in both. The explorer opens My files. The switch "Write files" now applies to machines only; every change still needs a fresh proof and stands in the history.
- The file explorer, carried over from JulOS (its step 8, decisions 1 to 10 in `docs/DECISIONS.md`): `/files` for every signed-in person: the shared folder (read only, hidden names stay hidden, no link leaves it) and, behind the seam `IHostFiles`, the places of machines (none yet); browse, search, download, upload (raw door with script, a form without), make folder, rename, copy, move and delete (a job with its page, cancel), the text of a file, images, `/files/history` and `/files/settings` (the administrator: the switch "Write files" off by default, the largest file and preview). Every change needs a fresh proof; a read on a root place needs a one-time ticket. Migration `001_files.sql`.
- `/` is the explorer; the shared folder `shared` in the data folder is made at the start. The example feature of the start app is gone.
- Colour: the owner's black (`#141518`).

## 0.1.0

- Made from base 2.0.0-dev.21 with `new-app.sh`.
