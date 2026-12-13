# Plan: folders on other machines through JulOS

Status: the owner chose on 2026-12-13 (decisions 64 to 66): variant B right away, own SFTP with secrets in the JulOS vault ("Gleich eigenes SFTP"); no quota for now; keep or delete a deleted person's folder. SSH.NET waits for the owner's own yes in the Files chat (C-04). Steps 1 and 2 are built on the server side (13 Dec, no screen yet); step 3 is built too (the SFTP engine, decision 68). The seam is `IHostFiles` (decision 7), implemented by `SftpHostFiles`. Decisions 69 and 70 (machines with and without JulOS, trust on first use) are built on the server side too (13 Dec, branch `files-machines-s1`): the two modes, the logon with user name and password, remembering in the vault or sealed in Files, host keys on first use, add and remove a machine, the usage door. The screens are built too (branch `files-machines-u1`, status: screens built: the logon card and dialog, the warning for a changed key, machine drives with `Sub` and used space, "Rechner hinzufügen" without JulOS). Still to do: `review-light`, and a walk through with a real JulOS.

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

## Order of work (variant B, chosen)

1. **Built (server side):** Connect Files to JulOS with the base's connect flow (rights `hosts`, `vault`): a settings card "JulOS connection". The rights are asked for (`HubScopes`); the card is not built (the base's connect page already offers the two rights).
2. **Built (server side, no screen):** Connections: a person picks a machine from the hosts door (or types an address for a NAS), a login, and a password or key; the secret goes into the vault entry `files.conn.<id>`, Files stores only the id, name, address, port, login and the host key fingerprint.
3. **Built (decision 68), the vault side is built:** `SftpHostFiles : IHostFiles` with SSH.NET: strict host key check (decision 7), a password typed for one attempt when the vault has none, the pool (60 s idle, four per person), the `PlaceProblem` codes; the vault side of the seam `IFileConnections` is built (`VaultFileConnections`, registered in the app, so `IHostFiles` is `SftpHostFiles`); `review-light` is still to do.
4. Read first (list, look, download), tested against a throwaway SSH server in a probe container; then writing; then `review-light`.
5. Separately: used space of the own places on the start page (decision 65); the keep-or-delete list for folders of deleted persons (decision 66).

## Coming: "NAS aufwecken?" (with the NAS app)

The NAS app's first release waits for this (the owner's wish, told by the NAS chief on 2026-12-13). When a place lies on the NAS and the NAS app says it is asleep, Files shows a blocking dialog with "NAS aufwecken", live progress until the share is ready, and keeps a lease while the folder is open. Door `/api/nas/v1` (rights `nas.status`, `nas.wake`): `GET /status`, `POST /leases`, `POST /leases/{id}/renew` every 5 minutes, `DELETE /leases/{id}`. Built after the NAS chief sends the final door and the dialog part (base or stopgap); the dialog needs the owner's look first.
