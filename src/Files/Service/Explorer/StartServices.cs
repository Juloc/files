using Base.Core;
using Base.Service;

namespace Files.Explorer;

/// <summary>
/// The own places as drives for the start page (decision 24, UI rule E5): free and total bytes per place, the file system that holds the data folder. Only the own places (My files, Shared) are given here: the script asks each machine
/// by <c>/api/files/usage</c> (<see cref="ReadPlaceUsage"/>, decision 69), so a slow machine never holds up the start page (A4-1). The size the own places use themselves (decision 65) is walked by <see cref="FolderSize"/> (links not followed, capped, kept 60 s).
/// </summary>
[Tool]
public sealed class ReadUsage(LocalRoots roots, FolderSize sizes, PlaceAccess access) : Service<None, IReadOnlyList<UsageView>>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ReadsOnly = true };

    protected override async ValueTask<Result<IReadOnlyList<UsageView>>> Run(Call<None> c)
    {
        var released = await access.ReleasedAsync(c.Caller, c.Ct);
        if (released is { Any: false }) return FileErrors.Of("not_released");
        var list = new List<UsageView>();
        // the numbers of a whole place count what is not released too, so the AI gets them only for a place released as a whole (decision 93)
        foreach (var place in PlaceAccess.OwnPlaces.Where(p => released is null || released.Whole(p.Id)))
            list.Add(Disk(place.Id, roots.DataDirectory) with { UsedBytes = await sizes.OfAsync(roots.FolderOf(place.Id, c.UserId), c.Ct) });
        return list;
    }

    private static UsageView Disk(string place, string folder)
    {
        try { var d = new DriveInfo(Path.GetFullPath(folder)); return new UsageView(place, d.AvailableFreeSpace, d.TotalSize, null); }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return new UsageView(place, null, null, null); }
    }
}

/// <summary>
/// The files the person opened lately, newest first, one line per file, at most <see cref="Shown"/>. Only the person's own rows (DATA-03). A file of an own place that is gone (deleted into the bin, moved, renamed) is not listed: a cheap exists check
/// for the at most <see cref="Shown"/> rows. A machine is not asked (a call over the network per row is not cheap); opening such a row checks again.
/// </summary>
[Tool(Main = true)]
public sealed class ReadRecent(LocalRoots roots, PlaceAccess access) : Service<None, IReadOnlyList<RecentView>>
{
    public const int Shown = 20;

    public override ServiceInfo Info => new(Op.Read, Permissions.Session) { ForeignText = true };

    protected override async ValueTask<Result<IReadOnlyList<RecentView>>> Run(Call<None> c)
    {
        var rows = await c.Sql.QueryAsync("select place_id, path, opened_at from files_recent where user_id = $1 order by opened_at desc limit $2",
            static r => new RecentView(r.GetString(0), r.GetString(1), r.GetFieldValue<DateTimeOffset>(2)), c.Ct, c.UserId, Shown);
        var released = await access.ReleasedAsync(c.Caller, c.Ct);
        if (released is { Any: false }) return FileErrors.Of("not_released");
        return rows.Where(r => (released is null || released.Covers(r.Place, r.Path)) && Here(r, c.UserId)).ToList();
    }

    private bool Here(RecentView r, Guid userId)
    {
        if (!FilePlaces.IsLocal(r.Place)) return true;
        try { return (r.Place == FilePlaces.SharedId ? roots.Shared : roots.Mine(userId)).Lstat(r.Path) is { IsDirectory: false }; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }
}

/// <summary>
/// Notes that the person opened a file (the script says so when it opens one). Like a pin it is a memory, not a right: the list shows a name and opening it checks the place and the path again. Keeps the newest 40 per person.
/// </summary>
[NoTool("the start page is the person's own view of the explorer (decision 9)")]
public sealed class NoteOpened : Service<NoteOpenedInput, None>
{
    private const int Keep = 40;

    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override Error? Validate(NoteOpenedInput input)
    {
        var v = new Validator();
        if (string.IsNullOrEmpty(input.Place) || input.Place.Length > 64) v.Fail("place", Validator.NotValid);
        if (RemotePath.Normalize(input.Path, null) is not { Length: > 1 }) v.Fail("path", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<NoteOpenedInput> c)
    {
        var path = RemotePath.Normalize(c.In.Path, null)!;
        await c.Tx.ExecAsync("insert into files_recent (user_id, place_id, path) values ($1, $2, $3) on conflict (user_id, place_id, path) do update set opened_at = now()", c.Ct, c.UserId, c.In.Place, path);
        await c.Tx.ExecAsync("delete from files_recent where user_id = $1 and (place_id, path) not in (select place_id, path from files_recent where user_id = $1 order by opened_at desc limit $2)", c.Ct, c.UserId, Keep);
        return new None();
    }
}

/// <summary>
/// Used and free space of ONE machine place for the start page, so each machine is asked on its own and a slow one holds up no other (decision 69). It asks <see cref="IHostFiles.UsageAsync"/>, which never asks the person a question (no password, no key): any problem,
/// an unknown place, another person's place or an own place (the start list has those) is "no answer" (<c>null</c>). The answer, null too, is kept 60 seconds per person and place, so a page opened again does not open another session. Counted per person and minute (120).
/// </summary>
[Tool]
public sealed class ReadPlaceUsage(IHostFiles hosts, PlaceAccess access, UsageCache cache) : Service<string, UsageView?>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ReadsOnly = true };

    protected override async ValueTask<Result<UsageView?>> Run(Call<string> c)
    {
        using var person = PlaceAccess.PersonWrites(c.Caller);
        var place = c.In;
        if (string.IsNullOrEmpty(place) || place.Length > 64 || FilePlaces.IsLocal(place) || FilePlaces.IsDrive(place)) return (UsageView?)null;
        try
        {
            await access.EnsureNotRootForAiAsync(c.Caller, place, c.Ct);          // decision 73: never as root through the tool door
            if (await access.ReleasedAsync(c.Caller, c.Ct) is { } released && !released.Whole(place)) return FileErrors.Of("not_released");
            await access.EnsureAwakeForAiAsync(c.Caller, place, c.Ct);            // decision 92: a sleeping NAS is not touched
        }
        catch (PlaceProblem e) { return FileErrors.Of(e); }
        if (cache.TryGet(c.UserId, place, out var kept)) return kept;
        if (!access.Within(c.UserId, "usage", 120)) return (UsageView?)null;
        UsageView? view = null;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(c.Ct);
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            if (await hosts.UsageAsync(c.UserId, place, limit.Token) is { } usage) view = new UsageView(place, usage.FreeBytes, usage.TotalBytes, usage.Line);
        }
        catch (Exception e) when (e is not OperationCanceledException || !c.Ct.IsCancellationRequested) { /* a place that cannot answer is a drive without numbers */ }
        cache.Set(c.UserId, place, view);
        return view;
    }
}

/// <summary>What <see cref="ReadPlaceUsage"/> answered lately, per person and place (60 s, null answers too): in memory only, nothing about a place leaves its person.</summary>
public sealed class UsageCache(TimeProvider? time = null)
{
    public static readonly TimeSpan Kept = TimeSpan.FromSeconds(60);

    private const int MaxEntries = 2000;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid User, string Place), (DateTimeOffset At, UsageView? View)> _items = new();

    private DateTimeOffset Now => (time ?? TimeProvider.System).GetUtcNow();

    public bool TryGet(Guid user, string place, out UsageView? view)
    {
        view = null;
        if (!_items.TryGetValue((user, place), out var item) || Now - item.At >= Kept) return false;
        view = item.View;
        return true;
    }

    /// <summary>After a logon: what was answered before it no longer holds.</summary>
    public void Forget(Guid user, string place) => _items.TryRemove((user, place), out _);

    public void Set(Guid user, string place, UsageView? view)
    {
        var now = Now;
        if (_items.Count >= MaxEntries) foreach (var old in _items.Where(i => now - i.Value.At >= Kept).Select(i => i.Key).ToList()) _items.TryRemove(old, out _);
        if (_items.Count < MaxEntries) _items[(user, place)] = (now, view);
    }
}
