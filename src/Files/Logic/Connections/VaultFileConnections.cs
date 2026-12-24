using System.Collections.Concurrent;
using Files.Explorer;
using Files.Julos;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Files.Connections;

/// <summary>
/// The machines of a person behind the seam <see cref="IFileConnections"/> (decisions 64, 67, 69). Machines a person added by hand (rows without a host id) are listed in every mode (decision 137: a NAS has no agent, so JulOS does not list it). The mode is decided PER PERSON on every list: when <see cref="IJulosLink.OpenAsync"/> opens the scope <c>hosts</c> for them, JulOS mode: their machines are the JulOS
/// hosts that have a host name (place id <c>h-&lt;hostGuidN&gt;</c>), each with the person's row for that host when one exists (login, host key, the secret in the JulOS vault); without JulOS, standalone: their own rows that have no host id (place id = the row id), each
/// with its password sealed in Files' own column. A row of another person is never listed, read or changed (DATA-01). The first successful logon at a JulOS host makes its row. The engine never gets a secret it did not ask for; nothing here logs one.
/// A missing secret is null (the engine asks the person); any other failure to read one is a generic <c>unreachable</c>.
/// </summary>
public sealed class VaultFileConnections(NpgsqlDataSource db, ReadConnectionSecret reader, IJulosLink link, IJulosDoors doors, ConnectionVault vault, SealedSecrets sealedSecrets, ConnectionAudit audit, ILogger<VaultFileConnections> log, TimeProvider? time = null) : IFileConnections
{
    /// <summary>How long the list of JulOS hosts of a person is kept: the engine asks the list on every opening, JulOS is asked at most this often.</summary>
    public static readonly TimeSpan HostsKept = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<Guid, (DateTimeOffset At, IReadOnlyList<HostRow> Hosts)> _hosts = new();

    private DateTimeOffset Now => (time ?? TimeProvider.System).GetUtcNow();

    public async Task<IReadOnlyList<ConnectionMeta>> ListAsync(Guid user, CancellationToken ct)
    {
        var rows = await ConnectionStore.ListAsync(db, user, ct);
        var own = rows.Where(r => r.HostId is null).Select(Own).ToList();
        var opened = await link.OpenAsync(user, JulosScopes.Hosts, ct);
        if (!opened.Ok)
        {
            _hosts.TryRemove(user, out _);
            return own;
        }
        var hosts = await HostsAsync(user, opened.Value!, ct);
        // JulOS did not answer now: the machines the person already logged on to stay reachable (the row holds the address); nothing new appears
        if (hosts is null) return [.. rows.Where(r => r.HostId is not null).Select(r => Of(r, r.Name, r.Address, null)), .. own];
        var list = new List<ConnectionMeta>();
        foreach (var host in hosts)
        {
            var row = rows.FirstOrDefault(r => r.HostId == host.Id);
            if (!ConnectionInput.ValidAddress(host.Hostname)) continue;             // a host without a usable host name cannot be reached by SFTP
            var name = NameOf(host);
            list.Add(row is null
                ? new ConnectionMeta(host.Id, name, host.Hostname!, ConnectionInput.DefaultPort, "", ConnectionAuth.Password, HostId: host.Id, Sub: Sub(host.Os))
                : Of(row, name, row.AddressTyped ? row.Address : host.Hostname!, Sub(host.Os)));
        }
        list.AddRange(own);
        return list;
    }

    /// <summary>The name of a JulOS host as Files shows and writes it to the history: its JulOS name, or a neutral label with four characters of its id. Never its host name, which is an address (decision 64, A2-4).</summary>
    public static string NameOf(HostRow host) => string.IsNullOrWhiteSpace(host.Name) ? "JulOS " + host.Id.ToString("N")[..4] : host.Name.Trim();

    private static string? Sub(string? os) => string.IsNullOrWhiteSpace(os) ? null : os.Trim();

    private static ConnectionMeta Own(ConnectionView c) => Of(c, c.Name, c.Address, c.Address);

    private static ConnectionMeta Of(ConnectionView c, string name, string address, string? sub) =>
        new(c.Id, name, address, c.Port, c.Login, c.AuthKind == ConnectionInput.Key ? ConnectionAuth.Key : ConnectionAuth.Password, c.HostKeyAlgorithm, c.HostKeyFingerprint, c.Id, c.HostId, sub, c.AddressTyped, c.ReadOnly);

    private async Task<IReadOnlyList<HostRow>?> HostsAsync(Guid user, JulosAccess access, CancellationToken ct)
    {
        if (_hosts.TryGetValue(user, out var kept) && Now - kept.At < HostsKept) return kept.Hosts;
        var answer = await doors.ListHostsAsync(access, ct);
        if (!answer.Ok)
        {
            log.LogWarning("The JulOS host list could not be read: {Failure}", answer.Failure);
            return null;
        }
        _hosts[user] = (Now, answer.Value!);
        return answer.Value;
    }

    // Files.Connections.ConnectionSecret is the vault's form; the seam's Files.Explorer.ConnectionSecret is what the engine reads (the same name in two namespaces)
    public async Task<Files.Explorer.ConnectionSecret?> SecretAsync(Guid user, Guid connectionId, CancellationToken ct)
    {
        if (await ConnectionStore.FindAsync(db, user, connectionId, ct) is not { } row) return null;       // not the person's own row: nothing
        // a row of a JulOS host keeps its secret in the vault, an own machine's is sealed in Files' own column (decision 69)
        if (row.HostId is null) return await sealedSecrets.ReadAsync(user, connectionId, ct) is { } sealedPassword ? new Files.Explorer.ConnectionSecret(Password: sealedPassword) : null;
        var read = await reader.ReadAsync(user, connectionId, ct);
        if (!read.Ok)
        {
            // no entry in the vault: nothing to give (the engine asks for a password typed for this attempt)
            // no right "vault" (the person agreed to hosts only, A2-1): there is no secret to read, the typed password is used
            if (read.Error!.Code is "files." + JulosCodes.VaultMissing or "files." + JulosCodes.NoRight or "files.connection_not_found") return null;
            throw new PlaceProblem("unreachable", "The saved secret of this connection could not be read.");
        }
        var opened = read.Value;
        return opened.Secret.Kind == ConnectionInput.Key
            ? new Files.Explorer.ConnectionSecret(PrivateKey: opened.Secret.Secret, Passphrase: opened.Secret.Passphrase)
            : new Files.Explorer.ConnectionSecret(Password: opened.Secret.Secret);
    }

    public async Task SaveHostKeyAsync(Guid user, Guid connectionId, string algorithm, string fingerprint, CancellationToken ct) =>
        _ = await ConnectionStore.SetHostKeyAsync(db, user, connectionId, algorithm, fingerprint, Now, ct);

    public async Task<Guid> SaveLogonAsync(Guid user, ConnectionMeta meta, string login, string? rememberPassword, string? hostKeyAlgorithm, string? hostKeyFingerprint, CancellationToken ct)
    {
        Guid rowId;
        if (!meta.HasRow)
        {
            // the first good logon at a JulOS host makes its row; the host is one of THIS person's list (the engine took the meta from ListAsync)
            var host = meta.HostId!.Value;
            var id = Guid.NewGuid();
            var made = await ConnectionStore.AddForHostAsync(db, user, id, meta.Name, host, meta.Address, meta.Port, login, Now, ct, meta.AddressTyped);
            if (made is null)
            {
                // a second logon made it first, or the person has too many rows
                made = (await ConnectionStore.ListAsync(db, user, ct)).FirstOrDefault(r => r.HostId == host)
                    ?? throw new InvalidOperationException("The connection could not be made.");
            }
            else await audit.DoneAsync(user, made.Id, made.Name, ConnectionAudit.Add, null);
            rowId = made.Id;
            if (hostKeyAlgorithm is not null && hostKeyFingerprint is not null) await ConnectionStore.SetHostKeyAsync(db, user, rowId, hostKeyAlgorithm, hostKeyFingerprint, Now, ct);
            if (made.Login != login) await ConnectionStore.SetLoginAsync(db, user, rowId, login, Now, ct);
        }
        else
        {
            rowId = meta.RowId ?? meta.Id;
            if (meta is { HostId: not null, NewAddress: true }) await ConnectionStore.SetAddressAsync(db, user, rowId, meta.Address, meta.Port, Now, ct);
            if (!string.Equals(login, meta.Login, StringComparison.Ordinal)) await ConnectionStore.SetLoginAsync(db, user, rowId, login, Now, ct);
        }
        if (meta.NewReadOnly is { } readOnly) await ConnectionStore.SetReadOnlyAsync(db, user, rowId, readOnly, Now, ct);
        if (rememberPassword is { Length: > 0 })
        {
            if (meta.HostId is not null)
            {
                // JulOS mode: the vault, and ONLY the vault
                if (await vault.PutAsync(user, rowId, ConnectionInput.Password, rememberPassword, null, create: false, ct) is { } refused)
                    throw new InvalidOperationException("The vault refused the password: " + refused.Code);
            }
            else if (!await sealedSecrets.WriteAsync(user, rowId, rememberPassword, ct)) throw new InvalidOperationException("The password could not be sealed.");       // standalone: sealed in Files, and ONLY there
            await audit.DoneAsync(user, rowId, meta.Name, ConnectionAudit.Change, null);
        }
        return rowId;
    }
}
