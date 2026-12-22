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
public sealed class UndoFileChange(PlaceAccess access, TrashBin bin) : Service<Guid, None>
{
    private const string Undo = "undo";

    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        if (!access.Within(c.UserId, "write", 120)) return FileErrors.Of("rate_limited");
        if (await AiUndo.TakeAsync(c.Tx, c.UserId, c.In, c.Ct) is not { } taken) return FileErrors.Of("nothing_to_undo");
        var (kind, data) = taken;
        try
        {
            var done = kind switch
            {
                "mkdir" => await FolderAsync(c, data),
                "create" => await FileAsync(c, data),
                "save" => await TextAsync(c, data),
                _ => FileErrors.Of("nothing_to_undo"),
            };
            if (done.Ok) AiUndo.Note(c, "update", "file", c.In.ToString("D"), null, new System.Text.Json.Nodes.JsonObject { ["undone"] = kind });
            return done.Ok ? new None() : done.Error!;
        }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
    }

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
