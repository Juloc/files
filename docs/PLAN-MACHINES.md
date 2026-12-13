# Plan: folders on other machines through JulOS

Status: proposal, waiting for the owner's choices (2026-12-13). Nothing is built yet. The seam is `IHostFiles` (decision 7); today `NoHostFiles` is registered and only the app's own places show.

## What JulOS offers today (asked the JulOS chief, 2026-12-13)

- **The list of machines:** the hosts door `GET /api/hosts/v1` (scope `hosts`): id, name, hostname, OS, and whether an agent is online. No secrets.
- **The agent door:** `POST /api/agent/v1/hosts/{id}/request` (scope `agent`). JulOS forwards a request to the agent on the machine without reading it; the agent's own permission file decides what it allows. Body at most 256 KiB, timeout up to 120 s.
- **Files as root** on the system agent (`files-root`, agent 0.8.0 and later): `POST /v1/host/files/list|stat|read|create|write|rename|delete|rmdir|mkdir`. Read and write move in blocks of at most 48 KiB as Base64. Works only when the machine allows the word `files-root`.
- **The session agent** (role `desktop`, runs as the person) has no file browsing verbs yet.
- **No SSH in JulOS.** JulOS stores no machine passwords or keys. An app that wants its own connections keeps them in the JulOS vault (scope `vault`, per app and person, encrypted). The old Remote connections were moved into the vault (`conn.<id>`).
- Files gets the scopes through the base's connect flow (it exists in base 2.0.0).

## The variants

### A. Only through the JulOS agent (recommended)

Files asks the hosts door for the machines and the agent door for the files. Files holds no password and no key and needs no new package.

- Step 1: root places via `files-root` (exists today): list, look, download; then upload, rename, new folder, delete. Every change is confirmed, as in the old JulOS.
- Step 2: the session agent learns the same file verbs, but as the person in their home folder (no root). That is JulOS work: a request to the JulOS chief.
- Weak point: big files are slow. 48 KiB per round trip means about 21 000 trips for 1 GB. Fine for documents and photos, poor for videos and backups.

### B. Own SFTP connections, password and key in the JulOS vault

Files opens SSH/SFTP itself with an entry from the vault (like the old JulOS and Remote).

- Fast for big files, works on machines without an agent (a NAS, a router).
- Needs a new package (SSH.NET): only with the owner's yes (C-13). Files handles secrets in memory, the host key check, and a pool of sessions; more to test and to secure.

### C. Both: agent first, SFTP later for big files

Build A now; add B only when big files really hurt. Costs nothing now and keeps the way open.

## Further open points

- **Quota per person for "My files":** none for now and show the used size on the start page (recommended), or a fixed limit that the administrator sets.
- **When a person is deleted:** their folder goes to the recycle bin and is removed after 30 days (recommended), or it is deleted at once, or it is kept until the administrator removes it.

## Order of work after the choices

1. Connect Files to JulOS (scopes `hosts`, `agent`), a settings page "JulOS connection".
2. `JulosHostFiles : IHostFiles`: places from the hosts door, sessions over the agent door, problems mapped to the existing `PlaceProblem` codes.
3. Read first (list, look, download), checked against a test agent; then writing.
4. The request to the JulOS chief for the session agent's file verbs (variant A, step 2).
