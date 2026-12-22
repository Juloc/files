namespace Files.Explorer;

/// <summary>What only an own place can: search, the moves to and from the recycle bin, and where a path really lies.</summary>
public interface ILocalFiles : IFileSession
{
    FileSearchResult? Search(string directory, string? query, CancellationToken ct);
    Task MoveToTrashAsync(string path, string destination, CancellationToken ct);
    Task MoveFromTrashAsync(string source, string path, CancellationToken ct);
    string? RealPathOf(string path);
    /// <summary>Which entry on disk stands at a path (<see cref="FileBrowser.Identity"/>).</summary>
    string? IdentityOf(string path, bool follow);
    /// <summary>The lines of the tree below a folder (<see cref="FileBrowser.Tree"/>).</summary>
    IReadOnlyList<string> TreeOf(string path, int maxItems, int maxDepth, CancellationToken ct);
    /// <summary>The same place where every opened handle is asked about (<see cref="FileBrowser.Guarded"/>).</summary>
    ILocalFiles Guarded(Func<string, bool> allowed);
}

/// <summary>
/// A place of the app's own storage as an <see cref="IFileSession"/>: the shared folder or a person's own folder (decision 15), both a <see cref="FileBrowser"/> rooted at the place's folder, so every promise of the browser (nothing outside the root, no
/// hidden names, links followed only inside, the descriptor checked) holds for writes too. Paths are the explorer's absolute ones ("/a/b"); "/" is the root of the folder. Which folder a session is rooted at is decided by <see cref="PlaceAccess"/> from
/// the caller's id, never from a request.
/// </summary>
public sealed class LocalFiles(FileBrowser browser, Links.LinkEnder? links = null, string placeId = "", Guid? owner = null, AiReleases? releases = null, bool carry = true) : ILocalFiles
{
    public string HomeDirectory => "/";

    public ILocalFiles Guarded(Func<string, bool> allowed) => new LocalFiles(browser.Guarded(allowed), links, placeId, owner, releases, carry);

    private static string Relative(string path) => path.TrimStart('/');

    private static string Absolute(string relative) => "/" + relative;

    private static RemoteEntry Entry(FileItem i)
    {
        var kind = i.IsDirectory ? RemoteKind.Directory : RemoteKind.File;
        return new(i.Name, Absolute(i.Path), i.IsLink ? RemoteKind.Link : kind, i.Size ?? 0, i.Modified, "", i.IsLink ? kind : null);
    }

    /// <summary>The page list: at most <see cref="FileBrowser.MaxEntries"/> entries.</summary>
    public Task<RemoteListing> ListAsync(string directory, int limit, CancellationToken ct) => List(directory, limit, FileBrowser.MaxEntries);

    /// <summary>The list for an operation: as many as the operation's limit says (decision 2: 10 000 entries), not the page's 2000.</summary>
    public Task<RemoteListing> ListForOperationAsync(string directory, int limit, CancellationToken ct) => List(directory, limit, limit);

    private Task<RemoteListing> List(string directory, int limit, int max)
    {
        var l = browser.List(Relative(directory), max);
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
        if (FileBrowser.Segments(rel) is { Length: 0 }) return Task.FromResult<RemoteEntry?>(browser.Resolve("") is null ? null : new RemoteEntry("/", "/", RemoteKind.Directory, 0, DateTimeOffset.UnixEpoch, ""));
        if (browser.Lstat(rel, allowTemp: true) is not { } item) return Task.FromResult<RemoteEntry?>(null);
        var entry = Entry(item);
        // follow: what a link points to (it is inside the root, the browser saw to that)
        return Task.FromResult<RemoteEntry?>(follow && item.IsLink ? entry with { Kind = entry.Resolved!.Value, Resolved = null } : entry);
    }

    public Task<Stream> OpenReadAsync(string path, CancellationToken ct) =>
        Task.FromResult<Stream>(browser.OpenRead(Relative(path)) ?? throw new RemoteFileException(RemoteFileError.NotFound, "Path not found."));

    /// <summary>Searches names below a folder: null when the text is empty or the folder is not there.</summary>
    public FileSearchResult? Search(string directory, string? query, CancellationToken ct) => browser.Search(Relative(directory), query, ct);

    public string? RealPathOf(string path) => browser.RealRelative(Relative(path));

    public string? IdentityOf(string path, bool follow) => browser.Identity(Relative(path), follow);

    public IReadOnlyList<string> TreeOf(string path, int maxItems, int maxDepth, CancellationToken ct) => browser.Tree(Relative(path), maxItems, maxDepth, ct);

    public Task<Stream> CreateAsync(string path, CancellationToken ct) => Task.FromResult<Stream>(browser.CreateNew(Relative(path)));

    // the releases for the AI go with what is renamed or moved and end with what is gone (decision 93), after the step has worked
    private Task EndReleases(string path) => releases is null ? Task.CompletedTask : releases.EndUnderAsync(placeId, path, owner);

    // Every step that removes or replaces an entry first ends the share links of that path and of everything below it (decision 32): a link shares THAT file, never whatever is put there later.
    // Before the step, not after: a link lost to a step that then fails is the safe mistake. Every write of the explorer (upload, save text, copy, move, rename, delete) comes through these three.
    private Task EndLinks(string path, CancellationToken ct) => links is null ? Task.CompletedTask : links.EndUnderAsync(placeId, path, owner, ct);

    public async Task RenameAsync(string from, string to, bool overwrite, bool fromIsLink, CancellationToken ct)
    {
        await EndLinks(from, ct);
        if (overwrite) await EndLinks(to, ct);
        browser.Rename(Relative(from), Relative(to), overwrite);
        // a release goes with what the person renames; a job of the AI carries none, it ends there (decision 97)
        if (!carry) await EndReleases(from);
        else if (releases is not null) await releases.FollowAsync(placeId, from, to, owner);
    }

    public async Task DeleteFileAsync(string path, bool isLink, CancellationToken ct) { await EndLinks(path, ct); browser.DeleteFile(Relative(path)); await EndReleases(path); }

    public async Task DeleteDirectoryAsync(string path, CancellationToken ct) { await EndLinks(path, ct); browser.DeleteDirectory(Relative(path)); await EndReleases(path); }

    /// <summary>Moves an entry into the recycle bin (decision 47): its links end first (as for every removal), then it is renamed to <paramref name="destination"/> outside the places. A folder goes with everything in it.</summary>
    public async Task MoveToTrashAsync(string path, string destination, CancellationToken ct) { await EndLinks(path, ct); browser.MoveOut(Relative(path), destination); await EndReleases(path); }

    /// <summary>Brings an entry back from the recycle bin to a free path inside this place (the parents are made when they are gone).</summary>
    public Task MoveFromTrashAsync(string source, string path, CancellationToken ct)
    {
        var slash = path.LastIndexOf('/');
        if (slash > 0)
        {
            // a file where a parent folder was: numbering the name cannot help, so say what blocks it (the item stays in the bin)
            try { browser.MakeDirectories(Relative(path[..slash])); }
            catch (RemoteFileException e) when (e.Error == RemoteFileError.Exists) { throw new FileRuleException("restore_parent_file", "A file is where a folder of this item was."); }
        }
        browser.MoveIn(source, Relative(path));
        return Task.CompletedTask;
    }

    public Task CreateDirectoryAsync(string path, CancellationToken ct) { browser.MakeDirectory(Relative(path)); return Task.CompletedTask; }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
