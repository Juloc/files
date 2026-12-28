using System.Text;

namespace Files.Explorer;

/// <summary>The limits of an operation (default: lists 2000 entries, depth 20, 50 000 entries per copy or delete, 2 GiB per file and per operation).</summary>
public sealed record FileLimits(int MaxEntries = 2000, int MaxDepth = 20, int MaxItems = FileLimits.MaxNames, long MaxBytes = 2L * 1024 * 1024 * 1024, int BufferSize = 128 * 1024, long MaxPreview = 1024 * 1024)
{
    /// <summary>How many names one step takes: as many as a folder shows (<see cref="FileBrowser.MaxEntries"/>), so "choose all" and then copy, delete or download works in every folder a person can open (decision 134).</summary>
    public const int MaxNames = FileBrowser.MaxEntries;

    public static readonly FileLimits Default = new();
}

/// <summary>The progress of a running operation, readable and writable from several threads (the job writes, the page reads).</summary>
public sealed class TransferProgress
{
    private long _bytes, _bytesTotal;
    private int _items, _itemsTotal, _skipped, _skippedExisting, _left;
    private volatile string? _current;

    public long BytesDone => Interlocked.Read(ref _bytes);
    public long BytesTotal => Interlocked.Read(ref _bytesTotal);
    public int ItemsDone => Volatile.Read(ref _items);
    public int ItemsTotal => Volatile.Read(ref _itemsTotal);
    /// <summary>Links and special files, which are never followed or copied.</summary>
    public int Skipped => Volatile.Read(ref _skipped);
    /// <summary>Files that already existed at the target and were not touched without "overwrite".</summary>
    public int SkippedExisting => Volatile.Read(ref _skippedExisting);
    /// <summary>What an approved delete or move did not touch because it was not there, or was another one, when the person said yes (decision 110).</summary>
    public int Left => Volatile.Read(ref _left);
    /// <summary>The name (not the path) of what is being worked on.</summary>
    public string? Current { get => _current; set => _current = value; }

    public void SetTotals(int items, long bytes) { Volatile.Write(ref _itemsTotal, items); Interlocked.Exchange(ref _bytesTotal, bytes); }
    public void AddBytes(long n) => Interlocked.Add(ref _bytes, n);
    public void ItemDone() => Interlocked.Increment(ref _items);
    public void Skip() => Interlocked.Increment(ref _skipped);
    public void SkipExisting() => Interlocked.Increment(ref _skippedExisting);
    public void Leave() => Interlocked.Increment(ref _left);

    /// <summary>Asked before each file or folder is made and before a source is taken away: a drive's lock or ended key stops a long transfer on the way. It throws to stop.</summary>
    public Func<CancellationToken, Task>? Still { get; init; }

    public Task CheckAsync(CancellationToken ct) => Still?.Invoke(ct) ?? Task.CompletedTask;
}

/// <summary>What a tree holds (without following a link): files, folders, links and special files, the sum of the file sizes.</summary>
public sealed record TreeCount(int Files, int Directories, int Links, long Bytes)
{
    public int Items => Files + Directories + Links;
}

public sealed record TransferResult(int Files, int Directories, int Skipped, int SkippedExisting);

/// <summary>A text preview: the text (never HTML), whether the file is longer, and its size.</summary>
public sealed record TextPreview(string Text, bool Truncated, long Size);

/// <summary>
/// Keeps the file that has the name a new one is about to get (in the recycle bin, decision 127), then lets the new one take it: <paramref name="take"/> with false when the name is free now, with true when the former file is still there and the person knows that it goes.
/// When the name cannot be taken, the former file comes back.
/// </summary>
public delegate Task KeepFormer(RemoteEntry former, Func<bool, Task> take);

/// <summary>
/// The logic of the file operations on <see cref="IFileSession"/>, testable without a network (moved from the old JulOS). Promises: a link is never followed in a recursion (it is counted, removed as a link when deleting, skipped when copying);
/// depth and count are limited before anything happens; a file is written under a temporary name first and then renamed, a cancel or failure removes the temporary name; on a cancel what was already copied stays.
/// </summary>
public static class FileTransfer
{
    /// <summary>
    /// The entries of a folder list whose name is usable as a path part (<see cref="RemotePath.SafeSegment"/>); <paramref name="unsafeCount"/> reports the others. A place that names "../x" never gets a say in WHERE something is written or deleted,
    /// even when a session does not sort such names out itself.
    /// </summary>
    private static List<RemoteEntry> Safe(RemoteListing listing, out int unsafeCount)
    {
        var ok = listing.Entries.Where(e => RemotePath.SafeSegment(e.Name)).ToList();
        unsafeCount = listing.Entries.Count - ok.Count;
        return ok;
    }

    // ---------- counting ----------

    /// <summary>
    /// Counts the tree under <paramref name="paths"/> (lstat, links not followed). Throws <see cref="FileRuleException"/> for too many entries, too deep or, with <paramref name="checkBytes"/>, too large a sum (a delete writes no byte, so it counts
    /// without the byte limit). The folders are listed for an operation (<see cref="IFileSession.ListForOperationAsync"/>), not as a page.
    /// </summary>
    public static async Task<TreeCount> CountAsync(IFileSession s, IReadOnlyList<string> paths, FileLimits limits, CancellationToken ct, bool checkBytes = true)
    {
        int files = 0, dirs = 0, links = 0;
        long bytes = 0;
        void Check() { if (files + dirs + links > limits.MaxItems) throw new FileRuleException("too_many_items", "Too many entries."); }
        async Task Walk(RemoteEntry e, int depth)
        {
            ct.ThrowIfCancellationRequested();
            switch (e.Kind)
            {
                case RemoteKind.Directory:
                    dirs++; Check();
                    if (depth >= limits.MaxDepth) throw new FileRuleException("too_deep", "The folder is nested too deep.");
                    var l = await s.ListForOperationAsync(e.Path, limits.MaxItems - (files + dirs + links) + 1, ct);
                    var safe = Safe(l, out var odd);
                    foreach (var c in safe) await Walk(c, depth + 1);
                    links += odd; Check();                                                   // forged names: counted like special files, never used
                    if (l.Truncated) throw new FileRuleException("too_many_items", "Too many entries.");
                    break;
                case RemoteKind.File: files++; bytes += e.Size; Check(); break;
                default: links++; Check(); break;
            }
        }
        foreach (var p in paths)
            await Walk(await s.StatAsync(p, follow: false, ct) ?? throw new RemoteFileException(RemoteFileError.NotFound, "Path not found."), 0);
        if (checkBytes && bytes > limits.MaxBytes) throw new FileRuleException("too_large", "Too large.");
        return new TreeCount(files, dirs, links, bytes);
    }

    // ---------- writing ----------

    /// <summary>The temporary name next to the target; the suffix ".part" shows what a leftover was.</summary>
    internal static string TempName(string finalPath) => RemotePath.Join(RemotePath.Parent(finalPath), ".files-" + Guid.NewGuid().ToString("N")[..12] + ".part");

    /// <summary>
    /// Writes <paramref name="source"/> to <paramref name="finalPath"/>: first under a temporary name in the same folder (new, never overwritten), then a rename. When the target exists and <paramref name="overwrite"/> is false it is
    /// <see cref="RemoteFileError.Exists"/> (before the first byte). More than <paramref name="maxBytes"/> aborts and cleans up. Returns the bytes written. <paramref name="last"/> is the last look, with the bytes written, right before the file gets its
    /// name: when it throws, the target stays as it is.
    /// </summary>
    public static Task<long> WriteAtomicAsync(IFileSession dst, string finalPath, Stream source, bool overwrite, long maxBytes, int bufferSize, Action<long>? onBytes, CancellationToken ct,
        Func<long, Task>? last = null, KeepFormer? keep = null) =>
        WriteAtomicAsync(dst, finalPath, source, overwrite, maxBytes, bufferSize, onBytes, existingKnown: false, existing: null, ct, last, keep);

    /// <summary>As above; with <paramref name="existingKnown"/> the caller already knows whether the target exists (<paramref name="existing"/>, from a folder list) and it is not looked up again.</summary>
    internal static async Task<long> WriteAtomicAsync(IFileSession dst, string finalPath, Stream source, bool overwrite, long maxBytes, int bufferSize, Action<long>? onBytes, bool existingKnown, RemoteEntry? existing, CancellationToken ct,
        Func<long, Task>? last = null, KeepFormer? keep = null)
    {
        if (!existingKnown) existing = await dst.StatAsync(finalPath, follow: false, ct);
        if (existing is not null)
        {
            if (existing.Kind == RemoteKind.Directory) throw new FileRuleException("type_mismatch", "There is a folder with this name at the target.");
            if (existing.Kind == RemoteKind.Link) throw new FileRuleException("target_is_link", "There is a link with this name at the target; it is never replaced.");
            if (!overwrite) throw new RemoteFileException(RemoteFileError.Exists, "This path exists.");
        }
        var temp = TempName(finalPath);
        long written = 0;
        try
        {
            await using (var w = await dst.CreateAsync(temp, ct))
            {
                var buffer = new byte[bufferSize];
                int n;
                while ((n = await source.ReadAsync(buffer.AsMemory(), ct)) > 0)
                {
                    written += n;
                    if (written > maxBytes) throw new FileRuleException("too_large", "The file is too large.");
                    await w.WriteAsync(buffer.AsMemory(0, n), ct);
                    onBytes?.Invoke(n);
                }
                await w.FlushAsync(ct);
            }
            // Did everything arrive? A place that silently writes less must not replace the file
            if ((await dst.StatAsync(temp, follow: false, ct))?.Size != written) throw new RemoteFileException(RemoteFileError.Failed, "The file arrived incomplete.");
            if (last is not null) await last(written);
            if (overwrite && keep is not null) await TakeNameAsync(dst, finalPath, keep, over => dst.RenameAsync(temp, finalPath, over, fromIsLink: false, ct), ct);
            else await dst.RenameAsync(temp, finalPath, overwrite, fromIsLink: false, ct);
            return written;
        }
        catch
        {
            await CleanUpAsync(dst, temp);
            throw;
        }
    }

    /// <summary>Gives a new file a name that another one may have: that one is looked at now, not as an older list saw it, and kept first (<paramref name="keep"/>); a name that is free is taken without replacing, so nothing that comes in between is lost.</summary>
    private static async Task TakeNameAsync(IFileSession dst, string path, KeepFormer keep, Func<bool, Task> take, CancellationToken ct)
    {
        switch (await dst.StatAsync(path, follow: false, ct))
        {
            case null: await take(false); break;
            case { Kind: RemoteKind.File } former: await keep(former, take); break;
            case { Kind: RemoteKind.Directory }: throw new FileRuleException("type_mismatch", "There is a folder with this name at the target.");
            default: throw new FileRuleException("target_is_link", "There is a link with this name at the target; it is never replaced.");
        }
    }

    /// <summary>
    /// What a copy or a move of <paramref name="sources"/> into <paramref name="dstDir"/> would replace, for the question before it (decision 127): the files with a taken name, also inside folders that are merged, the first of them by name, and whether a folder is merged at all.
    /// </summary>
    public static async Task<(int Files, string? First, bool Merges)> TakenAsync(IFileSession src, IFileSession dst, IReadOnlyList<string> sources, string dstDir, bool sameHost, FileLimits limits, CancellationToken ct)
    {
        int files = 0, seen = 0;
        string? first = null;
        var merges = false;
        async Task<Dictionary<string, RemoteEntry>> Names(string dir) => Safe(await dst.ListForOperationAsync(dir, limits.MaxItems, ct), out _).DistinctBy(x => x.Name).ToDictionary(x => x.Name);
        async Task Look(RemoteEntry e, RemoteEntry there, int depth)
        {
            if (++seen > limits.MaxItems) throw new FileRuleException("too_many_items", "Too many entries.");
            if (e.Kind == RemoteKind.File || (depth == 0 && e.Kind == RemoteKind.Link && e.Resolved == RemoteKind.File)) { if (there.Kind == RemoteKind.File) { files++; first ??= e.Name; } return; }
            if (e.Kind != RemoteKind.Directory || there.Kind != RemoteKind.Directory || depth > limits.MaxDepth) return;
            merges = true;
            var names = await Names(there.Path);
            if (names.Count == 0) return;
            foreach (var c in Safe(await src.ListForOperationAsync(e.Path, limits.MaxItems, ct), out _)) if (names.TryGetValue(c.Name, out var t)) await Look(c, t, depth + 1);
        }
        var top = await Names(dstDir);
        foreach (var p in sources)
            if (!(sameHost && RemotePath.Parent(p) == dstDir) && top.TryGetValue(RemotePath.NameOf(p), out var there) && await src.StatAsync(p, follow: false, ct) is { } e) await Look(e, there, 0);
        return (files, first, merges);
    }

    private static async Task CleanUpAsync(IFileSession s, string path)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try { if (await s.StatAsync(path, follow: false, cts.Token) is not null) await s.DeleteFileAsync(path, isLink: false, cts.Token); }
        catch (Exception) { /* best effort; a leftover is called .files-*.part; on a machine it is visible, in an own place the sweep removes it */ }
    }

    // ---------- copy and move ----------

    /// <summary>What happened while copying, for the move after it: the source files that arrived safely and the source folders that were visited.</summary>
    private sealed class Tracker { public readonly List<(string Path, bool IsLink, Approved Was)> Files = []; public readonly List<string> Directories = []; public int Skipped; public Approved? Seen; }

    /// <summary>
    /// Copies <paramref name="sources"/> into the folder <paramref name="dstDir"/> (on <paramref name="dst"/>, which can be another place). Folders are merged, links and special files skipped (a link to a file at the top level is copied as that file),
    /// existing files never touched without <paramref name="overwrite"/> (top level: an error, deeper: skipped and counted). Same source and target (<paramref name="sameHost"/>): a folder into itself is refused.
    /// <paramref name="approve"/> (decision 110): the last look at each source, right before it; it throws when it is not what the person approved, and then only what it saw is copied: anything else is <c>changed</c> and ends the copy.
    /// </summary>
    public static Task<TransferResult> CopyAsync(IFileSession src, IFileSession dst, IReadOnlyList<string> sources, string dstDir, bool sameHost, bool overwrite, FileLimits limits, TransferProgress progress, CancellationToken ct,
        Func<RemoteEntry, Task<Approved>>? approve = null, KeepFormer? keep = null, string? newName = null, bool beside = false) =>
        RunCopyAsync(src, dst, sources, dstDir, sameHost, overwrite, limits, progress, null, approve, keep, ct, newName, beside);

    private static async Task<TransferResult> RunCopyAsync(IFileSession src, IFileSession dst, IReadOnlyList<string> sources, string dstDir, bool sameHost, bool overwrite, FileLimits limits, TransferProgress progress, Tracker? track, Func<RemoteEntry, Task<Approved>>? approve, KeepFormer? keep, CancellationToken ct, string? newName = null, bool beside = false)
    {
        var target = await dst.StatAsync(dstDir, follow: true, ct) ?? throw new RemoteFileException(RemoteFileError.NotFound, "The target folder does not exist.");
        if (target.Kind != RemoteKind.Directory) throw new RemoteFileException(RemoteFileError.NotADirectory, "The target is not a folder.");
        var entries = new List<RemoteEntry>();
        foreach (var p in sources)
        {
            var e = await src.StatAsync(p, follow: false, ct) ?? throw new RemoteFileException(RemoteFileError.NotFound, "Path not found.");
            if (sameHost && e.Kind == RemoteKind.Directory && RemotePath.IsInside(p, dstDir)) throw new FileRuleException("into_itself", "A folder cannot be copied into itself.");
            if (!beside && sameHost && RemotePath.Join(dstDir, newName ?? RemotePath.NameOf(p)) == p) throw new FileRuleException("same_place", "Source and target are the same folder.");
            entries.Add(e);
        }
        await progress.CheckAsync(ct);
        var count = await CountAsync(src, sources, limits, ct);
        // the whole of it, before the first byte (an own place keeps a reserve free on its disk)
        if (dst is ILocalFiles room) await room.EnsureRoomAsync(count.Bytes, ct);
        progress.SetTotals(count.Items, count.Bytes);

        var files = 0; var dirs = 0;
        Approved? seen = null;          // of the source that is being copied
        async Task Copy(RemoteEntry e, string dest, int depth, bool top, Dictionary<string, RemoteEntry>? parentNames = null)
        {
            ct.ThrowIfCancellationRequested();
            progress.Current = e.Name;
            switch (e.Kind)
            {
                case RemoteKind.Directory:
                    if (depth > limits.MaxDepth) throw new FileRuleException("too_deep", "The folder is nested too deep.");
                    var there = parentNames is null ? await dst.StatAsync(dest, follow: false, ct) : parentNames.GetValueOrDefault(e.Name);
                    Dictionary<string, RemoteEntry> names = [];
                    if (there is null) { await progress.CheckAsync(ct); await dst.CreateDirectoryAsync(dest, ct); }
                    else if (there.Kind != RemoteKind.Directory) throw new FileRuleException(there.Kind == RemoteKind.Link ? "target_is_link" : "type_mismatch", "There is a file or a link with this name at the target.");
                    else names = Safe(await dst.ListForOperationAsync(dest, limits.MaxItems, ct), out _).GroupBy(x => x.Name).ToDictionary(g => g.Key, g => g.First());        // once per folder, not per file
                    dirs++; progress.ItemDone(); track?.Directories.Add(e.Path);
                    var children = Safe(await src.ListForOperationAsync(e.Path, limits.MaxItems, ct), out var odd);
                    foreach (var c in children)
                    {
                        if (seen is not null && c.Kind is RemoteKind.File or RemoteKind.Directory && !seen.Holds(c)) throw Approved.Changed();
                        await Copy(c, RemotePath.Join(dest, c.Name), depth + 1, false, names);
                    }
                    for (var i = 0; i < odd; i++) { progress.Skip(); progress.ItemDone(); if (track is not null) track.Skipped++; }
                    break;
                case RemoteKind.File:
                case RemoteKind.Link when top && e.Resolved == RemoteKind.File:
                    var existing = parentNames is null ? await dst.StatAsync(dest, follow: false, ct) : parentNames.GetValueOrDefault(e.Name);
                    if (!top && !overwrite && existing is not null) { progress.SkipExisting(); progress.ItemDone(); if (track is not null) track.Skipped++; break; }
                    // looked at before the file is opened and once more when all of it was read: another file under this name in between never gets its name at the target
                    var held = seen;
                    if (held is not null && !await held.StillAsync(src, e.Path, ct)) throw Approved.Changed();
                    // for a move: the source as it is before it is read, compared before it is taken away
                    var was = track is null ? null : await src.StatAsync(e.Path, follow: false, ct) ?? throw new RemoteFileException(RemoteFileError.NotFound, "Path not found.");
                    await using (var r = await src.OpenReadAsync(e.Path, ct))
                        await WriteAtomicAsync(dst, dest, r, overwrite, limits.MaxBytes, limits.BufferSize, n =>
                        {
                            progress.AddBytes(n);
                            // The sum of the announced sizes was checked before; a place that announces less than it delivers must still not break the limit
                            if (progress.BytesDone > limits.MaxBytes) throw new FileRuleException("too_large", "The operation is too large.");
                        }, existingKnown: true, existing, ct, async written =>
                        {
                            if (held is not null && (!held.Fits(e, written) || !await held.StillAsync(src, e.Path, ct))) throw Approved.Changed();
                            await progress.CheckAsync(ct);
                        }, keep);
                    files++; progress.ItemDone(); track?.Files.Add((e.Path, e.Kind == RemoteKind.Link, new Approved("", was!, null, new HashSet<string>())));
                    break;
                default:
                    progress.Skip(); progress.ItemDone(); if (track is not null) track.Skipped++;
                    break;
            }
        }
        // pasted where it was copied from: the copy gets the next free number, "a (2).txt", and nothing is touched
        HashSet<string>? taken = null;
        async Task<string> Beside(RemoteEntry e)
        {
            taken ??= [.. Safe(await dst.ListForOperationAsync(dstDir, limits.MaxItems, ct), out _).Select(x => x.Name)];
            for (var n = 2; ; n++)
                if (Files.Trash.TrashBin.Numbered(e.Name, n, e.Kind == RemoteKind.Directory) is var free && taken.Add(free)) return free;
        }
        foreach (var e in entries)
        {
            var now = e;
            if (approve is not null)
            {
                now = await src.StatAsync(e.Path, follow: false, ct) ?? throw new RemoteFileException(RemoteFileError.NotFound, "Path not found.");
                seen = await approve(now);
                if (track is not null) track.Seen = seen;
            }
            var name = beside && sameHost && RemotePath.Join(dstDir, now.Name) == e.Path ? await Beside(now) : newName ?? now.Name;
            await Copy(now, RemotePath.Join(dstDir, name), 0, true);
        }
        return new TransferResult(files, dirs, progress.Skipped, progress.SkippedExisting);
    }

    /// <summary>
    /// Moves. In the same place it is a rename while the target is free (or a file may be replaced); otherwise, and across places, it copies and then deletes, and only what arrived safely: a link that the copy skipped stays where it was
    /// (its folder too). <paramref name="approve"/> as for a copy, looked right before the rename too; a source that changed after it was copied stays where it is and is counted as left.
    /// <paramref name="discard"/> (a source in an own place): what arrived goes to the recycle bin with it, not for good; the whole of what was moved as the one entry it is when nothing of it changed, else file by file.
    /// </summary>
    public static async Task<TransferResult> MoveAsync(IFileSession src, IFileSession dst, IReadOnlyList<string> sources, string dstDir, bool sameHost, bool overwrite, FileLimits limits, TransferProgress progress, CancellationToken ct,
        Func<RemoteEntry, Task<Approved>>? approve = null, KeepFormer? keep = null, string? newName = null, Func<RemoteEntry, Task>? discard = null)
    {
        var target = await dst.StatAsync(dstDir, follow: true, ct) ?? throw new RemoteFileException(RemoteFileError.NotFound, "The target folder does not exist.");
        if (target.Kind != RemoteKind.Directory) throw new RemoteFileException(RemoteFileError.NotADirectory, "The target is not a folder.");
        int files = 0, dirs = 0;
        progress.SetTotals(sources.Count, 0);
        // a taken name is found before the first one moves, so that "Replace?" can ask for all of them and the same step can run again (decision 126)
        if (!overwrite && sources.Count > 1)
        {
            var taken = Safe(await dst.ListForOperationAsync(dstDir, limits.MaxItems, ct), out _).ToDictionary(x => x.Name, x => x.Kind);
            if (sources.Any(p => (!sameHost || RemotePath.Parent(p) != dstDir) && taken.TryGetValue(RemotePath.NameOf(p), out var kind) && (sameHost || kind != RemoteKind.Directory))) throw new RemoteFileException(RemoteFileError.Exists, "This path exists.");
        }
        foreach (var p in sources)
        {
            ct.ThrowIfCancellationRequested();
            var e = await src.StatAsync(p, follow: false, ct) ?? throw new RemoteFileException(RemoteFileError.NotFound, "Path not found.");
            progress.Current = e.Name;
            var dest = RemotePath.Join(dstDir, newName ?? e.Name);
            if (sameHost)
            {
                if (p == dest || (newName is null && RemotePath.Parent(p) == dstDir)) throw new FileRuleException("same_place", "Source and target are the same folder.");
                if (e.Kind == RemoteKind.Directory && RemotePath.IsInside(p, dstDir)) throw new FileRuleException("into_itself", "A folder cannot be moved into itself.");
                var there = await dst.StatAsync(dest, follow: false, ct);
                if (there is not null && (there.Kind == RemoteKind.Link || e.Kind == RemoteKind.Link)) throw new FileRuleException("target_is_link", "A link is never replaced and never overwritten as a target.");
                var renamable = there is null || (overwrite && there.Kind != RemoteKind.Directory && e.Kind != RemoteKind.Directory);
                if (there is not null && !overwrite) throw new RemoteFileException(RemoteFileError.Exists, "This path exists.");
                if (renamable)
                {
                    if (approve is not null)
                    {
                        e = await src.StatAsync(p, follow: false, ct) ?? throw new RemoteFileException(RemoteFileError.NotFound, "Path not found.");
                        await approve(e);
                    }
                    await progress.CheckAsync(ct);
                    try
                    {
                        if (there is not null && keep is not null) await TakeNameAsync(dst, dest, keep, over => src.RenameAsync(p, dest, over, fromIsLink: false, ct), ct);
                        else await src.RenameAsync(p, dest, overwrite && there is not null, e.Kind == RemoteKind.Link, ct);
                        if (e.Kind == RemoteKind.Directory) dirs++; else files++; progress.ItemDone(); continue;
                    }
                    catch (RemoteFileException x) when (x.Error is RemoteFileError.Failed or RemoteFileError.OtherDevice) { /* for example another file system (a mount inside the place): copy, then delete the source after it arrived */ }
                }
            }
            var track = new Tracker();
            var r = await RunCopyAsync(src, dst, [p], dstDir, sameHost, overwrite, limits, progress, track, approve, keep, ct, newName);
            files += r.Files; dirs += r.Directories;
            // what is not as it was when it was read stays where it is, and is counted as left
            var gone = new List<(string Path, bool IsLink)>();
            foreach (var f in track.Files)
            {
                ct.ThrowIfCancellationRequested();
                if ((track.Seen is { } was && !await was.StillAsync(src, f.Path, ct)) || !await f.Was.StillAsync(src, f.Path, ct)) { progress.Leave(); continue; }
                gone.Add((f.Path, f.IsLink));
            }
            await progress.CheckAsync(ct);
            if (discard is not null && src is ILocalFiles local && await src.StatAsync(p, follow: false, ct) is { } top && gone.Count == track.Files.Count && track.Skipped == 0
                && (top.Kind != RemoteKind.Directory || local.TreeOf(p, limits.MaxItems + 1, limits.MaxDepth + 2, ct).Count == track.Files.Count + track.Directories.Count - 1))
            {
                await discard(top);          // nothing came to it or changed: one entry of the bin, as it was
                progress.ItemDone();
                continue;
            }
            foreach (var f in gone)
            {
                await progress.CheckAsync(ct);
                if (discard is null) await src.DeleteFileAsync(f.Path, f.IsLink, ct);
                else if (await src.StatAsync(f.Path, follow: false, ct) is { } now) await discard(now);
            }
            for (var i = track.Directories.Count - 1; i >= 0; i--)                  // the deepest first; a folder with something skipped stays (not empty)
            {
                try { await src.DeleteDirectoryAsync(track.Directories[i], ct); }
                catch (RemoteFileException x) when (x.Error is RemoteFileError.NotEmpty or RemoteFileError.Failed)
                {
                    progress.Skip();
                    // nothing was skipped by the copy and it is still not empty: something came into it, which stays and is said
                    if (track.Skipped == 0 && track.Seen is null) progress.Leave();
                }
            }
            progress.ItemDone();
        }
        return new TransferResult(files, dirs, progress.Skipped, progress.SkippedExisting);
    }

    // ---------- deleting ----------

    /// <summary>
    /// Deletes. A file or a link is removed (a link never takes its target), a folder only when empty, or with <paramref name="recursive"/> with its content (links inside go as links, never followed). Counted first: over the limit nothing happens.
    /// The path "/" is always refused. <paramref name="approve"/> (decision 110): the last look at each entry, right before it goes; it throws when that is not what the person approved. Then only what it saw goes, each file looked at once more: what came
    /// or changed since stays, with the folders it lies in, and is counted as left.
    /// </summary>
    public static async Task<TransferResult> DeleteAsync(IFileSession s, IReadOnlyList<string> paths, bool recursive, FileLimits limits, TransferProgress progress, CancellationToken ct,
        Func<RemoteEntry, Task<Approved>>? approve = null)
    {
        if (paths.Any(p => p == "/")) throw new FileRuleException("root_forbidden", "The root folder is never deleted.");
        var count = recursive ? await CountAsync(s, paths, limits, ct, checkBytes: false) : new TreeCount(paths.Count, 0, 0, 0);
        progress.SetTotals(count.Items, 0);
        int files = 0, dirs = 0;
        Approved? seen = null;
        bool Leave() { progress.Leave(); return false; }
        async Task<bool> Delete(RemoteEntry e, int depth)          // false: something of it stays, so its folder does too
        {
            ct.ThrowIfCancellationRequested();
            progress.Current = e.Name;
            if (e.Kind != RemoteKind.Directory)
            {
                if (seen is not null && !await seen.StillAsync(s, e.Path, ct)) return Leave();
                await s.DeleteFileAsync(e.Path, e.Kind == RemoteKind.Link, ct); files++; progress.ItemDone();
                return true;
            }
            if (seen is not null && !seen.Holds(e)) return Leave();                  // a folder that came since: nothing in it is looked at
            var all = true;
            if (recursive)
            {
                if (depth > limits.MaxDepth) throw new FileRuleException("too_deep", "The folder is nested too deep.");
                foreach (var c in Safe(await s.ListForOperationAsync(e.Path, limits.MaxItems, ct), out _)) all &= await Delete(c, depth + 1);      // a forged name stays: the folder is then "not empty"
            }
            if (!all) return false;
            try { await s.DeleteDirectoryAsync(e.Path, ct); }                        // not empty and not recursive: NotEmpty
            catch (RemoteFileException x) when (seen is not null && x.Error == RemoteFileError.NotEmpty) { return Leave(); }          // something came after the listing
            dirs++; progress.ItemDone();
            return true;
        }
        foreach (var p in paths)
        {
            var entry = await s.StatAsync(p, follow: false, ct) ?? throw new RemoteFileException(RemoteFileError.NotFound, "Path not found.");
            if (approve is not null) seen = await approve(entry);          // the last look, right before the entry goes
            await Delete(entry, 0);
        }
        return new TransferResult(files, dirs, 0, 0);
    }

    // ---------- preview ----------

    /// <summary>
    /// The first <see cref="FileLimits.MaxPreview"/> bytes of a file as UTF-8 text. When it is no text file (a NUL byte in the first 8 KiB or no valid UTF-8) <see cref="FileRuleException"/> "not_text" is thrown; a character cut at the end is no error.
    /// </summary>
    public static async Task<TextPreview> ReadTextAsync(IFileSession s, string path, FileLimits limits, CancellationToken ct)
    {
        var entry = await s.StatAsync(path, follow: true, ct) ?? throw new RemoteFileException(RemoteFileError.NotFound, "Path not found.");
        if (entry.Kind != RemoteKind.File) throw new FileRuleException("not_text", "This is not a file that can be shown as text.");
        await using var r = await s.OpenReadAsync(path, ct);
        var buffer = new byte[limits.MaxPreview + 1];
        var total = 0;
        while (total < buffer.Length)
        {
            var n = await r.ReadAsync(buffer.AsMemory(total), ct);
            if (n == 0) break;
            total += n;
        }
        var truncated = total > limits.MaxPreview;
        var length = (int)Math.Min(total, limits.MaxPreview);
        if (buffer.AsSpan(0, Math.Min(length, 8192)).Contains((byte)0)) throw new FileRuleException("not_text", "This is not a text file.");
        if (truncated) while (length > 0 && (buffer[length] & 0xC0) == 0x80) length--;               // do not cut inside a character: the first byte left out must not be a continuation
        try { return new TextPreview(new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(buffer, 0, length), truncated, entry.Size); }
        catch (DecoderFallbackException) { throw new FileRuleException("not_text", "This is not a text file."); }
    }
}
