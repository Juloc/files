# Review A2: stored credentials and the JulOS link (2026-12-13, commit 9450683)

Read: `src/Files/Logic/Connections/*.cs`, `src/Files/Integrations/Julos/*.cs`, `src/Files/Data/Connections/ConnectionRecords.cs`, `src/Files/Service/Connections/*.cs`, migrations 006 and 007, `ReadPlaceUsage`/`UsageCache` in `src/Files/Service/Explorer/StartServices.cs`, decisions 64, 69, 70. From the SFTP engine only the three call sites of the seam (`SftpHostFiles.cs` 102, 159-186) and the registrations in `FilesHost.cs` 102-120 were looked at. Nothing was run (read-only review).

Result: 0 high, 1 medium, 6 low.

## What holds (checked, no finding)

- Row ownership: every statement in `ConnectionStore` and `SealedSecrets` carries `user_id = $1`; `AddForHostAsync` and the count check use the same person. No statement reads or writes another person's row.
- The sealed column: `SecretBox.Encrypt/Decrypt(…, id)` uses the row id as the AES-GCM associated data (`base/src/Base.Accounts/Logic/SecretBox.cs:55-80`); a wrong row or key gives null, not an exception. Read and write are limited to `host_id is null`.
- Engine paths keep "vault or sealed, never both": `SaveLogonAsync` branches on `meta.HostId`, `SecretAsync` on `row.HostId`.
- JulOS calls: the person header is `users.hub_sub` of the calling person (`JulosLink.cs:24`, only `state = 'active'`); HTTPS or loopback only (`TransportOk`); header values are printable ASCII; the vault key is checked by a pattern without a slash; redirects are off (`FilesHost.cs:113`, `AllowAutoRedirect = false`); 10 s limit; the answer is read up to a limit; JulOS's message is never passed on.
- No secret in a log, an exception text, the history or an answer: logs carry the failure kind or the exception type only; `ConnectionInput`, `ConnectionSecret` (both), `PlaceLogon`, `JulosAccess`, `VaultDocument` hide their text form; `ConnectionView` and the doors' answers hold no secret.
- Step-up `files.write` is on `AddMachine`, `RemoveMachine` (and the unused add/change/remove connection services).

## Findings

### A2-1 (medium, sure about the code; likely as a real state) With the right `hosts` but without `vault`, every JulOS machine works once and is then unreachable for good, and cannot be removed

- Files: `src/Files/Logic/Connections/VaultFileConnections.cs:72-80` (file lines of `SecretAsync`), `src/Files/Service/Connections/ConnectionServices.cs:208-213` (`RemoveMachine`), `src/Files/Integrations/Explorer/SftpHostFiles.cs:102`.
- State: the hub connection holds `hosts` but not `vault`. The connect page offers the app's extra rights as separate ticks (`base/src/Base.Web/Pages/ConnectAskPages.cs:54`: "are ticks of their own"), and `JulosCodes.NoRight` itself names the case "the person agreed to less, or the right was taken back".
- What happens: the mode is decided on `hosts` alone (`link.OpenAsync(user, JulosScopes.Hosts, ct)`), so the person is in JulOS mode. The first logon has no row, so no secret is asked and it works; `SaveLogonAsync` makes the row. From the second opening on `SftpHostFiles.cs:102` calls `SecretAsync` before anything else, also when the person typed a password:
  `var secret = meta.HasRow ? await connections.SecretAsync(userId, meta.RowId ?? meta.Id, ct) : null;`
  `SecretAsync` goes to `ReadConnectionSecret` → `ConnectionVault.GetAsync` → `link.OpenAsync(person, JulosScopes.Vault, ct)` → `julos_no_right`, and only two codes are let through:
  `if (read.Error!.Code is "files." + JulosCodes.VaultMissing or "files.connection_not_found") return null;`
  `throw new PlaceProblem("unreachable", "The saved secret of this connection could not be read.");`
  So the machine shows "unreachable" although it is reachable and the person could type the password.
- No way out for the person: `RemoveMachine` needs the vault too. `var refused = await vault.DeleteAsync(...)` gives `julos_no_right`, and `if (refused is not null && current.HostId is not null) { ...; return refused; }` keeps the row.
- The same block (typed password not accepted, "unreachable") holds for as long as the JulOS vault answers 401, 429, 5xx or times out; decision 64 states this ("any other failure is a generic unreachable"), so only the permanent no-right case is counted as the fault.

### A2-2 (low, sure) Rows of the other mode stay hidden, keep what was remembered, and a JulOS host's row cannot be removed once JulOS is gone

- Files: `src/Files/Logic/Connections/VaultFileConnections.cs:26-35` (`ListAsync`), `src/Files/Service/Connections/ConnectionServices.cs:204-213`.
- State a: a person added own machines with "remember" (sealed password in `secret_sealed`), then signs in through JulOS (`hub_sub` set, scope `hosts`). `ListAsync` in JulOS mode builds the list from the JulOS hosts only; rows with `host_id is null` are never listed again. The sealed passwords, logins and addresses stay in the database and no place in the list leads to removing them (the remove door needs the row id, which the page no longer gets).
- State b: a person has rows of JulOS hosts, then JulOS is disconnected. `return rows.Where(r => r.HostId is null).Select(Own).ToList();` hides them; `RemoveMachine` on such a row ends in `julos_not_connected` (the same `refused is not null && current.HostId is not null` branch), so the rows with login, address and host key can never be removed.
- In both states the hidden rows still count: `where (select count(*) from files_connections where user_id = $2) < $10` in `ConnectionStore.AddAsync`/`AddForHostAsync` counts all rows of the person, so a person with hidden rows reaches `too_many_items` (or, in JulOS mode, silently gets no row and no remembered logon) with fewer than 50 visible machines.

### A2-3 (low, likely) `JulosClient.SendAsync` throws on a connection that breaks while the body is read

- File: `src/Files/Integrations/Julos/JulosClient.cs:86-100`.
- The summary says "Never throws for the network", but only two exceptions are caught: `catch (OperationCanceledException) when (!ct.IsCancellationRequested)` and `catch (HttpRequestException)`. The call uses `HttpCompletionOption.ResponseHeadersRead` and then reads the stream itself in `ReadBoundedAsync` (`stream.ReadAsync(buffer, ct)`). A connection that ends after the headers ("response ended prematurely", reset) is raised from the stream as `IOException`/`HttpIOException`, which is not an `HttpRequestException`.
- Result: the exception leaves `ListHostsAsync`/`GetEntryAsync`/`PutEntryAsync`/`DeleteEntryAsync` instead of `DoorFailure.Unavailable`. `VaultFileConnections.HostsAsync` then does not fall back to the saved rows ("JulOS did not answer now: the machines the person already logged on to stay reachable"), and `SecretAsync` leaves with a raw exception instead of the `unreachable` problem.

### A2-4 (low, sure) The history gets the host name of a JulOS machine that has no name

- Files: `src/Files/Logic/Connections/VaultFileConnections.cs:41` and `:99-106`.
- Input: a JulOS host with an empty `name`. `var name = string.IsNullOrWhiteSpace(host.Name) ? host.Hostname! : host.Name.Trim();` makes the host name the name; `SaveLogonAsync` stores it (`AddForHostAsync(db, user, id, meta.Name, ...)`) and writes `audit.DoneAsync(user, made.Id, made.Name, ConnectionAudit.Add, null)` and later `audit.DoneAsync(user, rowId, meta.Name, ConnectionAudit.Change, null)`.
- Decision 64 and `ConnectionAudit` promise "never a secret or an address" in `files_audit`; here the address is written. It is the person's own history, so no leak to another person.

### A2-5 (low, sure) `AddMachine` and `RemoveMachine` have no rate limit

- File: `src/Files/Service/Connections/ConnectionServices.cs:160-218`.
- The other changing services count per person (`if (!access.Within(c.UserId, "write", 120)) return FileErrors.Of("rate_limited");` in `ChangeServices.cs:31,67`, `TrashServices.cs:54,106`); these two do not. Within one step-up proof, repeated `POST /api/files/machines` writes two history lines per call without a limit (`audit.StartedAsync` runs before the 50-row check, the failure `too_many_items` is written by `audit.DoneAsync`), and each `POST /api/files/machines/remove` of an existing row makes up to four calls to the JulOS vault.
- Not checked: whether a base-wide limit on posts sits in front of the doors.

### A2-6 (low, sure) Dead code: five services and one method have no caller in the app

- `ListConnections`, `ListJulosHosts`, `AddConnection`, `ChangeConnection`, `RemoveConnection` (`src/Files/Service/Connections/ConnectionServices.cs:13-143`), `ChangeConnectionInput` and the secret fields and `Parse` of `ConnectionInput` (`src/Files/Data/Connections/ConnectionRecords.cs`), `ConnectionStore.ChangeAsync`, and `SealedSecrets.ClearAsync` (`SealedSecrets.cs:25`). A grep over `src/Files` finds them only in their own files; `MachineDoors` maps only `ReadMachineMode`, `AddMachine`, `RemoveMachine`. Only tests use them.
- They no longer fit decision 69 and would be wrong if a door were added: `ChangeConnection` passes `c.In.Data.HostId` (any id, not checked against the person's JulOS hosts) to `ChangeAsync`, which sets `host_id = $4` and leaves `secret_sealed` in place, so a row could hold a sealed password and be a JulOS host's row ("never both" broken); `RemoveConnection` returns the vault's refusal for every row, so without JulOS an own machine could not be removed; `AddConnection` leaves the vault entry behind when the request is cancelled between the vault write and the insert (only `NpgsqlException or InvalidOperationException` lead to the take-back).
- Duplicated logic: `RemoveConnection` and `RemoveMachine` are the same steps (find, started, vault delete, row delete, done); `AddConnection` and `AddMachine` share the add-and-audit skeleton.

### A2-7 (low, sure) Comments that state "no secret in Files" are wrong since migration 007 (C-11)

- `src/Files/Logic/Connections/ConnectionStore.cs:7`: "No statement touches a secret; there is no column for one." There is one (`secret_sealed`, migration 007).
- `src/Files/Logic/Connections/ConnectionVault.cs:10`: "Files keeps no secret anywhere else."
- `src/Files/Migrations/006_connections.sql:1-2`: "the password or the private key is NEVER here ... so a copy of this table opens no machine" (a copy plus the key file does, for own machines).
- `src/Files/Data/Connections/ConnectionRecords.cs:9` and `:84`: "Both go to the JulOS vault and nowhere else", "no secret, ever (it is in the vault)".
- `ReadConnectionSecret.cs:8`: "The one way to the password or key of a connection"; `SealedSecrets.ReadAsync` is a second way since decision 69.
