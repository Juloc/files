using Base.Data;
using Files.Explorer;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Files.Trash;

/// <summary>
/// The recycle bin of the app's own places (decision 47, table <c>files_trash</c>, migration 005). An item goes to <c>BASE_DATA/trash/&lt;place&gt;/&lt;id&gt;/&lt;name&gt;</c> by a rename (the same file system as the places, so it costs nothing, however big);
/// the move itself is <see cref="LocalFiles.MoveToTrashAsync"/>, which keeps every promise of <see cref="FileBrowser"/> (nothing outside the root, links as links). Who sees an item: in "mine" only the person who deleted it, in "shared" everybody (DATA-03: every
/// statement names the person or the shared place). A path or name of a row is never trusted: it goes through <see cref="RemotePath"/> and the browser again on the way back, so a forged row cannot reach outside the folder.
/// </summary>
public sealed class TrashBin(LocalRoots roots, NpgsqlDataSource db, TimeProvider clock, ILogger<TrashBin> log)
{
    public static readonly TimeSpan Keep = TimeSpan.FromDays(30);

    private string Root => Path.Combine(roots.DataDirectory, "trash");

    /// <summary>The folder of one item; only the app's two own places have a bin.</summary>
    private string Folder(string placeId, Guid id) =>
        FilePlaces.IsLocal(placeId) ? Path.Combine(Root, placeId, id.ToString("N")) : throw new FileRuleException("trash_place", "This place has no recycle bin.");

    private const string Columns = "id, user_id, place_id, path, name, is_dir, size, deleted_at";

    private static TrashRow Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetBoolean(5), r.GetInt64(6), r.GetFieldValue<DateTimeOffset>(7));

    /// <summary>The visible rows of a place: the person's own in "mine", all in "shared"; newest first.</summary>
    public Task<List<TrashRow>> ListAsync(Guid user, string placeId, CancellationToken ct) =>
        db.QueryAsync($"select {Columns} from files_trash where place_id = $1 and (place_id = 'shared' or user_id = $2) order by deleted_at desc, id limit 1000", Read, ct, placeId, user);

    /// <summary>The rows among <paramref name="ids"/> that this person may see (their own "mine" items, any "shared" item).</summary>
    public Task<List<TrashRow>> FindAsync(Guid user, IEnumerable<Guid> ids, CancellationToken ct) =>
        db.QueryAsync($"select {Columns} from files_trash where id = any($1) and (place_id = 'shared' or (place_id = 'mine' and user_id = $2)) order by deleted_at, id", Read, ct, ids.Distinct().ToArray(), user);

    /// <summary>Where the bytes of an item lie, for a caller that compares them; null when they are gone or the row does not hold a clean name.</summary>
    public string? BytesOf(TrashRow row)
    {
        if (!RemotePath.SafeSegment(row.Name)) return null;
        var dir = Folder(row.PlaceId, row.Id);
        var item = Path.Combine(dir, row.Name);
        return Inside(dir) && File.Exists(item) && new FileInfo(item).LinkTarget is null ? item : null;
    }

    /// <summary>Moves one entry of a place to the bin and writes its row; the id of the item. The row is written first and goes again when the move fails, so no byte is ever in the bin without a row.</summary>
    public async Task<Guid> TrashAsync(ILocalFiles files, Guid user, string placeId, string path, RemoteEntry entry, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        var dir = Folder(placeId, id);
        Directory.CreateDirectory(dir);
        var isDir = entry.Kind == RemoteKind.Directory;
        await db.ExecAsync("insert into files_trash (id, user_id, place_id, path, name, is_dir, size, deleted_at) values ($1, $2, $3, $4, $5, $6, $7, $8)", ct, id, user, placeId, path, entry.Name, isDir, isDir ? 0L : entry.Size, clock.GetUtcNow());
        var item = Path.Combine(dir, entry.Name);
        try { await files.MoveToTrashAsync(path, item, ct); }
        catch
        {
            await db.ExecAsync("delete from files_trash where id = $1 and user_id = $2", CancellationToken.None, id, user);
            try { Directory.Delete(dir); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* an empty folder left behind: the sweep of the next restart does not know it, but it holds nothing */ }
            throw;
        }
        if (isDir) await db.ExecAsync("update files_trash set size = $2 where id = $1 and user_id = $3", CancellationToken.None, id, SizeOf(item), user);
        return id;
    }

    /// <summary>The bytes of the files below a folder of the bin (links are not followed; at most 100 000 entries are counted).</summary>
    private static long SizeOf(string folder)
    {
        long sum = 0;
        var n = 0;
        try
        {
            foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                sum += f.Length;
                if (++n >= 100_000) break;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the size is for the list only */ }
        return sum;
    }

    /// <summary>
    /// Brings one item back to its path in <paramref name="files"/> (its place, opened for this person). A taken name gets " (2)", " (3)" and so on in front of the extension; missing parents are made. Throws <see cref="FileRuleException"/> <c>invalid_path</c>
    /// for a row that does not hold a clean path or name, <c>trash_lost</c> when the bytes are gone (the row goes then). Returns the path it has now.
    /// </summary>
    public async Task<string> RestoreAsync(ILocalFiles files, Guid user, TrashRow row, CancellationToken ct)
    {
        var path = RemotePath.Normalize(row.Path, null);
        if (path is null || path == "/" || !RemotePath.SafeSegment(row.Name)) throw new FileRuleException("invalid_path", "The stored path is not valid.");
        var dir = Folder(row.PlaceId, row.Id);
        if (!Inside(dir)) throw new FileRuleException("invalid_path", "The stored path is not valid.");
        var item = Path.Combine(dir, row.Name);
        if (!(File.Exists(item) || Directory.Exists(item) || new FileInfo(item).LinkTarget is not null))
        {
            await db.ExecAsync("delete from files_trash where id = $1 and (place_id = 'shared' or user_id = $2)", ct, row.Id, user);
            throw new FileRuleException("trash_lost", "The item is no longer in the recycle bin.");
        }
        var parent = RemotePath.Parent(path);
        var name = RemotePath.NameOf(path);
        string? target = null;
        for (var n = 1; n <= 100 && target is null; n++)
        {
            var candidate = RemotePath.Join(parent, n == 1 ? name : Numbered(name, n, row.IsDir));
            try { await files.MoveFromTrashAsync(item, candidate, ct); target = candidate; }
            catch (RemoteFileException e) when (e.Error == RemoteFileError.Exists) { /* the name is taken: the next one */ }
        }
        if (target is null) throw new RemoteFileException(RemoteFileError.Exists, "This path exists.");
        await db.ExecAsync("delete from files_trash where id = $1 and (place_id = 'shared' or user_id = $2)", CancellationToken.None, row.Id, user);
        try { Directory.Delete(dir); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogWarning("An empty recycle bin folder could not be removed ({Type})", e.GetType().Name); }
        return target;
    }

    /// <summary>"name (2).ext" for a file, "name (2)" for a folder.</summary>
    public static string Numbered(string name, int n, bool isDir)
    {
        var ext = isDir || name.LastIndexOf('.') <= 0 ? "" : Path.GetExtension(name);      // a dot file (".env") has no extension: ".env (2)"
        return $"{name[..^ext.Length]} ({n}){ext}";
    }

    /// <summary>The folder really lies inside the bin (no link on the way points elsewhere).</summary>
    private bool Inside(string dir)
    {
        var real = FileBrowser.RealPath(Path.GetFullPath(dir));
        var root = FileBrowser.RealPath(Path.GetFullPath(Root));
        return real is not null && root is not null && real.StartsWith(root + "/", StringComparison.Ordinal);
    }

    /// <summary>
    /// Removes the items for good: the bytes first, then the row (a failure keeps the row, so the item can be tried again). The number removed; the ids that failed go to <paramref name="failed"/>. <paramref name="user"/> is the person who asks (the row is
    /// theirs, or in Shared); null for the sweep, which goes by the date.
    /// </summary>
    public async Task<int> PurgeAsync(Guid? user, IEnumerable<TrashRow> rows, CancellationToken ct, List<Guid>? failed = null)
    {
        var n = 0;
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var dir = Folder(row.PlaceId, row.Id);
                if (Directory.Exists(dir) && Inside(dir)) Directory.Delete(dir, recursive: true);
                await db.ExecAsync("delete from files_trash where id = $1 and ($2::uuid is null or place_id = 'shared' or user_id = $2)", ct, row.Id, user);
                n++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FileRuleException)
            {
                failed?.Add(row.Id);
                log.LogError("A recycle bin item could not be removed ({Type})", e.GetType().Name);
            }
        }
        return n;
    }

    /// <summary>Whether a person has something of their own in the bin; asked at once (base's question about a deleted person cannot wait).</summary>
    public bool HasOwn(Guid user)
    {
        using var cmd = db.CreateCommand("select exists (select 1 from files_trash where place_id = 'mine' and user_id = $1)");
        cmd.Parameters.Add(new NpgsqlParameter { Value = user });
        return cmd.ExecuteScalar() is true;
    }

    /// <summary>
    /// Takes the own bin of a person who is gone out of the bin and into <paramref name="folder"/> of <paramref name="to"/>, as plain files (a taken name gets a number); the number of items that could not be moved: they stay in the bin until their 30 days are over.
    /// </summary>
    public async Task<int> HandOverAsync(Guid gone, FileBrowser to, string folder, CancellationToken ct)
    {
        var rows = await db.QueryAsync($"select {Columns} from files_trash where place_id = 'mine' and user_id = $1 order by deleted_at, id", Read, ct, gone);
        var left = 0;
        foreach (var row in rows)
        {
            try
            {
                var dir = Folder(row.PlaceId, row.Id);
                if (!RemotePath.SafeSegment(row.Name) || !Inside(dir)) throw new FileRuleException("invalid_path", "The stored path is not valid.");
                to.MakeDirectories(folder);
                for (var n = 1; ; n++)
                {
                    try { to.MoveIn(Path.Combine(dir, row.Name), folder + "/" + (n == 1 ? row.Name : Numbered(row.Name, n, row.IsDir))); break; }
                    catch (RemoteFileException e) when (e.Error == RemoteFileError.Exists && n < 100) { /* the name is taken: the next one */ }
                }
                await db.ExecAsync("delete from files_trash where id = $1", ct, row.Id);
                Directory.Delete(dir);
            }
            catch (Exception e) when (e is RemoteFileException or FileRuleException or IOException or UnauthorizedAccessException)
            {
                left++;
                log.LogError("A recycle bin item of a deleted person could not be handed over ({Type})", e.GetType().Name);
            }
        }
        return left;
    }

    /// <summary>
    /// Everything the person sees in one place, in batches of 1000 until none is left ("empty the bin" is all of it, however many rows). An item that cannot be removed is passed over (not asked again). The number removed and the number tried.
    /// </summary>
    public async Task<(int Purged, int Tried)> PurgeAllAsync(Guid user, string placeId, CancellationToken ct)
    {
        int purged = 0, tried = 0;
        var failed = new List<Guid>();
        while (true)
        {
            var rows = await db.QueryAsync($"select {Columns} from files_trash where place_id = $1 and (place_id = 'shared' or user_id = $2) and not (id = any($3)) order by deleted_at desc, id limit 1000", Read, ct, placeId, user, failed.ToArray());
            if (rows.Count == 0) return (purged, tried);
            tried += rows.Count;
            purged += await PurgeAsync(user, rows, ct, failed);
        }
    }

    /// <summary>
    /// The daily sweep: removes the items older than 30 days (and only those), whoever deleted them, and the folders of the bin that no row knows any more (a person who was removed leaves rows and bytes; a crash can leave bytes) once they are that old
    /// too. An item that cannot be removed is skipped for this run, so the younger ones behind it are still reached. The number removed.
    /// </summary>
    public async Task<int> SweepAsync(DateTimeOffset now, CancellationToken ct)
    {
        var total = 0;
        var failed = new List<Guid>();
        while (true)
        {
            var old = await db.QueryAsync($"select {Columns} from files_trash where deleted_at < $1 and not (id = any($2)) order by deleted_at, id limit 200", Read, ct, now - Keep, failed.ToArray());
            if (old.Count == 0) break;
            total += await PurgeAsync(null, old, ct, failed);
        }
        return total + await SweepStrayAsync(now, ct);
    }

    /// <summary>Folders of the bin without a row whose last change is older than 30 days: removed.</summary>
    private async Task<int> SweepStrayAsync(DateTimeOffset now, CancellationToken ct)
    {
        var n = 0;
        foreach (var place in new[] { FilePlaces.MineId, FilePlaces.SharedId })
        {
            var folder = Path.Combine(Root, place);
            if (!Directory.Exists(folder)) continue;
            foreach (var dir in Directory.EnumerateDirectories(folder))
            {
                ct.ThrowIfCancellationRequested();
                if (!Guid.TryParseExact(Path.GetFileName(dir), "N", out var id) || new DirectoryInfo(dir).LastWriteTimeUtc >= (now - Keep).UtcDateTime) continue;
                if (await db.ScalarAsync<long>("select count(*) from files_trash where id = $1", ct, id) > 0) continue;
                try { if (Inside(dir)) { Directory.Delete(dir, recursive: true); n++; } }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogError("A stray recycle bin folder could not be removed ({Type})", e.GetType().Name); }
            }
        }
        return n;
    }
}
