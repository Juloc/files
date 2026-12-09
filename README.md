# Files

Files is a small self-hosted file explorer: browse, search, upload, download and preview your files in the browser, on your phone or at your desk. It runs on your own server, and your machines will join it later.

## What it does

- **Browse like a desktop.** A folder tree on the left (pin the folders you use), clickable path, a table you can sort and resize or tiles, hidden files on request, a filter for the folder, and a right-click menu. Select with the mouse or the keys (Ctrl and Shift, Ctrl+A), rename with F2, delete with Delete, copy and paste with Ctrl+C and Ctrl+V, and drag files onto a folder to move them. On a phone the list has two lines per file and a bar at the bottom for what you selected.
- **Look at things and edit text.** Images open in a viewer (zoom, fit, 1:1, previous and next). PDFs, Word files (.docx), spreadsheets (.xlsx, .csv) open in the viewer too (PDF with zoom and page by page, sheets with a tab each); videos and sounds play in your browser. Text files open in an editor with find and replace, undo, line wrapping and a check for JSON. Word and Excel files can be downloaded (a viewer is planned).
- **Upload and tidy up.** Upload files of any size (drop them on the folder, with progress), make folders, rename, copy, move and delete. Every change asks you to confirm that it is you. In **My files** and **Shared** you can change things at once; on a machine, changes are off until an administrator switches on "Write files".
- **Long jobs run in the background.** Copying or moving many files shows its progress on a page of its own, and you can cancel it.
- **A history of your own.** Every change you made and every file you read from a machine as administrator is listed, so you can see what happened.
- **Private by design.** People sign in with a password and an authenticator app; nobody sees another person's history; no file leaves the folder it is shown in.
- **Use it like an app.** Install it on the home screen of your phone; it follows your light or dark setting and speaks German and English.

## Install

You need Docker with Compose. In the folder of this repository:

```bash
docker compose up -d --build
```

```bash
docker compose logs app
```

Open `http://localhost:8080`. At the first start the setup asks for the setup code from the log, then creates the first account
(password, authenticator app, recovery codes). The settings live in the app.

**My files** is a folder of your own, only you see it; **Shared** is one folder for everyone who is signed in. Both live in the data volume (`/data/people/<id>` and `/data/shared` in the container), so you need nothing else to start: sign in and upload. You can also put files into Shared from the server with `docker compose cp ./photos app:/data/shared/`, or mount a folder of your server over it.

For anything but this machine, put a reverse proxy with HTTPS in front and set its address in the app (Settings, Installation, trusted proxies).

**If nobody can sign in:** create an empty file `emergency` in the data folder and restart the app, `docker compose exec app touch /data/emergency && docker compose restart app`. Read the emergency code in the log (`docker compose logs app`), open `/emergency` within 30 minutes and make a new administrator. The file is deleted at the start and the code works once.

**Update:** get the new version of the repository and run `docker compose up -d --build` again; the database is brought up to date at the start.

**Backup:** everything worth keeping is in two volumes, `db` (the database and the history) and `data` (the server's key file and the shared folder). Back up both.

## More

- Working on Files: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md), the state: [docs/STATE.md](docs/STATE.md), the decisions: [docs/DECISIONS.md](docs/DECISIONS.md)
- What changed in each version: [CHANGELOG.md](CHANGELOG.md)
- The rules of the app family: [base/RULES.md](base/RULES.md)
