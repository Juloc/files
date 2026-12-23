using Base.Core;
using Base.Service;
using Files.Explorer;

namespace Files.Trash;

/// <summary>What the three services of the recycle bin share: the place must be one of the app's own, and the session of it is a <see cref="LocalFiles"/>.</summary>
internal static class TrashPlaces
{
    public const int MaxIds = FileLimits.MaxNames;

    public static bool Bad(string? place) => !FilePlaces.IsLocal(place);

    public static Error? IdsError(Guid[]? ids)
    {
        var v = new Validator();
        if (ids is not { Length: > 0 and <= MaxIds }) v.Fail("ids", Validator.OutOfRange);
        return v.Error;
    }
}

/// <summary>
/// The recycle bin of one local place (decision 47): My files shows the person's own items, Shared everybody's (anybody may write Shared). Newest first, at most 1000 (the screen); each item says when the sweep removes it (30 days after the delete). A machine has no
/// bin (<c>trash_place</c>). Counted with the listings (240 a minute).
/// </summary>
[Tool(Main = true)]
public sealed class ListTrash(PlaceAccess access, TrashBin bin) : Service<TrashQuery, IReadOnlyList<TrashView>>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ForeignText = true, ReadsOnly = true };

    protected override async ValueTask<Result<IReadOnlyList<TrashView>>> Run(Call<TrashQuery> c)
    {
        if (!access.Within(c.UserId, "list", 240)) return FileErrors.Of("rate_limited");
        if (TrashPlaces.Bad(c.In.Place)) return FileErrors.Of("trash_place");
        var released = await access.ReleasedAsync(c.Caller, c.Ct);
        if (released is not null && !released.On(c.In.Place)) return FileErrors.Of("not_released");
        var rows = await bin.ListAsync(c.UserId, c.In.Place!, c.Ct);
        if (released is not null) rows.RemoveAll(r => !released.Covers(r.PlaceId, r.Path));
        var views = rows.Select(r => new TrashView(r.Id, r.Name, r.Path, r.IsDir, r.Size, r.DeletedAt, r.DeletedAt + TrashBin.Keep)).ToList();
        return PlaceAccess.IsAi(c.Caller) ? Files.Tools.AiAnswer.Page(views, c.In.From).Items.ToList() : views;
    }
}

/// <summary>
/// Brings items back from the bin to their old path (the "Undo" of a delete). A name that is taken now gets " (2)" before the extension; a folder that is gone is made again. Only the person's own "mine" items and the "shared" ones can be named: an id of another
/// person's bin counts as not there. Items that cannot come back are counted in <c>Missing</c>, and when some came back and one failed the answer carries the code of the first failure in <c>Error</c> (what was restored is never hidden by it); when none can, the answer is the error of the first (<c>invalid_path</c> for a forged row, <c>trash_lost</c> when the bytes are gone, <c>not_found</c> for ids nobody has).
/// A restore needs no new proof: it only gives back what the person had.
/// </summary>
[NoTool("the AI's tool is Files.Tools.RestoreTrash, which can be undone (decision 92)")]
public sealed class RestoreTrash(PlaceAccess access, TrashBin bin) : Service<TrashIds, RestoreResult>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override Error? Validate(TrashIds i) => TrashPlaces.IdsError(i.Ids);

    protected override async ValueTask<Result<RestoreResult>> Run(Call<TrashIds> c) => await ForAsync(c.Caller, c.In, c.Ct);

    /// <summary>The same step for the browser and for the AI's tool in <c>Files.Tools</c>.</summary>
    internal async Task<Result<RestoreResult>> ForAsync(Caller caller, TrashIds i, CancellationToken ct)
    {
        var user = caller.UserId;
        if (!access.Within(user, "write", 120)) return FileErrors.Of("rate_limited");
        var released = await access.ReleasedAsync(caller, ct);
        if (released is { Any: false }) return FileErrors.Of("not_released");
        var rows = await bin.FindAsync(user, i.Ids!, ct);
        if (rows.Count == 0) return FileErrors.Of("not_found");
        if (released is not null && !rows.All(r => released.Covers(r.PlaceId, r.Path))) return FileErrors.Of("not_released");          // decision 93
        var done = new List<RestoredItem>();
        Error? first = null;
        foreach (var row in rows)
        {
            OpenedPlace opened;
            try { opened = await access.OpenForAsync(caller, row.PlaceId, null, null, ct); }
            catch (Exception e) when (e is not OperationCanceledException) { first ??= FileErrors.Of(e); continue; }
            await using var session = opened.Session;
            var place = opened.Place;
            if (await access.StartedAsync(user, place, "restore", row.Path, 1) is { } stopped) return stopped;
            try
            {
                var path = await bin.RestoreAsync((ILocalFiles)session, user, row, ct);
                await access.AuditAsync(user, place, "restore", path, "ok", null, 1);
                done.Add(new RestoredItem(row.Id, row.PlaceId, path));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                await access.AuditAsync(user, place, "restore", row.Path, "failed", FileErrors.Code(e));
                first ??= FileErrors.Of(e);
            }
        }
        if (done.Count == 0) return first ?? FileErrors.Of("not_found");
        return new RestoreResult(done, i.Ids!.Distinct().Count() - done.Count, first?.Code);
    }
}

/// <summary>
/// Removes items from the bin for good: the ones named by id, or with <c>All</c> everything the person sees in one place ("empty the bin"). Nothing can bring them back, so the page asks first (a question, no step-up, decision 72).
/// The answer is the number removed. The history says so (a line <c>purge</c>, never a name list beyond the first).
/// </summary>
[NoTool("the AI's tool is Files.Tools.DeleteForever, by ids only, so the question names every item (decision 92)")]
public sealed class DeleteForever(PlaceAccess access, TrashBin bin) : Service<TrashPurge, int>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override Error? Validate(TrashPurge i)
    {
        if (i.All)
        {
            var v = new Validator();
            if (TrashPlaces.Bad(i.Place)) v.Fail("place", Validator.NotValid);
            return v.Error;
        }
        return TrashPlaces.IdsError(i.Ids);
    }

    protected override async ValueTask<Result<int>> Run(Call<TrashPurge> c) => await ForAsync(c.Caller, c.In, c.Ct);

    /// <summary>The same step for the browser and for the AI's tool in <c>Files.Tools</c>.</summary>
    internal async Task<Result<int>> ForAsync(Caller caller, TrashPurge i, CancellationToken ct, IReadOnlyDictionary<Guid, string>? versions = null)
    {
        var user = caller.UserId;
        if (!access.Within(user, "write", 120)) return FileErrors.Of("rate_limited");
        var released = await access.ReleasedAsync(caller, ct);
        if (released is { Any: false }) return FileErrors.Of("not_released");
        var rows = i.All ? await bin.ListAsync(user, i.Place!, ct) : await bin.FindAsync(user, i.Ids!, ct);
        if (rows.Count == 0) return i.All ? 0 : FileErrors.Of("not_found");
        if (released is not null && (i.All || !rows.All(r => released.Covers(r.PlaceId, r.Path)))) return FileErrors.Of("not_released");          // decision 93; "empty the bin" stays the person's
        // what the person approved for the AI: the items they saw, and no other (decision 96)
        if (versions is not null && rows.Any(r => versions.GetValueOrDefault(r.Id) != Files.Tools.AiVersion.Of(r))) return FileErrors.Of("changed");
        foreach (var group in rows.GroupBy(r => r.PlaceId))
        {
            var place = new FilePlace(group.Key, group.Key == FilePlaces.MineId ? PlaceAccess.MineName : PlaceAccess.SharedName);
            if (await access.StartedAsync(user, place, "purge", group.First().Path, group.Count()) is { } stopped) return stopped;
        }
        // "All" goes on in batches until the place is empty (the first batch above only names the history line)
        var (n, tried) = i.All ? await bin.PurgeAllAsync(user, i.Place!, ct) : (await bin.PurgeAsync(user, rows, ct), rows.Count);
        foreach (var group in rows.GroupBy(r => r.PlaceId))
        {
            var place = new FilePlace(group.Key, group.Key == FilePlaces.MineId ? PlaceAccess.MineName : PlaceAccess.SharedName);
            await access.AuditAsync(user, place, "purge", group.First().Path, n == tried ? "ok" : "failed", null, i.All ? tried : group.Count());
        }
        return n;
    }
}
