<p align="center"><img src="docs/pictures/head.webp" alt="Files: all your files, wherever they are, in one window"></p>

<p align="center">
  <a href="https://github.com/Juloc/files/releases"><img src="https://img.shields.io/github/v/release/Juloc/files?include_prereleases&display_name=release&label=release&color=b07c14" alt="Newest release"></a>
  <img src="https://img.shields.io/badge/.NET-10-512bd4?logo=dotnet&logoColor=white" alt=".NET 10">
  <img src="https://img.shields.io/badge/PostgreSQL-18-4169e1?logo=postgresql&logoColor=white" alt="PostgreSQL 18">
  <img src="https://img.shields.io/badge/Docker-ready-2496ed?logo=docker&logoColor=white" alt="Runs in Docker">
  <a href="https://github.com/Juloc/JulOS"><img src="https://img.shields.io/badge/part_of-JulOS-8b6fe0" alt="Part of JulOS"></a>
</p>

<p align="center">
  <a href="#install-it">Install</a> ·
  <a href="https://github.com/Juloc/files/releases">What is new</a> ·
  <a href="https://github.com/Juloc/JulOS">JulOS</a> ·
  <a href="https://github.com/Juloc/files/issues">Something is wrong?</a>
</p>

## It feels like the explorer you know

Folders on the left, drag and drop, right click, and back really goes back.

![The list of files with the right-click menu open](docs/pictures/explorer.webp)

## Your server, your NAS, your computers and Google Drive, side by side

Copy between them as if they were one disk. Google Drive is only read.

![The places: own files, shared files, the NAS and two computers](docs/pictures/places.webp)

## Open it right there

Photos, PDFs, Word files, spreadsheets, music and films, without downloading them first.

![A photo open in the viewer](docs/pictures/viewer.webp)

## Deleted the wrong thing?

It waits in the bin for 30 days.

<img src="docs/pictures/bin-phone.webp" width="49%" alt="The recycle bin on a phone"> <img src="docs/pictures/bin-phone-dark.webp" width="49%" alt="The recycle bin on a phone in the dark">

## Send a link, not a file

It ends by itself after a day, a week or a month.

![Making a link that ends after seven days](docs/pictures/share.webp)

## At home in JulOS

<a href="https://github.com/Juloc/JulOS"><img src="docs/pictures/julos.webp" alt="Part of JulOS: your own desk in the browser, one sign-in for all your apps"></a>

Files opens in a window on your JulOS desk, next to your mail, your calendar and everything else. You sign in once. It also runs fine on its own.

## Install it

Open the store in [JulOS](https://github.com/Juloc/JulOS), choose Files and press Install.

Without JulOS, all you need is Docker and one file:

```bash
curl -O https://raw.githubusercontent.com/Juloc/files/main/docker-compose.yml
docker compose up -d
docker compose logs app
```

Open `http://localhost:8080` and type in the setup code from the last command.

To update, run `docker compose pull` and then `docker compose up -d` again.

A reverse proxy, your own folders and backups: [docs/INSTALL.md](docs/INSTALL.md).
