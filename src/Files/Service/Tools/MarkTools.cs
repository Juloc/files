using System.Text.Json.Nodes;
using Base.Core;
using Base.Service;
using Files.Explorer;
using Files.Trash;

namespace Files.Tools;

// Favourites, the way back out of the recycle bin and the end of a share link (decision 92), each only for what is released (decision 93).

/// <summary>Pins or unpins a favourite folder; the undo sets it back. A call that would change nothing says so.</summary>
[Tool]
public sealed class SetPin(PlaceAccess access, TimeProvider clock) : Service<PinArgs, AiDone>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { GoesOut = false, ForeignText = true, Undo = typeof(UndoFileChange) };

    protected override async ValueTask<Result<AiDone>> Run(Call<PinArgs> c)
    {
        if (!access.Within(c.UserId, "write", 120)) return FileErrors.Of("rate_limited");
        var path = RemotePath.Normalize(c.In.Path, null);
        if (path is null || string.IsNullOrEmpty(c.In.Place) || c.In.Place.Length > 64) return FileErrors.Of("invalid_path");
        if (await access.ReleaseRefusalAsync(c.Caller, c.Ct, (c.In.Place, path)) is { } closed) return closed;
        if (c.In.Pinned)          // a favourite is a folder that is there
        {
            try
            {
                var opened = await access.OpenForAsync(c.Caller, c.In.Place, null, null, c.Ct);
                await using var session = opened.Session;
                if (await session.StatAsync(path, follow: true, c.Ct) is not { } entry) return FileErrors.Of("not_found");
                if (entry.Kind != RemoteKind.Directory) return FileErrors.Of("not_a_directory");
            }
            catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        }
        var was = (await c.Tx.QueryAsync("select count(*) from files_pins where user_id = $1 and place_id = $2 and path = $3", static r => r.GetInt64(0), c.Ct, c.UserId, c.In.Place, path))[0] > 0;
        if (was == c.In.Pinned) return FileErrors.Of("unchanged");
        if (await Files.Explorer.SetPin.ApplyAsync(c.Tx, c.UserId, c.In.Place, path, c.In.Pinned, c.Ct) is { } refused) return refused;
        var id = await AiUndo.AddAsync(c.Tx, c.UserId, "pin", new UndoData(c.In.Place, Items: [new UndoItem(path, IsDir: true)], Before: was), clock.GetUtcNow(), c.Ct);
        AiUndo.Note(c, "update", "pin", path, new JsonObject { ["place"] = c.In.Place, ["path"] = path, ["pinned"] = was }, new JsonObject { ["place"] = c.In.Place, ["path"] = path, ["pinned"] = c.In.Pinned });
        return new AiDone(id, c.In.Place, path);
    }
}

/// <summary>Brings items back from the recycle bin; the undo puts them into it again.</summary>
[Tool]
public sealed class RestoreTrash(Files.Trash.RestoreTrash restore, PlaceAccess access, TimeProvider clock) : Service<TrashArgs, AiRestored>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { GoesOut = false, ForeignText = true, Undo = typeof(UndoFileChange) };

    protected override async ValueTask<Result<AiRestored>> Run(Call<TrashArgs> c)
    {
        if (c.In.Ids is not { Length: > 0 and <= ToolEntries.Max }) return FileErrors.Of("invalid_request");
        var done = await restore.ForAsync(c.Caller, new TrashIds(c.In.Ids), c.Ct);
        if (!done.Ok) return done.Error!;
        var items = new List<UndoItem>();
        foreach (var group in done.Value.Restored.GroupBy(r => r.Place))
        {
            var paths = group.Select(r => r.Path).ToList();
            var marks = await ToolEntries.MarksAsync(access, c.Caller, group.Key, paths, c.Ct);
            items.AddRange((await ToolEntries.LookAsync(access, c.Caller, group.Key, paths, c.Ct)).Select((x, n) => x with { Place = group.Key, Mark = marks[n] }));
        }
        var id = await AiUndo.AddAsync(c.Tx, c.UserId, "restore", new UndoData(Items: items), clock.GetUtcNow(), c.Ct);
        AiUndo.Note(c, "create", "bin", id.ToString("D"), null, new JsonObject { ["restored"] = new JsonArray([.. items.Take(20).Select(x => (JsonNode)x.Path)]) });
        return new AiRestored(id, done.Value.Restored, done.Value.Missing, done.Value.Error);
    }
}

/// <summary>Ends a share link at once. A new link would have another address, so there is no undo.</summary>
[Tool]
public sealed class EndLink(Files.Links.DeleteLink delete) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { GoesOut = false };          // it takes something back from outside

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        var done = await delete.ForAsync(c.Caller, c.In.ToString("D"), c.Ct);
        if (done.Ok) AiUndo.Note(c, "delete", "link", c.In.ToString("D"), null, null);
        return done;
    }
}
