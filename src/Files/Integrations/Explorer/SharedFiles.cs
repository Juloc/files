namespace Files.Explorer;

/// <summary>
/// The shared folder as a place: <see cref="FileBrowser"/> behind <see cref="IFileSession"/>, READ ONLY as in the old JulOS (list, stat, read; every change is <see cref="RemoteFileError.Denied"/>, the service refuses before it asks). Paths are the
/// explorer's absolute ones ("/a/b"); "/" is the root of the folder. Everything the browser promises (nothing outside the root, no hidden names, links only inside) holds, because every call goes through it.
/// </summary>
public sealed class SharedFiles(FileBrowser browser) : IFileSession
{
    public string HomeDirectory => "/";

    private static string Relative(string path) => path.TrimStart('/');

    private static string Absolute(string relative) => "/" + relative;

    private static RemoteEntry Entry(FileItem i) => new(i.Name, Absolute(i.Path), i.IsDirectory ? RemoteKind.Directory : RemoteKind.File, i.Size ?? 0, i.Modified, "r--r--r--");

    public Task<RemoteListing> ListAsync(string directory, int limit, CancellationToken ct)
    {
        var l = browser.List(Relative(directory));
        if (l is null)
        {
            // a file is no folder; anything else (outside the root, hidden, there is nothing) is just "not found"
            if (browser.Resolve(Relative(directory)) is { } real && File.Exists(real)) throw new RemoteFileException(RemoteFileError.NotADirectory, "This is not a folder.");
            throw new RemoteFileException(RemoteFileError.NotFound, "Path not found.");
        }
        var entries = l.Entries.Take(limit).Select(Entry).ToList();
        return Task.FromResult(new RemoteListing(entries, l.Truncated || l.Entries.Length > limit, 0));
    }

    public Task<RemoteEntry?> StatAsync(string path, bool follow, CancellationToken ct)
    {
        var rel = Relative(path);
        if (FileBrowser.Segments(rel) is not { } parts || browser.Resolve(rel) is not { } real) return Task.FromResult<RemoteEntry?>(null);
        var name = parts.Length == 0 ? "/" : parts[^1];
        try
        {
            if (Directory.Exists(real)) return Task.FromResult<RemoteEntry?>(new RemoteEntry(name, Absolute(string.Join('/', parts)), RemoteKind.Directory, 0, new DirectoryInfo(real).LastWriteTimeUtc, "r-xr-xr-x"));
            if (File.Exists(real)) { var f = new FileInfo(real); return Task.FromResult<RemoteEntry?>(new RemoteEntry(name, Absolute(string.Join('/', parts)), RemoteKind.File, f.Length, f.LastWriteTimeUtc, "r--r--r--")); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* unreadable: as if it were not there */ }
        return Task.FromResult<RemoteEntry?>(null);
    }

    public Task<Stream> OpenReadAsync(string path, CancellationToken ct) =>
        Task.FromResult<Stream>(browser.OpenRead(Relative(path)) ?? throw new RemoteFileException(RemoteFileError.NotFound, "Path not found."));

    /// <summary>Searches names below a folder (the one thing the shared folder offers that a host place does not): null when the text is empty or the folder is not there.</summary>
    public FileSearchResult? Search(string directory, string? query, CancellationToken ct) => browser.Search(Relative(directory), query, ct);

    private static RemoteFileException ReadOnly() => new(RemoteFileError.Denied, "The shared folder is read only.");

    public Task<Stream> CreateAsync(string path, CancellationToken ct) => throw ReadOnly();
    public Task RenameAsync(string from, string to, bool overwrite, bool fromIsLink, CancellationToken ct) => throw ReadOnly();
    public Task DeleteFileAsync(string path, bool isLink, CancellationToken ct) => throw ReadOnly();
    public Task DeleteDirectoryAsync(string path, CancellationToken ct) => throw ReadOnly();
    public Task CreateDirectoryAsync(string path, CancellationToken ct) => throw ReadOnly();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
