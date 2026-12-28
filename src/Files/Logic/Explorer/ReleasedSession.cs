using Base.Data;

namespace Files.Explorer;

/// <summary>
/// THE GUARD of the releases (decision 93), and the only session a call through the tool door ever gets (<see cref="PlaceAccess.OpenForAsync"/>), so no tool can forget it: every path of every operation must lie in a released folder, and so must what the
/// links on the way lead to. An own place is resolved as it resolves itself; on a machine a path that goes through a link below the released folder is not followed at all (nobody can say where it leads), unless the whole machine is released.
/// Above a released folder there are only the names on the way: a list and a folder entry without size or time.
/// </summary>
public class ReleasedSession(IFileSession inner, string placeId, ReleaseSet releases, Func<CancellationToken, ValueTask<ReleaseSet>>? again = null, bool asked = false) : IFileSession
{
    private readonly bool _drive = FilePlaces.IsDrive(placeId);

    /// <summary>What every step is done on; an own place puts its guarded form here, which checks the opened handle too (decision 101).</summary>
    protected IFileSession Inner { get; set; } = inner;

    /// <summary>The session as it came: a temporary file this session made is taken away through it, also once nothing is released.</summary>
    private readonly IFileSession _plain = inner;

    /// <summary>The releases as they were at the latest step: every step reads them again (decision 97), so a job ends once a release is ended.</summary>
    protected ReleaseSet Releases { get; private set; } = releases;

    /// <summary>The temporary files this session made: it may always take them away again, also once nothing is released any more.</summary>
    private readonly HashSet<string> _temps = new(StringComparer.Ordinal);

    private async ValueTask FreshAsync(CancellationToken ct)
    {
        if (again is not null) Releases = await again(ct);
    }

    /// <summary>Google renews its token on the way (a write of base, not of the person's data), which a read of the AI would otherwise be stopped from doing; Drive itself is read only.</summary>
    private IDisposable? Renewing() => _drive ? RequestDb.Audit() : null;

    /// <summary>
    /// On a machine nothing is changed unasked outside a release with "without asking" (decision 105), so no tool can forget it either. The words of the path are not enough (decision 110): from that folder down every part is looked at, and a link on the way or
    /// at the end, a "\" (a step for a Windows server) or a part that cannot be seen leads who knows where, so the AI asks. This holds when the whole machine is released too, where the guard follows links.
    /// </summary>
    public async ValueTask<bool> MayChangeAsync(string path, CancellationToken ct)
    {
        if (asked || !PlaceAccess.IsMachine(placeId)) return true;
        await FreshAsync(ct);
        return RemotePath.Normalize(path, null) is { } clean && Releases.UnaskedRootOf(placeId, clean) is { } root && !clean.Contains('\\') && await WalkAsync(root, clean, follow: true, ct);
    }

    private async ValueTask NeedChangeAsync(string path, CancellationToken ct)
    {
        if (!await MayChangeAsync(path, ct)) throw new PlaceProblem("asks_there", "The AI asks there first.");
    }

    private static PlaceProblem NotReleased() => new("not_released", "Not released for the AI.");

    public string HomeDirectory => _plain.HomeDirectory;

    public async ValueTask DisposeAsync() => await _plain.DisposeAsync();

    /// <summary>Whether the path (cleaned) may be touched; <paramref name="follow"/>: also what the last part leads to.</summary>
    private async ValueTask<bool> ReachesAsync(string? path, bool follow, CancellationToken ct)
    {
        await FreshAsync(ct);
        if (path is null || !Releases.Covers(placeId, path)) return false;
        if (Inner is ILocalFiles local) return Resolves(local, path, follow);
        if (_drive || Releases.Whole(placeId)) return true;          // no links on Drive; a whole machine holds whatever its links lead to
        if (path.Contains('\\')) return false;                       // a Windows server takes "\" for a step, and ".." behind it would leave the folder
        return await WalkAsync(Releases.RootOf(placeId, path)!, path, follow, ct);
    }

    /// <summary>
    /// A machine: every part from the released folder itself down to the path is looked at. A part that is a link is not followed, and a part that cannot be seen (another writing of its name, a listing cut at its limit, a folder that cannot be listed) is not
    /// trusted. Only the last part may be unseen, and only when following it finds nothing either: that is a new name.
    /// </summary>
    private async ValueTask<bool> WalkAsync(string root, string path, bool follow, CancellationToken ct)
    {
        var at = root;
        var parts = path[at.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; ; i++)
        {
            if (await Inner.StatAsync(at, follow: false, ct) is not { } entry) return at == path && await Inner.StatAsync(at, follow: true, ct) is null;
            if (entry.Kind == RemoteKind.Link && (at != path || follow)) return false;
            if (i == parts.Length) return true;
            at = RemotePath.Join(at, parts[i]);
        }
    }

    /// <summary>The same for an own place, where the place itself says where a path really lies.</summary>
    protected bool Resolves(ILocalFiles local, string path, bool follow)
    {
        if (!Releases.Covers(placeId, path)) return false;
        // where the entry itself lies, with every link above it followed: that is what a step on it touches
        if (path != "/" && !(local.RealPathOf(RemotePath.Parent(path)) is { } parent && Releases.Covers(placeId, RemotePath.Join(parent, RemotePath.NameOf(path))))) return false;
        return !follow || Releases.Covers(placeId, local.RealPathOf(path));
    }

    protected async ValueTask<string> RequireAsync(string path, bool follow, CancellationToken ct)
    {
        var clean = RemotePath.Normalize(path, null);
        return await ReachesAsync(clean, follow, ct) ? clean! : throw NotReleased();
    }

    /// <summary>The AI is told of an entry what its tools say of it: not when it was made and not the ids of the people behind it (decision 120 is for the people themselves).</summary>
    private static RemoteEntry ForAi(RemoteEntry e) => e.Made is null && e.MadeBy is null && e.ChangedBy is null ? e : e with { Made = null, MadeBy = null, ChangedBy = null };

    /// <summary>A link whose target may not be read keeps only its name.</summary>
    private static RemoteEntry NameOnly(RemoteEntry e) => ForAi(e) with { Size = 0, Modified = DateTimeOffset.UnixEpoch, Mode = "", Resolved = null };

    private static RemoteEntry OnTheWay(string path) => new(RemotePath.NameOf(path), path, RemoteKind.Directory, 0, DateTimeOffset.UnixEpoch, "");

    private async Task<RemoteListing> FilterAsync(RemoteListing listing, CancellationToken ct)
    {
        var entries = new List<RemoteEntry>(listing.Entries.Count);
        foreach (var e in listing.Entries)
            entries.Add(e.Kind != RemoteKind.Link || await ReachesAsync(RemotePath.Normalize(e.Path, null), follow: true, ct) ? ForAi(e) : NameOnly(e));
        return listing with { Entries = entries };
    }

    public async Task<RemoteListing> ListAsync(string directory, int limit, CancellationToken ct)
    {
        using var renewing = Renewing();
        var clean = RemotePath.Normalize(directory, null) ?? throw NotReleased();
        if (await ReachesAsync(clean, follow: true, ct)) return await FilterAsync(await Inner.ListAsync(clean, limit, ct), ct);
        var names = Releases.NamesBelow(placeId, clean);
        if (names.Count == 0) throw NotReleased();
        return new RemoteListing(names.Take(limit).Select(n => OnTheWay(RemotePath.Join(clean, n))).ToList(), names.Count > limit, 0);
    }

    public async Task<RemoteListing> ListForOperationAsync(string directory, int limit, CancellationToken ct)
    {
        using var renewing = Renewing();
        return await FilterAsync(await Inner.ListForOperationAsync(await RequireAsync(directory, follow: true, ct), limit, ct), ct);
    }

    public async Task<RemoteEntry?> StatAsync(string path, bool follow, CancellationToken ct)
    {
        using var renewing = Renewing();
        var clean = RemotePath.Normalize(path, null) ?? throw NotReleased();
        if (_temps.Contains(clean) && !follow) return await _plain.StatAsync(clean, follow, ct) is { } own ? ForAi(own) : null;
        if (!await ReachesAsync(clean, follow, ct)) return Releases.NamesBelow(placeId, clean).Count > 0 ? OnTheWay(clean) : throw NotReleased();
        var entry = await Inner.StatAsync(clean, follow, ct);
        if (entry is null) return null;
        return entry.Kind == RemoteKind.Link && !await ReachesAsync(clean, follow: true, ct) ? NameOnly(entry) : ForAi(entry);
    }

    public async Task<Stream> OpenReadAsync(string path, CancellationToken ct)
    {
        using var renewing = Renewing();
        var clean = await RequireAsync(path, follow: true, ct);
        var opened = await Inner.OpenReadAsync(clean, ct);
        if (!PlaceAccess.IsMachine(placeId) || Releases.Whole(placeId)) return opened;
        // a machine is only asked by name: looked at once more now that the file is open, so a folder that was swapped for a link in between gives nothing away (decision 111)
        try { await RequireAsync(clean, follow: true, ct); return opened; }
        catch { await opened.DisposeAsync(); throw; }
    }

    /// <summary>Whether a link lies anywhere in the folder; also true when not all of it can be seen.</summary>
    private async Task<bool> HoldsLinkAsync(string folder, int depth, Counter seen, CancellationToken ct)
    {
        var limits = FileLimits.Default;
        if (depth >= limits.MaxDepth) return true;
        var listing = await Inner.ListForOperationAsync(folder, limits.MaxItems - seen.Entries + 1, ct);
        seen.Entries += listing.Entries.Count;
        if (listing.Truncated || listing.Hidden > 0 || seen.Entries > limits.MaxItems) return true;
        foreach (var e in listing.Entries)
            if (e.Kind == RemoteKind.Link || (e.Kind == RemoteKind.Directory && await HoldsLinkAsync(e.Path, depth + 1, seen, ct))) return true;
        return false;
    }

    private sealed class Counter { public int Entries; }

    public async Task<Stream> CreateAsync(string path, CancellationToken ct)
    {
        var clean = await RequireAsync(path, follow: false, ct);
        await NeedChangeAsync(clean, ct);
        var made = await Inner.CreateAsync(clean, ct);
        if (FileBrowser.IsTempName(RemotePath.NameOf(clean))) _temps.Add(clean);
        return made;
    }

    public async Task RenameAsync(string from, string to, bool overwrite, bool fromIsLink, CancellationToken ct)
    {
        var (a, b) = (await RequireAsync(from, follow: false, ct), await RequireAsync(to, follow: false, ct));
        // a link is moved or renamed only when what it leads to is released too (decision 101)
        if (await Inner.StatAsync(a, follow: false, ct) is { Kind: RemoteKind.Link } && !await ReachesAsync(a, follow: true, ct)) throw NotReleased();
        await NeedChangeAsync(a, ct);
        await NeedChangeAsync(b, ct);
        // unasked, no folder with a link in it changes its name: what is looked at under one name could be another folder's link a moment later (decision 111)
        if (!asked && PlaceAccess.IsMachine(placeId) && await Inner.StatAsync(a, follow: false, ct) is { Kind: RemoteKind.Directory } && await HoldsLinkAsync(a, 0, new Counter(), ct))
            throw new PlaceProblem("asks_there", "The AI asks there first.");
        await Inner.RenameAsync(a, b, overwrite, fromIsLink, ct);
    }

    public async Task DeleteFileAsync(string path, bool isLink, CancellationToken ct)
    {
        if (RemotePath.Normalize(path, null) is { } temp && _temps.Contains(temp)) await _plain.DeleteFileAsync(temp, isLink, ct);
        else
        {
            var clean = await RequireAsync(path, follow: false, ct);
            await NeedChangeAsync(clean, ct);
            await Inner.DeleteFileAsync(clean, isLink, ct);
        }
    }

    public async Task DeleteDirectoryAsync(string path, CancellationToken ct)
    {
        var clean = await RequireAsync(path, follow: false, ct);
        await NeedChangeAsync(clean, ct);
        await Inner.DeleteDirectoryAsync(clean, ct);
    }

    public async Task CreateDirectoryAsync(string path, CancellationToken ct)
    {
        var clean = await RequireAsync(path, follow: false, ct);
        await NeedChangeAsync(clean, ct);
        await Inner.CreateDirectoryAsync(clean, ct);
    }
}

/// <summary>The guard over an own place, with its search and its moves to and from the recycle bin.</summary>
public sealed class ReleasedLocalSession : ReleasedSession, ILocalFiles
{
    private readonly ILocalFiles _inner;
    private readonly string _place;

    public ReleasedLocalSession(ILocalFiles inner, string placeId, ReleaseSet releases, Func<CancellationToken, ValueTask<ReleaseSet>>? again = null) : base(inner, placeId, releases, again)
    {
        _place = placeId;
        Inner = _inner = inner.Guarded(path => Releases.Covers(placeId, path));
    }

    public ILocalFiles Guarded(Func<string, bool> allowed) => _inner.Guarded(allowed);

    public Task EnsureRoomAsync(long bytes, CancellationToken ct) => _inner.EnsureRoomAsync(bytes, ct);

    public string? RealPathOf(string path) => _inner.RealPathOf(path);

    public string? IdentityOf(string path, bool follow) => Releases.Covers(_place, path) ? _inner.IdentityOf(path, follow) : null;

    public IReadOnlyList<string> TreeOf(string path, int maxItems, int maxDepth, CancellationToken ct) =>
        Resolves(_inner, RemotePath.Normalize(path, null) ?? "", follow: false) ? _inner.TreeOf(path, maxItems, maxDepth, ct) : throw new PlaceProblem("not_released", "Not released for the AI.");

    /// <summary>Below a folder that is released: that folder; above releases: each released folder below, and only they.</summary>
    public FileSearchResult? Search(string directory, string? query, CancellationToken ct)
    {
        var dir = RemotePath.Normalize(directory, null) ?? throw new PlaceProblem("not_released", "Not released for the AI.");
        var roots = Resolves(_inner, dir, follow: true) ? [dir] : Releases.Folders(_place).Where(f => RemotePath.IsInside(dir, f) && Resolves(_inner, f, follow: true)).ToList();
        if (roots.Count == 0) throw new PlaceProblem("not_released", "Not released for the AI.");
        var found = new Dictionary<string, FileItem>(StringComparer.Ordinal);
        var truncated = false;
        foreach (var root in roots)
        {
            if (_inner.Search(root, query, ct) is not { } result) { if (roots.Count == 1) return null; continue; }
            truncated |= result.Truncated;
            foreach (var item in result.Results) if (Releases.Covers(_place, "/" + item.Path)) found[item.Path] = item;
        }
        return new FileSearchResult([.. found.Values.Take(FileBrowser.MaxResults)], truncated || found.Count > FileBrowser.MaxResults);
    }

    public async Task MoveToTrashAsync(string path, string destination, CancellationToken ct) => await _inner.MoveToTrashAsync(await RequireAsync(path, follow: false, ct), destination, ct);

    public async Task MoveFromTrashAsync(string source, string path, CancellationToken ct) => await _inner.MoveFromTrashAsync(source, await RequireAsync(path, follow: false, ct), ct);
}

/// <summary>
/// A machine's session, so that the releases of the person who works in it follow what is renamed there through Files and end with what is deleted; another person's releases of the same machine are theirs (decision 100). An own place does the same
/// itself (<see cref="LocalFiles"/>); in Shared a release of everybody follows.
/// </summary>
public sealed class FollowingSession(IFileSession inner, string placeId, AiReleases releases, Guid person, bool carry = true) : IFileSession
{
    public string HomeDirectory => inner.HomeDirectory;

    public ValueTask DisposeAsync() => inner.DisposeAsync();

    public Task<RemoteListing> ListAsync(string directory, int limit, CancellationToken ct) => inner.ListAsync(directory, limit, ct);

    public Task<RemoteListing> ListForOperationAsync(string directory, int limit, CancellationToken ct) => inner.ListForOperationAsync(directory, limit, ct);

    public Task<RemoteEntry?> StatAsync(string path, bool follow, CancellationToken ct) => inner.StatAsync(path, follow, ct);

    public Task<Stream> OpenReadAsync(string path, CancellationToken ct) => inner.OpenReadAsync(path, ct);

    public Task<Stream> CreateAsync(string path, CancellationToken ct) => inner.CreateAsync(path, ct);

    public async Task RenameAsync(string from, string to, bool overwrite, bool fromIsLink, CancellationToken ct)
    {
        await inner.RenameAsync(from, to, overwrite, fromIsLink, ct);
        // nothing stood at the new name, or a file that is replaced: a release that is still written there is of a folder that went without Files, and does not come back for this one (decision 110)
        await releases.EndUnderAsync(placeId, to, person);
        if (FileBrowser.IsTempName(RemotePath.NameOf(from))) return;          // a file that was just written: nothing was released of it
        if (carry) await releases.FollowAsync(placeId, from, to, person);
        else await releases.EndUnderAsync(placeId, from, person);
    }

    public async Task DeleteFileAsync(string path, bool isLink, CancellationToken ct)
    {
        await inner.DeleteFileAsync(path, isLink, ct);
        await releases.EndUnderAsync(placeId, path, person);
    }

    public async Task DeleteDirectoryAsync(string path, CancellationToken ct)
    {
        await inner.DeleteDirectoryAsync(path, ct);
        await releases.EndUnderAsync(placeId, path, person);
    }

    public async Task CreateDirectoryAsync(string path, CancellationToken ct)
    {
        await inner.CreateDirectoryAsync(path, ct);
        await releases.EndUnderAsync(placeId, path, person);
    }
}
