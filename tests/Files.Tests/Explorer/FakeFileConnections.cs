using Files.Explorer;

namespace Files.Tests.Explorer;

/// <summary>The stand-in for the vault behind <see cref="IFileConnections"/>: connections per person in memory, the saved host keys and the number of secret reads are visible to a test. Everything is made up (SEC-06).</summary>
internal sealed class FakeFileConnections : IFileConnections
{
    private readonly object _lock = new();
    private readonly Dictionary<(Guid User, Guid Id), (ConnectionMeta Meta, ConnectionSecret? Secret)> _rows = [];

    public int SecretReads { get; private set; }

    public List<(Guid User, Guid Id, string Algorithm, string Fingerprint)> SavedKeys { get; } = [];

    public ConnectionMeta Add(Guid user, string address, int port, string login, ConnectionSecret? secret, string name = "Box", ConnectionAuth auth = ConnectionAuth.Password, string? algorithm = null, string? fingerprint = null)
    {
        var id = Guid.NewGuid();
        var meta = new ConnectionMeta(id, name, address, port, login, auth, algorithm, fingerprint, RowId: id);
        lock (_lock) _rows[(user, meta.Id)] = (meta, secret);
        return meta;
    }

    /// <summary>A JulOS host the person never logged on to: no row yet (the first good logon makes it, <see cref="SaveLogonAsync"/>).</summary>
    public ConnectionMeta AddHost(Guid user, string address, int port, string name = "Host", string? sub = null)
    {
        var host = Guid.NewGuid();
        var meta = new ConnectionMeta(host, name, address, port, "", ConnectionAuth.Password, HostId: host, Sub: sub);
        lock (_lock) _rows[(user, meta.Id)] = (meta, null);
        return meta;
    }

    /// <summary>What the engine asked to be kept after a logon: the login, the password to remember (null: none) and whether the row was made by it.</summary>
    public List<(Guid User, Guid Id, string Login, string? Remembered, bool Made)> Logons { get; } = [];

    /// <summary>When set, <see cref="SaveLogonAsync"/> throws it (a request that is cancelled while the store works).</summary>
    public Exception? SaveLogonThrows { get; set; }

    public Task<Guid> SaveLogonAsync(Guid user, ConnectionMeta meta, string login, string? rememberPassword, string? hostKeyAlgorithm, string? hostKeyFingerprint, CancellationToken ct)
    {
        if (SaveLogonThrows is { } boom) throw boom;
        lock (_lock)
        {
            if (!_rows.TryGetValue((user, meta.Id), out var r)) throw new InvalidOperationException("not this person's");
            var made = !r.Meta.HasRow;
            var next = r.Meta with { RowId = r.Meta.Id, Login = login, HostKeyAlgorithm = hostKeyAlgorithm ?? r.Meta.HostKeyAlgorithm, HostKeyFingerprint = hostKeyFingerprint ?? r.Meta.HostKeyFingerprint };
            _rows[(user, meta.Id)] = (next, rememberPassword is null ? r.Secret : new ConnectionSecret(rememberPassword));
            Logons.Add((user, meta.Id, login, rememberPassword, made));
            return Task.FromResult(meta.Id);
        }
    }

    public Task<IReadOnlyList<ConnectionMeta>> ListAsync(Guid user, CancellationToken ct)
    {
        lock (_lock) return Task.FromResult<IReadOnlyList<ConnectionMeta>>(_rows.Where(r => r.Key.User == user).Select(r => r.Value.Meta).ToList());
    }

    public Task<ConnectionSecret?> SecretAsync(Guid user, Guid connectionId, CancellationToken ct)
    {
        lock (_lock)
        {
            SecretReads++;
            return Task.FromResult(_rows.TryGetValue((user, connectionId), out var r) ? r.Secret : null);
        }
    }

    public Task SaveHostKeyAsync(Guid user, Guid connectionId, string algorithm, string fingerprint, CancellationToken ct)
    {
        lock (_lock)
        {
            if (!_rows.TryGetValue((user, connectionId), out var r)) return Task.CompletedTask;
            _rows[(user, connectionId)] = (r.Meta with { HostKeyAlgorithm = algorithm, HostKeyFingerprint = fingerprint }, r.Secret);
            SavedKeys.Add((user, connectionId, algorithm, fingerprint));
        }
        return Task.CompletedTask;
    }
}
