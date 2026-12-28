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
    /// <summary>Throws <c>no_space</c> when so many bytes more would reach into the reserve of the disk (<see cref="DiskReserve"/>): asked before the first byte by a step that knows its size.</summary>
    Task EnsureRoomAsync(long bytes, CancellationToken ct);
    /// <summary>The same place where every opened handle is asked about (<see cref="FileBrowser.Guarded"/>).</summary>
    ILocalFiles Guarded(Func<string, bool> allowed);
}

/// <summary>
/// A place of the app's own storage as an <see cref="IFileSession"/>: the shared folder or a person's own folder (decision 15), both a <see cref="FileBrowser"/> rooted at the place's folder, so every promise of the browser (nothing outside the root, no
/// hidden names, links followed only inside, the descriptor checked) holds for writes too. Paths are the explorer's absolute ones ("/a/b"); "/" is the root of the folder. Which folder a session is rooted at is decided by <see cref="PlaceAccess"/> from
/// the caller's id, never from a request.
/// </summary>
public sealed class LocalFiles(FileBrowser browser, Links.LinkEnder? links = null, string placeId = "", Guid? owner = null, AiReleases? releases = null, bool carry = true, Guid? person = null, DiskReserve? reserve = null) : ILocalFiles
{
    /// <summary>What the files this session moved to the bin or is about to replace said about their maker (decision 120): the file that takes the name keeps it.</summary>
    private readonly Dictionary<string, FileSign?> _former = [];

    public string HomeDirectory => "/";

    public ILocalFiles Guarded(Func<string, bool> allowed) => new LocalFiles(browser.Guarded(allowed), links, placeId, owner, releases, carry, person, reserve);

    private static string Relative(string path) => path.TrimStart('/');

    private static string Absolute(string relative) => "/" + relative;

    private static RemoteEntry Entry(FileItem i)
    {
        var kind = i.IsDirectory ? RemoteKind.Directory : RemoteKind.File;
        return new(i.Name, Absolute(i.Path), i.IsLink ? RemoteKind.Link : kind, i.Size ?? 0, i.Modified, "", i.IsLink ? kind : null,
            i.Sign?.Made ?? i.Born, i.Sign?.MadeBy, i.Sign is { } s && s.ChangedTicks == i.Modified.UtcTicks ? s.ChangedBy : null);
    }

    /// <summary>The page list: at most <see cref="FileBrowser.MaxEntries"/> entries.</summary>
    public Task<RemoteListing> ListAsync(string directory, int limit, CancellationToken ct) => List(directory, limit, FileBrowser.MaxEntries);

    /// <summary>The list for an operation: as many as the operation's limit says (decision 134: 50 000 entries), not the page's.</summary>
    public Task<RemoteListing> ListForOperationAsync(string directory, int limit, CancellationToken ct) => List(directory, limit, limit);

    public Task<RemoteListing> ListHeadAsync(string directory, int count, CancellationToken ct) => List(directory, count, count, head: true);

    private Task<RemoteListing> List(string directory, int limit, int max, bool head = false)
    {
        var l = browser.List(Relative(directory), max, head);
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

    public async Task<Stream> CreateAsync(string path, CancellationToken ct)
    {
        if (reserve is null) return browser.CreateNew(Relative(path));
        var check = await CheckerAsync(ct);
        check(0);
        return DiskReserve.Guard(browser.CreateNew(Relative(path)), check);
    }

    public async Task EnsureRoomAsync(long bytes, CancellationToken ct)
    {
        if (reserve is not null) (await CheckerAsync(ct))(Math.Max(0, bytes));
    }

    // the settings are read once for this opening, not once for every file of a large copy
    private Action<long>? _room;

    private async ValueTask<Action<long>> CheckerAsync(CancellationToken ct) => _room ??= await reserve!.CheckerAsync(ct);

    // A path may lead through a link to a folder: what is renamed or removed then is the entry where it really lies. So the releases for the AI (decision 93) and the share links (decision 32) are moved or ended at the path as written AND where the
    // entry itself lies, every link above it followed (decision 102). Looked up before the step, while the entry is still there.
    private string[] Both(string path)
    {
        var real = path != "/" && browser.RealRelative(Relative(RemotePath.Parent(path))) is { } folder ? RemotePath.Join(folder, RemotePath.NameOf(path)) : path;
        return real == path ? [path] : [path, real];
    }

    private async Task EndReleases(string[] paths)
    {
        if (releases is null) return;
        foreach (var path in paths) await releases.EndUnderAsync(placeId, path, owner);
    }

    // Every step that removes or replaces an entry first ends the share links of that path and of everything below it (decision 32): a link shares THAT file, never whatever is put there later.
    // Before the step, not after: a link lost to a step that then fails is the safe mistake. Every write of the explorer (upload, save text, copy, move, rename, delete) comes through these three.
    private async Task EndLinks(string[] paths, CancellationToken ct)
    {
        if (links is null) return;
        foreach (var path in paths) await links.EndUnderAsync(placeId, path, owner, ct);
    }

    public async Task RenameAsync(string from, string to, bool overwrite, bool fromIsLink, CancellationToken ct)
    {
        var (old, next) = (Both(from), Both(to));
        await EndLinks(old, ct);
        if (overwrite) await EndLinks(next, ct);
        // a write gives its finished file the name: it is signed with the person, and keeps the maker of the file it replaces
        if (person is { } who && FileBrowser.IsTempName(RemotePath.NameOf(from))) browser.Sign(Relative(from), who, _former.GetValueOrDefault(to) ?? browser.SignOf(Relative(to)), DateTimeOffset.UtcNow);
        browser.Rename(Relative(from), Relative(to), overwrite);
        // a release goes with what the person renames; a job of the AI carries none, it ends there (decision 97)
        if (!carry) await EndReleases(old);
        else if (releases is not null)
        {
            await releases.FollowAsync(placeId, old[0], to, owner);
            if (old.Length > 1 || next.Length > 1) await releases.FollowAsync(placeId, old[^1], next[^1], owner);
        }
    }

    public async Task DeleteFileAsync(string path, bool isLink, CancellationToken ct)
    {
        var at = Both(path);
        await EndLinks(at, ct);
        browser.DeleteFile(Relative(path));
        await EndReleases(at);
    }

    public async Task DeleteDirectoryAsync(string path, CancellationToken ct)
    {
        var at = Both(path);
        await EndLinks(at, ct);
        browser.DeleteDirectory(Relative(path));
        await EndReleases(at);
    }

    /// <summary>Moves an entry into the recycle bin (decision 47): its links end first (as for every removal), then it is renamed to <paramref name="destination"/> outside the places. A folder goes with everything in it.</summary>
    public async Task MoveToTrashAsync(string path, string destination, CancellationToken ct)
    {
        var at = Both(path);
        _former[path] = browser.SignOf(Relative(path));
        await EndLinks(at, ct);
        browser.MoveOut(Relative(path), destination);
        await EndReleases(at);
    }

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

    public Task CreateDirectoryAsync(string path, CancellationToken ct) { browser.MakeDirectory(Relative(path)); if (person is { } who) browser.Sign(Relative(path), who, null, DateTimeOffset.UtcNow); return Task.CompletedTask; }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
