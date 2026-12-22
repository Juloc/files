using System.Text.Json.Nodes;
using Base.Core;
using Base.Service;
using Files.Explorer;

namespace Files.Tools;

// Rename, copy and move for the AI (decision 92): the explorer's own steps, but nothing is ever replaced or merged (the names must be free), so every one of them can be taken back exactly.

/// <summary>Renames an entry inside its folder; the undo renames it back.</summary>
[Tool]
public sealed class Rename(PlaceAccess access, RenameEntry rename, TimeProvider clock) : Service<RenameArgs, AiDone>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { Undo = typeof(UndoFileChange) };

    protected override async ValueTask<Result<AiDone>> Run(Call<RenameArgs> c)
    {
        var from = RemotePath.Normalize(c.In.Path, null);
        if (from is null || from == "/") return FileErrors.Of("invalid_path");
        var renamed = await rename.ForAsync(c.Caller, new RenameInput(c.In.Place, from, c.In.Name, Overwrite: false), c.Ct);
        if (!renamed.Ok) return renamed.Error!;
        var now = (await ToolEntries.LookAsync(access, c.Caller, c.In.Place, [renamed.Value], c.Ct))[0];
        var mark = (await ToolEntries.MarksAsync(access, c.Caller, c.In.Place, [renamed.Value], c.Ct))[0];
        var id = await AiUndo.AddAsync(c.Tx, c.UserId, "rename", new UndoData(c.In.Place, Items: [now with { From = from, Mark = mark }]), clock.GetUtcNow(), c.Ct);
        AiUndo.Note(c, "update", "file", renamed.Value, new JsonObject { ["place"] = c.In.Place, ["path"] = from }, new JsonObject { ["place"] = c.In.Place, ["path"] = renamed.Value });
        return new AiDone(id, c.In.Place, renamed.Value);
    }
}

/// <summary>Copies entries as a job; the undo puts the copies into the recycle bin (My files and Shared).</summary>
[Tool]
public sealed class Copy(PlaceAccess access, CopyEntries copy, TimeProvider clock) : Service<CopyArgs, AiJob>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { Undo = typeof(UndoFileChange) };

    protected override ValueTask<Result<AiJob>> Run(Call<CopyArgs> c) => CopyOrMove.RunAsync(c, access, copy, clock, move: false);
}

/// <summary>Moves entries as a job; the undo moves them back where they were.</summary>
[Tool(Main = true)]
public sealed class Move(PlaceAccess access, CopyEntries copy, TimeProvider clock) : Service<CopyArgs, AiJob>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { Undo = typeof(UndoFileChange) };

    protected override ValueTask<Result<AiJob>> Run(Call<CopyArgs> c) => CopyOrMove.RunAsync(c, access, copy, clock, move: true);
}

internal static class CopyOrMove
{
    public static async ValueTask<Result<AiJob>> RunAsync(Call<CopyArgs> c, PlaceAccess access, CopyEntries copy, TimeProvider clock, bool move)
    {
        if (ToolEntries.Paths(c.In.Paths) is not { } paths) return FileErrors.Of("invalid_path");
        var targetPlace = string.IsNullOrEmpty(c.In.TargetPlace) ? c.In.Place : c.In.TargetPlace;
        var dir = RemotePath.Normalize(c.In.TargetDir, null);
        if (dir is null) return FileErrors.Of("invalid_path");
        if (await access.ReleaseRefusalAsync(c.Caller, c.Ct, [.. paths.Select(p => ((string?)c.In.Place, (string?)p)), (targetPlace, dir)]) is { } closed) return closed;
        // what is there, and that every new name is free: nothing is replaced or merged, so the undo can tell what this step made
        List<UndoItem> items;
        try
        {
            items = await ToolEntries.LookAsync(access, c.Caller, c.In.Place, paths, c.Ct);
            if (items.Any(x => x.Size < 0)) return FileErrors.Of("not_found");
            await ToolEntries.LinksLeadInsideAsync(access, c.Caller, c.In.Place, paths, c.Ct);
            var targets = paths.Select(p => RemotePath.Join(dir, RemotePath.NameOf(p))).ToList();
            if (targets.Distinct(StringComparer.Ordinal).Count() != targets.Count) return FileErrors.Of("exists");
            if ((await ToolEntries.LookAsync(access, c.Caller, targetPlace, targets, c.Ct)).Any(x => x.Size >= 0)) return FileErrors.Of("exists");
            items = items.Select((x, n) => x with { Path = targets[n], From = x.Path }).ToList();
        }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        var started = await copy.ForAsync(c.Caller, new CopyInput(c.In.Place, paths, targetPlace, dir, move, Overwrite: false), c.Ct, marked: true);
        if (!started.Ok) return started.Error!;
        var action = move ? "move" : "copy";
        var data = new UndoData(c.In.Place, targetPlace, items, started.Value);
        var id = await AiUndo.AddAsync(c.Tx, c.UserId, action, data, clock.GetUtcNow(), c.Ct);
        AiUndo.Note(c, move ? "update" : "create", "file", id.ToString("D"), new JsonObject { ["place"] = c.In.Place, ["paths"] = new JsonArray([.. paths.Take(20).Select(p => (JsonNode)p)]) },
            new JsonObject { ["place"] = targetPlace, ["folder"] = dir, ["entries"] = paths.Length });
        return new AiJob(id, started.Value, targetPlace, items.Select(x => x.Path).ToList());
    }
}
