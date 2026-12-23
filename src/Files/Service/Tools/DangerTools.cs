using System.Text.Json.Nodes;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Files.Connections;
using Files.Explorer;
using Files.Links;
using Files.Trash;
using Npgsql;

namespace Files.Tools;

// The steps that always ask (decision 92): deleting, removing for good, a public link and removing a machine are dangerous, so no tool is ever freed for them and a yes for a chat does not cover them. Each has a preview that names exactly what
// will happen: the names, how many, where, and whether it can be brought back.

/// <summary>Deletes entries: in My files and Shared into the recycle bin, on a machine for good.</summary>
[Tool(Main = true)]
public sealed class Delete(DeleteEntries delete, PlaceAccess access) : Service<DeleteArgs, DeleteStarted>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { GoesOut = false, ForeignText = true, Danger = Danger.Dangerous, Preview = typeof(PreviewDelete) };

    protected override async ValueTask<Result<DeleteStarted>> Run(Call<DeleteArgs> c)
    {
        if (ToolEntries.Paths(c.In.Paths) is not { } paths) return FileErrors.Of("invalid_path");
        // the step runs as a job that would only fail later: what is not there, a folder with content without recursive, or an entry that is another one now is said at once
        var given = c.In.Versions;
        var expected = given is null ? null : ToolEntries.Expected(c.In.Paths, given);
        if (given is not null && expected is null) return FileErrors.Of("invalid_request");
        try
        {
            var opened = await access.OpenForAsync(c.Caller, c.In.Place, null, null, c.Ct);
            await using var session = opened.Session;
            if (FilePlaces.IsReadOnly(opened.Place.Id)) return FileErrors.Of("read_only");
            var now = new List<string>();
            foreach (var path in paths)
            {
                if (await session.StatAsync(path, follow: false, c.Ct) is not { } entry) return FileErrors.Of("not_found");
                if (entry.Kind == RemoteKind.Directory && !c.In.Recursive && (await session.ListAsync(path, 1, c.Ct)).Entries.Count > 0) return FileErrors.Of("not_empty");
                now.Add(await AiVersion.OfAsync(session, path, entry, follow: false, c.Ct));
                if (expected is not null && expected[path] != now[^1]) return FileErrors.Of("changed");
            }
            if (expected is null) return ToolEntries.VersionNeeded(now);
        }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        var done = await delete.ForAsync(c.Caller, new DeleteInput(c.In.Place, paths, c.In.Recursive), c.Ct, expected, asked: true);
        if (done.Ok) AiUndo.Note(c, "delete", "file", paths[0], new JsonObject { ["place"] = c.In.Place, ["paths"] = new JsonArray([.. paths.Select(p => (JsonNode)p)]) }, null);
        return done;
    }
}

[NoTool("the preview of delete, shown with the question")]
public sealed class PreviewDelete(PlaceAccess access) : Service<DeleteArgs, AiPreview>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ReadsOnly = true };

    protected override async ValueTask<Result<AiPreview>> Run(Call<DeleteArgs> c)
    {
        if (ToolEntries.Paths(c.In.Paths) is not { } paths) return FileErrors.Of("invalid_path");
        try
        {
            var opened = await access.OpenForAsync(c.Caller, c.In.Place, null, null, c.Ct);
            await using var session = opened.Session;
            var place = opened.Place;
            if (FilePlaces.IsReadOnly(place.Id)) return FileErrors.Of("read_only");
            if (!FilePlaces.IsLocal(place.Id) && !(await access.Settings.ReadAsync(c.Ct)).Write) return FileErrors.Of("write_off");
            var count = await FileTransfer.CountAsync(session, paths, FileLimits.Default, c.Ct, checkBytes: false);
            var items = new List<AiPreviewItem>();
            foreach (var path in paths)
            {
                if (await session.StatAsync(path, follow: false, c.Ct) is not { } e) return FileErrors.Of("not_found");
                items.Add(new AiPreviewItem(e.Name, path, e.Kind == RemoteKind.Directory ? "folder" : "file", e.Kind == RemoteKind.Directory ? 0 : e.Size,
                    await AiVersion.OfAsync(session, path, e, follow: false, c.Ct)));
            }
            var bin = session is ILocalFiles;
            var note = (bin ? "They go to the recycle bin and can be brought back for 30 days (restore_trash). Share links of them end."
                            : "This place is a machine without a recycle bin: they are gone for good.")
                       + (count.Directories > 0 ? " A release for the AI of a deleted folder ends." : "")
                       + (!c.In.Recursive && count.Directories > 0 ? " Without recursive a folder with content is not deleted." : "");
            return new AiPreview("Delete", place.Name, items, items.Count, count.Files, count.Directories, count.Bytes, bin, note);
        }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
    }
}

/// <summary>Removes items of the recycle bin for good. By ids only, so the question names every one.</summary>
[Tool]
public sealed class DeleteForever(Files.Trash.DeleteForever forever, PlaceAccess access, TrashBin bin) : Service<PurgeArgs, AiPurged>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { GoesOut = false, ForeignText = true, Danger = Danger.Dangerous, NoUndo = true, Preview = typeof(PreviewDeleteForever) };

    protected override async ValueTask<Result<AiPurged>> Run(Call<PurgeArgs> c)
    {
        if (c.In.Ids is not { Length: > 0 and <= ToolEntries.Max }) return FileErrors.Of("invalid_request");
        Dictionary<Guid, string>? expected = null;
        if (c.In.Versions is { } given)
        {
            if (given.Length != c.In.Ids.Length || c.In.Ids.Distinct().Count() != c.In.Ids.Length) return FileErrors.Of("invalid_request");
            expected = c.In.Ids.Zip(given).ToDictionary(p => p.First, p => p.Second);
        }
        else
        {
            var released = await access.ReleasedAsync(c.Caller, c.Ct);
            if (released is { Any: false }) return FileErrors.Of("not_released");
            var rows = await bin.FindAsync(c.UserId, c.In.Ids, c.Ct);
            if (rows.Count == 0) return FileErrors.Of("not_found");
            if (released is not null && !rows.All(r => released.Covers(r.PlaceId, r.Path))) return FileErrors.Of("not_released");
            return ToolEntries.VersionNeeded(c.In.Ids.Select(id => rows.FirstOrDefault(r => r.Id == id) is { } row ? AiVersion.Of(row) : ""));
        }
        var done = await forever.ForAsync(c.Caller, new TrashPurge(null, c.In.Ids, All: false), c.Ct, expected);
        if (!done.Ok) return done.Error!;
        AiUndo.Note(c, "delete", "bin", c.In.Ids[0].ToString("D"), new JsonObject { ["items"] = done.Value }, null);
        return new AiPurged(done.Value);
    }
}

[NoTool("the preview of delete_forever, shown with the question")]
public sealed class PreviewDeleteForever(PlaceAccess access, TrashBin bin) : Service<PurgeArgs, AiPreview>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ReadsOnly = true };

    protected override async ValueTask<Result<AiPreview>> Run(Call<PurgeArgs> c)
    {
        if (c.In.Ids is not { Length: > 0 and <= ToolEntries.Max }) return FileErrors.Of("invalid_request");
        var released = await access.ReleasedAsync(c.Caller, c.Ct);
        if (released is { Any: false }) return FileErrors.Of("not_released");
        var rows = await bin.FindAsync(c.UserId, c.In.Ids, c.Ct);
        if (rows.Count == 0) return FileErrors.Of("not_found");
        if (released is not null && !rows.All(r => released.Covers(r.PlaceId, r.Path))) return FileErrors.Of("not_released");
        var items = rows.Select(r => new AiPreviewItem(r.Name, r.Path, r.IsDir ? "folder" : "file", r.Size, AiVersion.Of(r))).ToList();
        var places = string.Join(", ", rows.Select(r => r.PlaceId == FilePlaces.MineId ? PlaceAccess.MineName : PlaceAccess.SharedName).Distinct());
        return new AiPreview("Remove from the recycle bin for good", places, items, items.Count, rows.Count(r => !r.IsDir), rows.Count(r => r.IsDir), rows.Sum(r => r.Size), false,
            "They are removed for good and cannot be brought back.");
    }
}

/// <summary>
/// Makes a public link to one file: anybody with the address downloads it without an account. It goes outside, so it is dangerous and asked each time; end_link ends it. The address is answered whole (https and the app's own address), once.
/// </summary>
[Tool]
public sealed class CreateLink(Files.Links.CreateLink create, PlaceAccess access, PasskeySite site) : Service<LinkArgs, NewLink>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { ForeignText = true, GoesOut = true, Danger = Danger.Dangerous, Preview = typeof(PreviewCreateLink) };

    protected override Error? Validate(LinkArgs i) => LinkStore.DaysOk(i.Days) && RemotePath.Normalize(i.Path, null) is { Length: > 1 } ? null : FileErrors.Of("invalid_request");

    protected override async ValueTask<Result<NewLink>> Run(Call<LinkArgs> c)
    {
        if (c.In.Version is null)
        {
            if (!FilePlaces.IsLocal(c.In.Place)) return FileErrors.Of("link_place");
            var path = RemotePath.Normalize(c.In.Path, null)!;
            try
            {
                var opened = await access.OpenForAsync(c.Caller, c.In.Place, null, null, c.Ct);
                await using var session = opened.Session;
                if (await session.StatAsync(path, follow: true, c.Ct) is not { } e) return FileErrors.Of("not_found");
                if (e.Kind != RemoteKind.File) return FileErrors.Of("not_a_file");
                return ToolEntries.VersionNeeded([await AiVersion.OfAsync(session, path, e, follow: true, c.Ct)]);
            }
            catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        }
        var made = await create.ForAsync(c.Caller, new LinkInput(c.In.Place, c.In.Path, c.In.Days), c.Ct, c.In.Version);
        if (!made.Ok) return made.Error!;
        AiUndo.Note(c, "create", "link", made.Value.Id.ToString("D"), null, new JsonObject { ["place"] = c.In.Place, ["path"] = c.In.Path, ["days"] = c.In.Days });
        // the address the installation is known by; without that setting, the one this call came to
        var origin = site.Where?.Origin ?? (c.Client.Host is { } host ? (host.StartsWith("localhost", StringComparison.Ordinal) ? "http://" : "https://") + host : "");
        return made.Value with { Url = origin + made.Value.Url };
    }
}

[NoTool("the preview of create_link, shown with the question")]
public sealed class PreviewCreateLink(PlaceAccess access) : Service<LinkArgs, AiPreview>
{
    // a tool that goes out may not have a preview that calls elsewhere, so this one only reads
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<AiPreview>> Run(Call<LinkArgs> c)
    {
        if (RemotePath.Normalize(c.In.Path, null) is not { Length: > 1 } path || !LinkStore.DaysOk(c.In.Days)) return FileErrors.Of("invalid_request");
        if (!FilePlaces.IsLocal(c.In.Place)) return FileErrors.Of("link_place");
        try
        {
            var opened = await access.OpenForAsync(c.Caller, c.In.Place, null, null, c.Ct);
            await using var session = opened.Session;
            if (await session.StatAsync(path, follow: true, c.Ct) is not { } e) return FileErrors.Of("not_found");
            if (e.Kind != RemoteKind.File) return FileErrors.Of("not_a_file");
            return new AiPreview("Make a public link", opened.Place.Name, [new AiPreviewItem(RemotePath.NameOf(path), path, "file", e.Size, await AiVersion.OfAsync(session, path, e, follow: true, c.Ct))], 1, 1, 0, e.Size, true,
                $"Anybody who has the address can download this file without an account for {c.In.Days} day(s). end_link ends it at once; what was downloaded meanwhile stays out.");
        }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
    }
}

/// <summary>Removes a machine and what is remembered for it. Only for a machine released as a whole.</summary>
[Tool]
public sealed class RemoveMachine(Files.Connections.RemoveMachine remove, PlaceAccess access) : Service<MachineArgs, None>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { GoesOut = false, Danger = Danger.Dangerous, NoUndo = true, Preview = typeof(PreviewRemoveMachine) };

    protected override Error? Validate(MachineArgs i) => Files.Connections.RemoveMachine.Parse(i.Id) is null ? FileErrors.Of("invalid_request") : null;

    protected override async ValueTask<Result<None>> Run(Call<MachineArgs> c)
    {
        if (await access.ReleasedAsync(c.Caller, c.Ct) is { } released && !released.Whole(c.In.Id)) return FileErrors.Of("not_released");
        var done = await remove.ForAsync(c.Caller, c.In.Id, c.Ct);
        if (done.Ok) AiUndo.Note(c, "delete", "machine", c.In.Id, null, null);
        return done;
    }
}

[NoTool("the preview of remove_machine, shown with the question")]
public sealed class PreviewRemoveMachine(PlaceAccess access, NpgsqlDataSource db) : Service<MachineArgs, AiPreview>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ForeignText = true, ReadsOnly = true };

    protected override async ValueTask<Result<AiPreview>> Run(Call<MachineArgs> c)
    {
        if (Files.Connections.RemoveMachine.Parse(c.In.Id) is not { } key) return FileErrors.Of("invalid_request");
        if (await access.ReleasedAsync(c.Caller, c.Ct) is { } released && !released.Whole(c.In.Id)) return FileErrors.Of("not_released");
        var row = (await ConnectionStore.ListAsync(db, c.UserId, c.Ct)).FirstOrDefault(r => key.Host ? r.HostId == key.Id : r.Id == key.Id);
        if (row is null) return FileErrors.Of("connection_not_found");
        return new AiPreview("Remove a machine", row.Name, [new AiPreviewItem(row.Name, c.In.Id, "machine", 0)], 1, 0, 0, 0, false,
            row.HostId is null ? "The machine and its remembered sign-in are removed from Files; its files are not touched. It cannot be brought back: the person adds it again."
                               : "The remembered sign-in and machine key are forgotten; the machine stays in the list (it comes from JulOS). The person signs in again.");
    }
}
