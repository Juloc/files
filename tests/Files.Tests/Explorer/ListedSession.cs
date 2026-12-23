using Files.Explorer;

namespace Files.Tests.Explorer;

/// <summary>
/// A made-up machine that looks at things as the SFTP engine does (SEC-06): a look that follows links takes a name in any case (as macOS and Windows do); a look that does not follow them answers from that when no link is on the way, and otherwise from
/// the listing of the folder, which is cut at <see cref="Limit"/> entries, takes the exact name only and fails for a folder in <see cref="Unlistable"/>.
/// </summary>
internal sealed class ListedSession : IFileSession
{
    private readonly Dictionary<string, (RemoteKind Kind, string? Target)> _nodes = new(StringComparer.Ordinal) { ["/"] = (RemoteKind.Directory, null) };
    private readonly List<string> _order = ["/"];

    public int Limit { get; init; } = 1000;
    public HashSet<string> Unlistable { get; } = new(StringComparer.Ordinal);
    /// <summary>The paths that were read or made, as the server would resolve them.</summary>
    public List<string> Touched { get; } = [];

    private ListedSession Add(string path, RemoteKind kind, string? target = null)
    {
        _nodes[path] = (kind, target);
        _order.Add(path);
        return this;
    }

    public ListedSession Folder(string path) => Add(path, RemoteKind.Directory);
    public ListedSession File(string path) => Add(path, RemoteKind.File);
    public ListedSession Link(string path, string target) => Add(path, RemoteKind.Link, target);

    public string HomeDirectory => "/";

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>The server's own path: every link followed, a name in any case; null when there is nothing.</summary>
    private string? Real(string path, int hops = 0)
    {
        var at = "/";
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var next = RemotePath.Join(at, part);
            var found = _nodes.ContainsKey(next) ? next : _nodes.Keys.FirstOrDefault(k => string.Equals(k, next, StringComparison.OrdinalIgnoreCase));
            if (found is null) return null;
            if (_nodes[found] is { Kind: RemoteKind.Link, Target: { } target })
            {
                if (hops > 8 || Real(target, hops + 1) is not { } led) return null;
                found = led;
            }
            at = found;
        }
        return at;
    }

    private RemoteEntry Entry(string node, string path) => new(RemotePath.NameOf(path), path, _nodes[node].Kind, 1, DateTimeOffset.UnixEpoch, "");

    private IEnumerable<string> Children(string folder) => _order.Where(k => k != "/" && RemotePath.Parent(k) == folder).Take(Limit);

    public Task<RemoteEntry?> StatAsync(string path, bool follow, CancellationToken ct)
    {
        var real = Real(path);
        if (follow) return Task.FromResult<RemoteEntry?>(real is null ? null : Entry(real, path));
        if (real == path) return Task.FromResult<RemoteEntry?>(Entry(real, path));
        if (Real(RemotePath.Parent(path)) is not { } parent || Unlistable.Contains(parent)) return Task.FromResult<RemoteEntry?>(null);
        var listed = Children(parent).FirstOrDefault(k => RemotePath.NameOf(k) == RemotePath.NameOf(path));
        return Task.FromResult<RemoteEntry?>(listed is null ? null : Entry(listed, path));
    }

    public Task<RemoteListing> ListAsync(string directory, int limit, CancellationToken ct)
    {
        var real = Real(directory) ?? throw new RemoteFileException(RemoteFileError.NotFound, "no folder");
        return Task.FromResult(new RemoteListing(Children(real).Take(limit).Select(k => Entry(k, RemotePath.Join(directory, RemotePath.NameOf(k)))).ToList(), false, 0));
    }

    /// <summary>As a real listing: more than <see cref="Limit"/> entries are cut, and it says so; a folder in <see cref="Unlistable"/> is refused.</summary>
    public Task<RemoteListing> ListForOperationAsync(string directory, int limit, CancellationToken ct)
    {
        var real = Real(directory) ?? throw new RemoteFileException(RemoteFileError.NotFound, "no folder");
        if (Unlistable.Contains(real)) throw new RemoteFileException(RemoteFileError.Denied, "not allowed");
        var all = _order.Count(k => k != "/" && RemotePath.Parent(k) == real);
        return Task.FromResult(new RemoteListing(Children(real).Take(limit).Select(k => Entry(k, RemotePath.Join(directory, RemotePath.NameOf(k)))).ToList(), all > Math.Min(limit, Limit), 0));
    }

    public Task<Stream> OpenReadAsync(string path, CancellationToken ct)
    {
        Touched.Add(Real(path) ?? path);
        return Task.FromResult<Stream>(new MemoryStream([1]));
    }

    public Task<Stream> CreateAsync(string path, CancellationToken ct)
    {
        Touched.Add(Real(RemotePath.Parent(path)) is { } parent ? RemotePath.Join(parent, RemotePath.NameOf(path)) : path);
        return Task.FromResult<Stream>(new MemoryStream());
    }

    public Task RenameAsync(string from, string to, bool overwrite, bool fromIsLink, CancellationToken ct) => Task.CompletedTask;
    public Task DeleteFileAsync(string path, bool isLink, CancellationToken ct) => Task.CompletedTask;
    public Task DeleteDirectoryAsync(string path, CancellationToken ct) => Task.CompletedTask;
    public Task CreateDirectoryAsync(string path, CancellationToken ct) => Task.CompletedTask;
}
