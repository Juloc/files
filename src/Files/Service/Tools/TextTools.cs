using System.Text;
using System.Text.Json.Nodes;
using Base.Core;
using Base.Service;
using Files.Explorer;
using Files.Trash;

namespace Files.Tools;

// The tools that make and write (decision 92). The name of a class is the name of the tool. Every one acts as the person, through PlaceAccess.OpenForAsync: never as root, only in released folders (decision 93), never on a sleeping NAS, and on a machine only
// while "Write files" is on; every change stands in the history as one of the explorer does.

/// <summary>Makes a folder, the same step as the explorer's; the answer's id takes it back while it is empty.</summary>
[Tool(Main = true)]
public sealed class MakeFolder(Files.Explorer.MakeFolder make, PlaceAccess access, TimeProvider clock) : Service<FolderArgs, AiDone>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { GoesOut = false, ForeignText = true, Undo = typeof(UndoFileChange) };

    protected override async ValueTask<Result<AiDone>> Run(Call<FolderArgs> c)
    {
        var made = await make.ForAsync(c.Caller, new MakeFolderInput(c.In.Place, c.In.Dir, c.In.Name), c.Ct);
        if (!made.Ok) return made.Error!;
        var mark = (await ToolEntries.MarksAsync(access, c.Caller, c.In.Place, [made.Value], c.Ct))[0];
        var id = await AiUndo.AddAsync(c.Tx, c.UserId, "mkdir", new UndoData(c.In.Place, Items: [new UndoItem(made.Value, IsDir: true, Mark: mark)]), clock.GetUtcNow(), c.Ct);
        AiUndo.Note(c, "create", "folder", made.Value, null, new JsonObject { ["place"] = c.In.Place, ["path"] = made.Value });
        return new AiDone(id, c.In.Place, made.Value);
    }
}

/// <summary>A new text file, never over an existing one; the answer's id takes it back while it is unchanged.</summary>
[Tool]
public sealed class CreateText(PlaceAccess access, TimeProvider clock) : Service<NewTextArgs, AiDone>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { GoesOut = false, ForeignText = true, Undo = typeof(UndoFileChange) };

    protected override async ValueTask<Result<AiDone>> Run(Call<NewTextArgs> c)
    {
        var made = await NewText.MakeAsync(access, c.Caller, c.In, asked: false, c.Ct);
        if (!made.Ok) return made.Error!;
        var (place, target, bytes) = made.Value;
        var id = await AiUndo.AddAsync(c.Tx, c.UserId, "create", new UndoData(place, Items: [new UndoItem(target, Size: bytes.Length, Hash: AiAnswer.VersionOf(bytes))]), clock.GetUtcNow(), c.Ct);
        AiUndo.Note(c, "create", "file", target, null, new JsonObject { ["place"] = place, ["path"] = target, ["bytes"] = bytes.Length });
        return new AiDone(id, place, target);
    }
}

/// <summary>The one way the AI makes a text file, for <see cref="CreateText"/> and its asked twin for machines.</summary>
internal static class NewText
{
    public static async Task<Result<(string Place, string Path, byte[] Bytes)>> MakeAsync(PlaceAccess access, Caller caller, NewTextArgs i, bool asked, CancellationToken ct)
    {
        var user = caller.UserId;
        if (!access.Within(user, "transfer", 60)) return FileErrors.Of("rate_limited");
        var bytes = new UTF8Encoding(false).GetBytes(i.Text ?? "");
        if (bytes.Length > FileLimits.Default.MaxPreview) return FileErrors.Of("too_large");
        OpenedPlace opened;
        try { opened = await access.OpenForAsync(caller, i.Place, null, null, ct, asked: asked); }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        await using var session = opened.Session;
        var place = opened.Place;
        var config = await access.Settings.ReadAsync(ct);
        if (await access.WriteGateAsync(user, place, config, "save", i.Dir) is { } denied) return denied;
        if (!RemotePath.ValidName(i.Name)) return FileErrors.Of("invalid_name");
        string? target = null;
        try
        {
            var folder = RemotePath.Normalize(i.Dir, session.HomeDirectory);
            if (folder is null) return FileErrors.Of("invalid_path");
            var there = await session.StatAsync(folder, follow: true, ct);
            if (there is null) return FileErrors.Of("not_found");
            if (there.Kind != RemoteKind.Directory) return FileErrors.Of("not_a_directory");
            target = RemotePath.Join(folder, i.Name);
            if (await session.StatAsync(target, follow: false, ct) is not null) return FileErrors.Of("exists");
            if (await access.AsksThereAsync(caller, asked, ct, (place.Id, target)) is { } ask) return ask;
            if (await access.StartedAsync(user, place, "save", target, 1, Changes.Level(place)) is { } stopped) return stopped;
            await using var body = new MemoryStream(bytes);
            await FileTransfer.WriteAtomicAsync(session, target, body, overwrite: false, FileLimits.Default.MaxPreview, FileLimits.Default.BufferSize, null, ct);
            await access.AuditAsync(user, place, "save", target, "ok", "new", 1);
            return (place.Id, target, bytes);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await access.AuditAsync(user, place, "save", target ?? i.Dir, "failed", FileErrors.Code(e));
            return FileErrors.Of(e);
        }
    }
}

/// <summary>What the two saving tools share: the file that is there, and that it still holds what the AI read.</summary>
internal static class SaveSteps
{
    /// <summary>The file and its new text; <c>Now</c> is the version of what is there, compared with <paramref name="version"/> when one is given.</summary>
    public static async Task<Result<(string Path, RemoteEntry Entry, byte[] New, string Now)>> CheckAsync(IFileSession session, (string Path, string Text) i, string? version, CancellationToken ct)
    {
        var bytes = new UTF8Encoding(false).GetBytes(i.Text ?? "");
        if (bytes.Length > FileLimits.Default.MaxPreview) return FileErrors.Of("too_large");
        // the tool door writes "[removed]" where a text looked like a secret: saving that back would destroy the file's content
        if (i.Text == "[removed]") return FileErrors.Of("invalid_request");
        var target = RemotePath.Normalize(i.Path, session.HomeDirectory);
        if (target is null || target == "/") return FileErrors.Of("invalid_path");
        var there = await session.StatAsync(target, follow: false, ct);
        if (there is null) return FileErrors.Of("not_found");
        if (there.Kind != RemoteKind.File) return FileErrors.Of("not_a_file");
        var current = there.Size > FileLimits.Default.MaxPreview ? null : await AiUndo.BytesAsync(session, target, FileLimits.Default.MaxPreview, ct);
        if (current is null) return FileErrors.Of("too_large");
        var now = AiAnswer.VersionOf(current);
        if (version is not null && now != version) return FileErrors.Of("changed");
        return (target, there, bytes, now);
    }
}

/// <summary>
/// Replaces the text of a file in My files or Shared (decision 92, the owner: overwriting that keeps the former state and goes back with one press is routine). The former file is MOVED to the recycle bin first, so nothing is lost even when the step
/// stops half way, and the undo brings back exactly that file. Share links of the file end, as for every save.
/// </summary>
[Tool(Main = true)]
public sealed class SaveText(PlaceAccess access, TrashBin bin, TimeProvider clock) : Service<SaveTextArgs, AiDone>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { GoesOut = false, ForeignText = true, Undo = typeof(UndoFileChange) };

    protected override async ValueTask<Result<AiDone>> Run(Call<SaveTextArgs> c)
    {
        if (!access.Within(c.UserId, "transfer", 60)) return FileErrors.Of("rate_limited");
        OpenedPlace opened;
        try { opened = await access.OpenForAsync(c.Caller, c.In.Place, null, null, c.Ct); }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        await using var session = opened.Session;
        var place = opened.Place;
        if (session is not ILocalFiles local || !FilePlaces.IsLocal(place.Id)) return FileErrors.Of("on_machine");
        string? target = null;
        try
        {
            var checkedFile = await SaveSteps.CheckAsync(session, (c.In.Path, c.In.Text), c.In.Version ?? "", c.Ct);
            if (!checkedFile.Ok) return checkedFile.Error!;
            var (path, entry, bytes, _) = checkedFile.Value;
            target = path;
            if (await access.StartedAsync(c.UserId, place, "save", path, 1) is { } stopped) return stopped;
            var kept = await bin.TrashAsync(local, c.UserId, place.Id, path, entry, c.Ct);
            var row = (await bin.FindAsync(c.UserId, [kept], CancellationToken.None)).Single();
            try
            {
                // once more, now that the file is out of reach of others: what is in the bin is what was read
                if (bin.BytesOf(row) is not { } binned || AiAnswer.VersionOf(await File.ReadAllBytesAsync(binned, c.Ct)) != c.In.Version) throw new FileRuleException("changed", "It changed.");
                await using var body = new MemoryStream(bytes);
                await FileTransfer.WriteAtomicAsync(session, path, body, overwrite: false, FileLimits.Default.MaxPreview, FileLimits.Default.BufferSize, null, c.Ct);
            }
            catch
            {
                await bin.RestoreAsync(local, c.UserId, row, CancellationToken.None);
                throw;
            }
            await access.AuditAsync(c.UserId, place, "save", path, "ok", null, 1);
            var id = await AiUndo.AddAsync(c.Tx, c.UserId, "save", new UndoData(place.Id, Items: [new UndoItem(path, Hash: AiAnswer.VersionOf(bytes), TrashId: kept)]), clock.GetUtcNow(), c.Ct);
            AiUndo.Note(c, "update", "file", path, new JsonObject { ["place"] = place.Id, ["path"] = path, ["bytes"] = entry.Size, ["former text"] = "in the recycle bin" }, new JsonObject { ["place"] = place.Id, ["path"] = path, ["bytes"] = bytes.Length });
            return new AiDone(id, place.Id, path);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await access.AuditAsync(c.UserId, place, "save", target ?? c.In.Path, "failed", FileErrors.Code(e));
            return FileErrors.Of(e);
        }
    }
}

/// <summary>Replaces the text of a file on a machine or the NAS. No recycle bin there, so the former text is gone: dangerous, asked every time, with <see cref="PreviewSaveTextOnMachine"/>.</summary>
[Tool]
public sealed class SaveTextOnMachine(PlaceAccess access) : Service<SaveOnMachineArgs, AiSaved>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { GoesOut = false, ForeignText = true, Danger = Danger.Dangerous, NoUndo = true, Preview = typeof(PreviewSaveTextOnMachine) };

    protected override async ValueTask<Result<AiSaved>> Run(Call<SaveOnMachineArgs> c)
    {
        if (!access.Within(c.UserId, "transfer", 60)) return FileErrors.Of("rate_limited");
        OpenedPlace opened;
        try { opened = await access.OpenForAsync(c.Caller, c.In.Place, null, null, c.Ct, asked: true); }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        await using var session = opened.Session;
        var place = opened.Place;
        if (FilePlaces.IsLocal(place.Id)) return FileErrors.Of("on_local");
        var config = await access.Settings.ReadAsync(c.Ct);
        if (await access.WriteGateAsync(c.UserId, place, config, "save", c.In.Path) is { } denied) return denied;
        string? target = null;
        try
        {
            var checkedFile = await SaveSteps.CheckAsync(session, (c.In.Path, c.In.Text), c.In.Version, c.Ct);
            if (!checkedFile.Ok) return checkedFile.Error!;
            var (path, entry, bytes, now) = checkedFile.Value;
            if (c.In.Version is null) return ToolEntries.VersionNeeded([now]);
            target = path;
            if (await access.StartedAsync(c.UserId, place, "save", path, 1, Changes.Level(place)) is { } stopped) return stopped;
            await using var body = new MemoryStream(bytes);
            var written = await FileTransfer.WriteAtomicAsync(session, path, body, overwrite: true, FileLimits.Default.MaxPreview, FileLimits.Default.BufferSize, null, c.Ct, async _ =>
            {
                // the new text is there under its other name; the former one goes only while it is still what was read (decision 110)
                if (!(await SaveSteps.CheckAsync(session, (path, c.In.Text), c.In.Version, c.Ct)).Ok) throw Approved.Changed();
            });
            await access.AuditAsync(c.UserId, place, "save", path, "ok", null, 1);
            AiUndo.Note(c, "update", "file", path, new JsonObject { ["place"] = place.Id, ["path"] = path, ["bytes"] = entry.Size }, new JsonObject { ["place"] = place.Id, ["path"] = path, ["bytes"] = written });
            return new AiSaved(place.Id, path, written);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await access.AuditAsync(c.UserId, place, "save", target ?? c.In.Path, "failed", FileErrors.Code(e));
            return FileErrors.Of(e);
        }
    }
}

/// <summary>What <see cref="SaveTextOnMachine"/> would do: which file, how big before and after. It changes nothing and writes no history.</summary>
[NoTool("the preview of save_text_on_machine, shown with the question")]
public sealed class PreviewSaveTextOnMachine(PlaceAccess access) : Service<SaveOnMachineArgs, AiPreview>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ReadsOnly = true };

    protected override async ValueTask<Result<AiPreview>> Run(Call<SaveOnMachineArgs> c)
    {
        OpenedPlace opened;
        try { opened = await access.OpenForAsync(c.Caller, c.In.Place, null, null, c.Ct); }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        await using var session = opened.Session;
        if (FilePlaces.IsLocal(opened.Place.Id)) return FileErrors.Of("on_local");
        try
        {
            var checkedFile = await SaveSteps.CheckAsync(session, (c.In.Path, c.In.Text), null, c.Ct);
            if (!checkedFile.Ok) return checkedFile.Error!;
            var (path, entry, bytes, now) = checkedFile.Value;
            return new AiPreview("Replace the text of a file on a machine", opened.Place.Name, [new AiPreviewItem(entry.Name, path, "file", entry.Size, now)], 1, 1, 0, bytes.Length, false,
                $"The {entry.Size} bytes there now are replaced by {bytes.Length} new ones. A machine has no recycle bin: the former text is gone for good.");
        }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
    }
}
