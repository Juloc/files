using Base.Core;
using Base.Service;
using Files.Explorer;
using Files.Trash;

namespace Files.Tools;

/// <summary>
/// Takes back one change of files an AI made (decision 92), by the id its answer had: base's "Undo" on "what my AI did" runs it as the person. It works only while what the AI made is still as it left it (<c>changed</c> otherwise), so it never
/// takes anything of the person's with it, and nothing is removed for good: in My files and Shared things go to the recycle bin, on a machine only what is certainly empty or unchanged goes. An error rolls the row back: it can be tried again.
/// </summary>
[Tool]
public sealed class UndoFileChange(PlaceAccess access, TrashBin bin, FileJobs jobs, CopyEntries copy, AiMarks marks) : Service<Guid, None>
{
    private const string Undo = "undo";

    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        if (!access.Within(c.UserId, "write", 120)) return FileErrors.Of("rate_limited");
        if (await AiUndo.TakeAsync(c.Tx, c.UserId, c.In, c.Ct) is not { } taken) return FileErrors.Of("nothing_to_undo");
        var (kind, data) = taken;
        // taking back on a machine is a change there like any other: without asking only in a release with "without asking" (decision 105)
        if (await access.AsksThereAsync(c.Caller, asked: false, c.Ct, Ends(kind, data)) is { } ask) return ask;
        try
        {
            var done = kind switch
            {
                "mkdir" => await FolderAsync(c, data),
                "create" => await FileAsync(c, data),
                "save" => await TextAsync(c, data),
                "rename" => await RenameAsync(c, data),
                "pin" => await PinAsync(c, data),
                "restore" => await BinAsync(c, data),
                "copy" => await CopyAsync(c, data),
                "move" => await MoveAsync(c, data),
                _ => FileErrors.Of("nothing_to_undo"),
            };
            if (done.Ok) AiUndo.Note(c, "update", "file", c.In.ToString("D"), null, new System.Text.Json.Nodes.JsonObject { ["undone"] = kind });
            return done.Ok ? new None() : done.Error!;
        }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
    }

    /// <summary>The ends an undo changes: what the step made goes, and what it renamed or moved goes back.</summary>
    private static (string? Place, string? Path)[] Ends(string kind, UndoData data) => kind switch
    {
        "mkdir" or "create" => [(data.Place, data.Items![0].Path)],
        "rename" => [(data.Place, data.Items![0].Path), (data.Place, data.Items[0].From)],
        "move" => [.. data.Items!.SelectMany(i => new[] { (data.TargetPlace, (string?)i.Path), (data.Place, i.From) })],
        _ => [],          // a copy on a machine is not taken back at all, everything else is in an own place
    };

    /// <summary>Opens the place of an undo for this caller and checks that it may be written to.</summary>
    private async Task<Result<OpenedPlace>> OpenAsync(Call<Guid> c, string? placeId, string action, string path)
    {
        var opened = await access.OpenForAsync(c.Caller, placeId, null, null, c.Ct);
        var config = await access.Settings.ReadAsync(c.Ct);
        if (await access.WriteGateAsync(c.UserId, opened.Place, config, action, path) is { } denied) { await opened.Session.DisposeAsync(); return denied; }
        return opened;
    }

    private async Task<Result<bool>> FolderAsync(Call<Guid> c, UndoData data)
    {
        var item = data.Items![0];
        var open = await OpenAsync(c, data.Place, "delete", item.Path);
        if (!open.Ok) return open.Error!;
        await using var session = open.Value.Session;
        var place = open.Value.Place;
        var entry = await session.StatAsync(item.Path, follow: false, c.Ct);
        if (entry is null) return FileErrors.Of("unchanged");
        if (entry.Kind != RemoteKind.Directory) return FileErrors.Of("changed");
        if ((await session.ListAsync(item.Path, 1, c.Ct)).Entries.Count > 0) return FileErrors.Of("not_empty");
        if (!await SameAsync(session, entry, item, c.Ct)) return FileErrors.Of("changed");
        return await RemoveAsync(c, session, place, entry, item.Path);
    }

    private async Task<Result<bool>> FileAsync(Call<Guid> c, UndoData data)
    {
        var item = data.Items![0];
        var open = await OpenAsync(c, data.Place, "delete", item.Path);
        if (!open.Ok) return open.Error!;
        await using var session = open.Value.Session;
        var place = open.Value.Place;
        var entry = await session.StatAsync(item.Path, follow: false, c.Ct);
        if (entry is null) return FileErrors.Of("unchanged");
        if (!await StillAsync(session, entry, item, c.Ct)) return FileErrors.Of("changed");
        return await RemoveAsync(c, session, place, entry, item.Path);
    }

    /// <summary>Takes away what the AI made: into the bin where there is one, else (a machine) removed, as it is certainly empty or exactly what the AI wrote.</summary>
    private async Task<Result<bool>> RemoveAsync(Call<Guid> c, IFileSession session, FilePlace place, RemoteEntry entry, string path)
    {
        if (await access.StartedAsync(c.UserId, place, "delete", path, 1) is { } stopped) return stopped;
        if (session is ILocalFiles local) await bin.TrashAsync(local, c.UserId, place.Id, path, entry, c.Ct);
        else if (entry.Kind == RemoteKind.Directory) await session.DeleteDirectoryAsync(path, c.Ct);
        else await session.DeleteFileAsync(path, isLink: false, c.Ct);
        await access.AuditAsync(c.UserId, place, "delete", path, "ok", Undo, 1);
        return true;
    }

    /// <summary>The entry is still the one the step left: its fingerprint is the one of then, for a folder that of its whole tree (decision 98). Without one, nothing is taken back.</summary>
    private static async Task<bool> SameAsync(IFileSession session, RemoteEntry? now, UndoItem item, CancellationToken ct) =>
        now is not null && item.Mark is not null && (now.Kind == RemoteKind.Directory) == item.IsDir && await AiVersion.MarkAsync(session, item.Path, ct) == item.Mark;

    /// <summary>The items of a copy or move, each with the fingerprint its job kept.</summary>
    private async Task<IReadOnlyList<UndoItem>> MarkedAsync(Call<Guid> c, UndoData data)
    {
        var kept = await marks.OfJobAsync(c.UserId, data.Job!.Value, c.Ct);
        return data.Items!.Select(i => i with { Mark = kept.GetValueOrDefault(i.Path) }).ToList();
    }

    private async Task<Result<bool>> RenameAsync(Call<Guid> c, UndoData data)
    {
        var item = data.Items![0];
        var open = await OpenAsync(c, data.Place, "rename", item.Path);
        if (!open.Ok) return open.Error!;
        await using var session = open.Value.Session;
        var place = open.Value.Place;
        var now = await session.StatAsync(item.Path, follow: false, c.Ct);
        if (now is null && await session.StatAsync(item.From!, follow: false, c.Ct) is not null) return FileErrors.Of("unchanged");
        if (!await SameAsync(session, now, item, c.Ct)) return FileErrors.Of("changed");
        if (await session.StatAsync(item.From!, follow: false, c.Ct) is not null) return FileErrors.Of("exists");
        var label = $"{item.Path} → {RemotePath.NameOf(item.From!)}";
        if (await access.StartedAsync(c.UserId, place, "rename", label, 1) is { } stopped) return stopped;
        await session.RenameAsync(item.Path, item.From!, overwrite: false, now!.Kind == RemoteKind.Link, c.Ct);
        await access.AuditAsync(c.UserId, place, "rename", label, "ok", Undo, 1);
        return true;
    }

    /// <summary>The copies go into the recycle bin. A machine has none, and nothing is removed for good by an undo.</summary>
    private async Task<Result<bool>> CopyAsync(Call<Guid> c, UndoData data)
    {
        if (jobs.Get(c.UserId, data.Job!.Value) is { Final: false }) return FileErrors.Of("busy");
        if (!FilePlaces.IsLocal(data.TargetPlace)) return FileErrors.Of("no_bin");
        var open = await OpenAsync(c, data.TargetPlace, "delete", data.Items![0].Path);
        if (!open.Ok) return open.Error!;
        await using var session = open.Value.Session;
        var place = open.Value.Place;
        var there = new List<(string Path, RemoteEntry Entry)>();
        foreach (var item in await MarkedAsync(c, data))
        {
            if (await session.StatAsync(item.Path, follow: false, c.Ct) is not { } now) continue;
            if (!await SameAsync(session, now, item, c.Ct)) return FileErrors.Of("changed");
            there.Add((item.Path, now));
        }
        if (there.Count == 0) return FileErrors.Of("unchanged");
        foreach (var (path, entry) in there)
        {
            if (await RemoveAsync(c, session, place, entry, path) is { Ok: false } failed) return failed.Error!;
        }
        return true;
    }

    /// <summary>Moves the entries back where they were: a rename inside one place, a job across places. Everything is looked at before anything moves.</summary>
    private async Task<Result<bool>> MoveAsync(Call<Guid> c, UndoData data)
    {
        if (jobs.Get(c.UserId, data.Job!.Value) is { Final: false }) return FileErrors.Of("busy");
        var same = data.Place == data.TargetPlace;
        var open = await OpenAsync(c, data.TargetPlace, "move", data.Items![0].Path);
        if (!open.Ok) return open.Error!;
        await using var now = open.Value.Session;
        OpenedPlace? other = null;
        if (!same)
        {
            var back = await OpenAsync(c, data.Place, "move", data.Items![0].From!);
            if (!back.Ok) return back.Error!;
            other = back.Value;
        }
        await using var former = other?.Session;
        var origin = former ?? now;
        var moving = new List<(UndoItem Item, RemoteEntry Entry)>();
        foreach (var item in await MarkedAsync(c, data))
        {
            var at = await now.StatAsync(item.Path, follow: false, c.Ct);
            var was = await origin.StatAsync(item.From!, follow: false, c.Ct);
            if (at is null && was is not null) continue;          // it never left
            if (was is not null || !await SameAsync(now, at, item, c.Ct)) return FileErrors.Of("changed");
            moving.Add((item, at!));
        }
        if (moving.Count == 0) return FileErrors.Of("unchanged");
        if (same)
        {
            foreach (var (item, entry) in moving)
            {
                var label = $"{item.Path} → {item.From}";
                if (await access.StartedAsync(c.UserId, open.Value.Place, "move", label, 1) is { } stopped) return stopped;
                await now.RenameAsync(item.Path, item.From!, overwrite: false, entry.Kind == RemoteKind.Link, c.Ct);
                await access.AuditAsync(c.UserId, open.Value.Place, "move", label, "ok", Undo, 1);
            }
            return true;
        }
        // across places the way back is a copy and a delete, so it runs as a job like the move did; one job for each folder the entries came from
        foreach (var group in moving.GroupBy(m => RemotePath.Parent(m.Item.From!)))
        {
            var started = await copy.ForAsync(c.Caller, new CopyInput(data.TargetPlace, group.Select(m => m.Item.Path).ToArray(), data.Place, group.Key, Move: true, Overwrite: false), c.Ct);
            if (!started.Ok) return started.Error!;
        }
        return true;
    }

    private async Task<Result<bool>> PinAsync(Call<Guid> c, UndoData data)
    {
        var item = data.Items![0];
        if (await access.ReleaseRefusalAsync(c.Caller, c.Ct, (data.Place, item.Path)) is { } closed) return closed;
        if (await Files.Explorer.SetPin.ApplyAsync(c.Tx, c.UserId, data.Place!, item.Path, data.Before == true, c.Ct) is { } refused) return refused;
        return true;
    }

    /// <summary>What was brought back goes into the bin again, when it is still what came back. Everything is looked at before anything goes.</summary>
    private async Task<Result<bool>> BinAsync(Call<Guid> c, UndoData data)
    {
        var moved = 0;
        foreach (var group in data.Items!.GroupBy(i => i.Place))
        {
            var open = await OpenAsync(c, group.Key, "delete", group.First().Path);
            if (!open.Ok) return open.Error!;
            await using var session = open.Value.Session;
            foreach (var item in group)
                if (await session.StatAsync(item.Path, follow: false, c.Ct) is { } there && !await SameAsync(session, there, item, c.Ct)) return FileErrors.Of("changed");
        }
        foreach (var group in data.Items!.GroupBy(i => i.Place))
        {
            var open = await OpenAsync(c, group.Key, "delete", group.First().Path);
            if (!open.Ok) return open.Error!;
            await using var session = open.Value.Session;
            foreach (var item in group)
            {
                if (await session.StatAsync(item.Path, follow: false, c.Ct) is not { } now) continue;
                if (await RemoveAsync(c, session, open.Value.Place, now, item.Path) is { Ok: false } failed) return failed.Error!;
                moved++;
            }
        }
        return moved > 0 ? true : FileErrors.Of("unchanged");
    }

    private static async Task<bool> StillAsync(IFileSession session, RemoteEntry entry, UndoItem item, CancellationToken ct) =>
        entry.Kind == RemoteKind.File && entry.Size <= FileLimits.Default.MaxPreview && await AiUndo.BytesAsync(session, item.Path, FileLimits.Default.MaxPreview, ct) is { } now && AiAnswer.VersionOf(now) == item.Hash;

    /// <summary>Brings back the former file out of the bin over the text the AI wrote: the AI's text goes aside first and is only removed once the former file stands again.</summary>
    private async Task<Result<bool>> TextAsync(Call<Guid> c, UndoData data)
    {
        var item = data.Items![0];
        var open = await OpenAsync(c, data.Place, "restore", item.Path);
        if (!open.Ok) return open.Error!;
        await using var session = open.Value.Session;
        var place = open.Value.Place;
        if (session is not ILocalFiles local) return FileErrors.Of("no_bin");
        var entry = await session.StatAsync(item.Path, follow: false, c.Ct);
        if (entry is null || !await StillAsync(session, entry, item, c.Ct)) return FileErrors.Of("changed");
        var former = (await bin.FindAsync(c.UserId, [item.TrashId!.Value], c.Ct)).FirstOrDefault(r => r.PlaceId == place.Id && r.Path == item.Path);
        if (former is null || bin.BytesOf(former) is null) return FileErrors.Of("trash_lost");
        if (await access.StartedAsync(c.UserId, place, "restore", item.Path, 1) is { } stopped) return stopped;
        var aside = (await bin.FindAsync(c.UserId, [await bin.TrashAsync(local, c.UserId, place.Id, item.Path, entry, c.Ct)], CancellationToken.None)).Single();
        try { await bin.RestoreAsync(local, c.UserId, former, c.Ct); }
        catch
        {
            await bin.RestoreAsync(local, c.UserId, aside, CancellationToken.None);
            throw;
        }
        await bin.PurgeAsync(c.UserId, [aside], CancellationToken.None);
        await access.AuditAsync(c.UserId, place, "restore", item.Path, "ok", Undo, 1);
        return true;
    }
}
