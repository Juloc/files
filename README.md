# Files

Files is a small self-hosted file explorer: browse, search, upload, download and preview your files in the browser, on your phone or at your desk. It runs on your own server, and your machines will join it later.

## What it does

- **Browse.** Open folders, see sizes and dates, search your files and the shared folder by name.
- **Download and preview.** Look at images, read text files, open a PDF, a video or a sound in a tab of your browser, or download any file.
- **Upload and tidy up.** Upload files of any size, make folders, rename, copy, move and delete. Every change asks you to confirm that it is you. In **My files** and **Shared** you can change things at once; on a machine, changes are off until an administrator switches on "Write files".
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
