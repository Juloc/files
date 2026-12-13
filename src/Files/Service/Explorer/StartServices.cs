using Base.Core;
using Base.Service;

namespace Files.Explorer;

/// <summary>
/// The places as drives for the start page (decision 24, UI rule E5): free and total bytes per place. The own places (My files, Shared) live in the data folder, so they report the file system that holds it; a machine reports what
/// <see cref="IHostFiles.UsageAsync"/> knows (nothing, until a machine part gives it). The size the own places use themselves (decision 65) is walked by <see cref="FolderSize"/> (links not followed, capped, kept 60 s); a machine's own size is not counted. A place that cannot be asked is listed without numbers.
/// </summary>
[NoTool("the explorer is the person's own window on machines, not a tool (decision 9)")]
public sealed class ReadUsage(PlaceAccess access, IHostFiles hosts, LocalRoots roots, FolderSize sizes) : Service<None, IReadOnlyList<UsageView>>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<IReadOnlyList<UsageView>>> Run(Call<None> c)
    {
        var list = new List<UsageView>();
        foreach (var place in await access.PlacesAsync(c.UserId, c.Ct))
        {
            if (FilePlaces.IsLocal(place.Id)) { list.Add(Disk(place.Id, roots.DataDirectory) with { UsedBytes = await sizes.OfAsync(roots.FolderOf(place.Id, c.UserId), c.Ct) }); continue; }
            PlaceUsage? usage = null;
            try { usage = await hosts.UsageAsync(c.UserId, place.Id, c.Ct); }
            catch (Exception e) when (e is not OperationCanceledException) { /* a place that cannot answer is a drive without numbers */ }
            list.Add(new UsageView(place.Id, usage?.FreeBytes, usage?.TotalBytes, usage?.Line));
        }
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
[NoTool("the start page is the person's own view of the explorer (decision 9)")]
public sealed class ReadRecent(LocalRoots roots) : Service<None, IReadOnlyList<RecentView>>
{
    public const int Shown = 20;

    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<IReadOnlyList<RecentView>>> Run(Call<None> c)
    {
        var rows = await c.Sql.QueryAsync("select place_id, path, opened_at from files_recent where user_id = $1 order by opened_at desc limit $2",
            static r => new RecentView(r.GetString(0), r.GetString(1), r.GetFieldValue<DateTimeOffset>(2)), c.Ct, c.UserId, Shown);
        return rows.Where(r => Here(r, c.UserId)).ToList();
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
