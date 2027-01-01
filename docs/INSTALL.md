# Running Files

At the first start the setup asks for the setup code from the log, then creates the first account (password, authenticator app, recovery codes). The settings live in the app.

**My files** is a folder of your own, only you see it; **Shared** is one folder for everyone who is signed in. Both live in the data volume (`/data/people/<id>` and `/data/shared` in the container), so you need nothing else to start: sign in and upload. You can also put files into Shared from the server with `docker compose cp ./photos app:/data/shared/`, or mount a folder of your server over it.

For anything but this machine, put a reverse proxy with HTTPS in front and set its address in the app (Settings, Installation, trusted proxies).

**If nobody can sign in:** create an empty file `emergency` in the data folder and restart the app, `docker compose exec app touch /data/emergency && docker compose restart app`. Read the emergency code in the log (`docker compose logs app`), open `/emergency` within 30 minutes and make a new administrator. The file is deleted at the start and the code works once.

**Backup:** everything worth keeping is in two volumes, `db` (the database and the history) and `data` (the server's key file, everybody's files, the shared folder and the recycle bin). Back up both.
