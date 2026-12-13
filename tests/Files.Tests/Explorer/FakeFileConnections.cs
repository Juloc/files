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
        var meta = new ConnectionMeta(Guid.NewGuid(), name, address, port, login, auth, algorithm, fingerprint);
        lock (_lock) _rows[(user, meta.Id)] = (meta, secret);
        return meta;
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
