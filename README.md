# Files

Files is a small self-hosted file explorer: browse, search, upload, share and preview your files in the browser, on your phone or at your desk.

![Files on a wide screen: folder tree, photos as tiles](docs/screens/explorer-wide.jpg)

## What it does

- **Feels like the explorer you know.** Your places at the side, a clickable path, a table with name, date and size (or a list or tiles with previews), the details of a file and a right-click menu. Drag files onto a folder to move them, or drop files from your computer to upload them.
- **Behaves like a web page.** Every folder has its own address: Back, reload, bookmarks and a new browser tab work as you expect.
- **Made for the phone too.** Two lines per file, the places in a bar at the bottom, and the folder's actions at the top.
- **Nothing is lost by a slip.** Deleting asks nothing: the files go to the recycle bin at once, and "Undo" brings them back. The bin keeps them for 30 days.
- **Look at your files.** Photos open in a full-screen viewer (zoom, swipe to the next one). PDFs, Word files and spreadsheets open in the viewer too; videos and sounds play in the browser; text files open in an editor. Anything else downloads.
- **Find things fast.** The search looks through the folder and every folder below it and shows where each hit lives.
- **Share with a link.** Make a link for a file that works for 1, 7 or 30 days, and see and end all your links in one place.
- **Private by design.** People sign in with a password and an authenticator app. Everybody has their own "My files" that nobody else sees, plus one "Shared" folder for everyone.

![Files on a phone: the photo viewer in dark mode](docs/screens/phone-viewer-dark.jpg)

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

**Backup:** everything worth keeping is in two volumes, `db` (the database and the history) and `data` (the server's key file, everybody's files, the shared folder and the recycle bin). Back up both.

## More

- Working on Files: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md), the state: [docs/STATE.md](docs/STATE.md), the decisions: [docs/DECISIONS.md](docs/DECISIONS.md)
- What changed in each version: [CHANGELOG.md](CHANGELOG.md)
- The rules of the app family: [base/RULES.md](base/RULES.md)
