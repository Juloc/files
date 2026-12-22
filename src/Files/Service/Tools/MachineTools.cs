using System.Text;
using System.Text.Json.Nodes;
using Base.Core;
using Base.Service;
using Files.Explorer;

namespace Files.Tools;

// The asked twins of the routine tools, for machines and the NAS (decision 105): without "without asking" on the release, make_folder, create_text, rename, copy and move are refused there, and these are asked every time, each with a preview. They do
// the same steps under the same rules (released, write switch, nothing replaced or merged); there is no undo of them, as a dangerous step names none.

/// <summary>Makes a folder on a machine or the NAS.</summary>
[Tool]
public sealed class MakeFolderOnMachine(Files.Explorer.MakeFolder make) : Service<FolderArgs, AiMade>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { ForeignText = true, Danger = Danger.Dangerous, Preview = typeof(PreviewMakeFolderOnMachine) };

    protected override async ValueTask<Result<AiMade>> Run(Call<FolderArgs> c)
    {
        if (FilePlaces.IsLocal(c.In.Place)) return FileErrors.Of("on_local");
        var made = await make.ForAsync(c.Caller, new MakeFolderInput(c.In.Place, c.In.Dir, c.In.Name), c.Ct, asked: true);
        if (!made.Ok) return made.Error!;
        AiUndo.Note(c, "create", "folder", made.Value, null, new JsonObject { ["place"] = c.In.Place, ["path"] = made.Value });
        return new AiMade(c.In.Place, made.Value);
    }
}

/// <summary>Makes a new text file on a machine or the NAS.</summary>
[Tool]
public sealed class CreateTextOnMachine(PlaceAccess access) : Service<NewTextArgs, AiMade>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { ForeignText = true, Danger = Danger.Dangerous, Preview = typeof(PreviewCreateTextOnMachine) };

    protected override async ValueTask<Result<AiMade>> Run(Call<NewTextArgs> c)
    {
        if (FilePlaces.IsLocal(c.In.Place)) return FileErrors.Of("on_local");
        var made = await NewText.MakeAsync(access, c.Caller, c.In, asked: true, c.Ct);
        if (!made.Ok) return made.Error!;
        AiUndo.Note(c, "create", "file", made.Value.Path, null, new JsonObject { ["place"] = made.Value.Place, ["path"] = made.Value.Path, ["bytes"] = made.Value.Bytes.Length });
        return new AiMade(made.Value.Place, made.Value.Path);
    }
}

/// <summary>Renames a file or folder on a machine or the NAS.</summary>
[Tool]
public sealed class RenameOnMachine(PlaceAccess access, RenameEntry rename) : Service<RenameArgs, AiMade>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { ForeignText = true, Danger = Danger.Dangerous, Preview = typeof(PreviewRenameOnMachine) };

    protected override async ValueTask<Result<AiMade>> Run(Call<RenameArgs> c)
    {
        if (FilePlaces.IsLocal(c.In.Place)) return FileErrors.Of("on_local");
        var from = RemotePath.Normalize(c.In.Path, null);
        if (from is null || from == "/") return FileErrors.Of("invalid_path");
        try { await ToolEntries.LinksLeadInsideAsync(access, c.Caller, c.In.Place, [from], c.Ct); }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        var renamed = await rename.ForAsync(c.Caller, new RenameInput(c.In.Place, from, c.In.Name, Overwrite: false), c.Ct, asked: true);
        if (!renamed.Ok) return renamed.Error!;
        AiUndo.Note(c, "update", "file", renamed.Value, new JsonObject { ["place"] = c.In.Place, ["path"] = from }, new JsonObject { ["place"] = c.In.Place, ["path"] = renamed.Value });
        return new AiMade(c.In.Place, renamed.Value);
    }
}

/// <summary>Copies files and folders to a machine or the NAS, as a job.</summary>
[Tool]
public sealed class CopyOnMachine(PlaceAccess access, CopyEntries copy) : Service<CopyArgs, AiSent>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { ForeignText = true, Danger = Danger.Dangerous, Preview = typeof(PreviewCopyOnMachine) };

    protected override ValueTask<Result<AiSent>> Run(Call<CopyArgs> c) => SendOnMachine.RunAsync(c, access, copy, move: false);
}

/// <summary>Moves files and folders to or from a machine or the NAS, as a job.</summary>
[Tool]
public sealed class MoveOnMachine(PlaceAccess access, CopyEntries copy) : Service<CopyArgs, AiSent>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { ForeignText = true, Danger = Danger.Dangerous, Preview = typeof(PreviewMoveOnMachine) };

    protected override ValueTask<Result<AiSent>> Run(Call<CopyArgs> c) => SendOnMachine.RunAsync(c, access, copy, move: true);
}

internal static class SendOnMachine
{
    /// <summary>A copy changes its target; a move its sources too. Without a machine among them the routine tool is the one to use.</summary>
    private static bool Changes(CopyArgs i, bool move) =>
        PlaceAccess.IsMachine(string.IsNullOrEmpty(i.TargetPlace) ? i.Place : i.TargetPlace) || (move && PlaceAccess.IsMachine(i.Place));

    public static async ValueTask<Result<AiSent>> RunAsync(Call<CopyArgs> c, PlaceAccess access, CopyEntries copy, bool move)
    {
        if (!Changes(c.In, move)) return FileErrors.Of("on_local");
        var looked = await CopyOrMove.CheckAsync(c.In, c.Caller, access, c.Ct);
        if (!looked.Ok) return looked.Error!;
        var (paths, targetPlace, dir, items) = looked.Value;
        var started = await copy.ForAsync(c.Caller, new CopyInput(c.In.Place, paths, targetPlace, dir, move, Overwrite: false), c.Ct, asked: true);
        if (!started.Ok) return started.Error!;
        AiUndo.Note(c, move ? "update" : "create", "file", started.Value.ToString("D"), new JsonObject { ["place"] = c.In.Place, ["paths"] = new JsonArray([.. paths.Take(20).Select(p => (JsonNode)p)]) },
            new JsonObject { ["place"] = targetPlace, ["folder"] = dir, ["entries"] = paths.Length });
        return new AiSent(started.Value, targetPlace, items.Select(x => x.Path).ToList());
    }

    public static async Task<Result<AiPreview>> PreviewAsync(CopyArgs i, Caller caller, PlaceAccess access, bool move, CancellationToken ct)
    {
        if (!Changes(i, move)) return FileErrors.Of("on_local");
        var looked = await CopyOrMove.CheckAsync(i, caller, access, ct);
        if (!looked.Ok) return looked.Error!;
        var (paths, targetPlace, dir, items) = looked.Value;
        try
        {
            var source = await access.OpenForAsync(caller, i.Place, null, null, ct);
            await using var session = source.Session;
            var target = await access.OpenForAsync(caller, targetPlace, null, null, ct);
            await using var other = target.Session;
            var count = await FileTransfer.CountAsync(session, paths, FileLimits.Default, ct, checkBytes: false);
            var shown = items.Select(x => new AiPreviewItem(RemotePath.NameOf(x.Path), $"{x.From} -> {x.Path}", x.IsDir ? "folder" : "file", x.Size)).ToList();
            var place = source.Place.Id == target.Place.Id ? source.Place.Name : $"{source.Place.Name} -> {target.Place.Name}";
            var note = (move ? $"They are moved into {dir} and are gone from where they are." : $"Copies are made in {dir}.") + " Nothing there is replaced or merged. A machine has no recycle bin.";
            return new AiPreview(move ? "Move" : "Copy", place, shown, shown.Count, count.Files, count.Directories, count.Bytes, false, note);
        }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
    }
}

/// <summary>What the previews of one place share: it is a machine, released, writable.</summary>
internal static class MachinePreviews
{
    public static async Task<Result<AiPreview>> AtAsync(PlaceAccess access, Caller caller, string placeId, CancellationToken ct, Func<IFileSession, FilePlace, Task<Result<AiPreview>>> describe)
    {
        if (FilePlaces.IsLocal(placeId)) return FileErrors.Of("on_local");
        try
        {
            var opened = await access.OpenForAsync(caller, placeId, null, null, ct);
            await using var session = opened.Session;
            if (FilePlaces.IsReadOnly(opened.Place.Id)) return FileErrors.Of("read_only");
            if (!(await access.Settings.ReadAsync(ct)).Write) return FileErrors.Of("write_off");
            return await describe(session, opened.Place);
        }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
    }

    /// <summary>A new name in a folder that is there: its path, or why not.</summary>
    public static async Task<Result<string>> FreeNameAsync(IFileSession session, string dir, string name, CancellationToken ct)
    {
        if (!RemotePath.ValidName(name)) return FileErrors.Of("invalid_name");
        if (RemotePath.Normalize(dir, session.HomeDirectory) is not { } folder) return FileErrors.Of("invalid_path");
        if (await session.StatAsync(folder, follow: true, ct) is not { Kind: RemoteKind.Directory }) return FileErrors.Of("not_found");
        var target = RemotePath.Join(folder, name);
        return await session.StatAsync(target, follow: false, ct) is not null ? FileErrors.Of("exists") : target;
    }
}

[NoTool("the preview of make_folder_on_machine, shown with the question")]
public sealed class PreviewMakeFolderOnMachine(PlaceAccess access) : Service<FolderArgs, AiPreview>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ReadsOnly = true };

    protected override async ValueTask<Result<AiPreview>> Run(Call<FolderArgs> c) => await MachinePreviews.AtAsync(access, c.Caller, c.In.Place, c.Ct, async (session, place) =>
    {
        var target = await MachinePreviews.FreeNameAsync(session, c.In.Dir, c.In.Name, c.Ct);
        return !target.Ok ? target.Error!
            : new AiPreview("Make a folder on a machine", place.Name, [new AiPreviewItem(c.In.Name, target.Value, "folder", 0)], 1, 0, 1, 0, false, "A new folder is made there.");
    });
}

[NoTool("the preview of create_text_on_machine, shown with the question")]
public sealed class PreviewCreateTextOnMachine(PlaceAccess access) : Service<NewTextArgs, AiPreview>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ReadsOnly = true };

    protected override async ValueTask<Result<AiPreview>> Run(Call<NewTextArgs> c) => await MachinePreviews.AtAsync(access, c.Caller, c.In.Place, c.Ct, async (session, place) =>
    {
        var bytes = new UTF8Encoding(false).GetByteCount(c.In.Text ?? "");
        if (bytes > FileLimits.Default.MaxPreview) return FileErrors.Of("too_large");
        var target = await MachinePreviews.FreeNameAsync(session, c.In.Dir, c.In.Name, c.Ct);
        return !target.Ok ? target.Error!
            : new AiPreview("Make a text file on a machine", place.Name, [new AiPreviewItem(c.In.Name, target.Value, "file", bytes)], 1, 1, 0, bytes, false, "A new file is made there; nothing is replaced.");
    });
}

[NoTool("the preview of rename_on_machine, shown with the question")]
public sealed class PreviewRenameOnMachine(PlaceAccess access) : Service<RenameArgs, AiPreview>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ReadsOnly = true };

    protected override async ValueTask<Result<AiPreview>> Run(Call<RenameArgs> c) => await MachinePreviews.AtAsync(access, c.Caller, c.In.Place, c.Ct, async (session, place) =>
    {
        if (RemotePath.Normalize(c.In.Path, null) is not { Length: > 1 } from) return FileErrors.Of("invalid_path");
        if (await session.StatAsync(from, follow: false, c.Ct) is not { } entry) return FileErrors.Of("not_found");
        var target = await MachinePreviews.FreeNameAsync(session, RemotePath.Parent(from), c.In.Name, c.Ct);
        return !target.Ok ? target.Error!
            : new AiPreview("Rename on a machine", place.Name, [new AiPreviewItem(entry.Name, $"{from} -> {target.Value}", entry.Kind == RemoteKind.Directory ? "folder" : "file", entry.Size)], 1,
                entry.Kind == RemoteKind.Directory ? 0 : 1, entry.Kind == RemoteKind.Directory ? 1 : 0, entry.Size, false, "It gets the new name; nothing is replaced.");
    });
}

[NoTool("the preview of copy_on_machine, shown with the question")]
public sealed class PreviewCopyOnMachine(PlaceAccess access) : Service<CopyArgs, AiPreview>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ReadsOnly = true };

    protected override async ValueTask<Result<AiPreview>> Run(Call<CopyArgs> c) => await SendOnMachine.PreviewAsync(c.In, c.Caller, access, move: false, c.Ct);
}

[NoTool("the preview of move_on_machine, shown with the question")]
public sealed class PreviewMoveOnMachine(PlaceAccess access) : Service<CopyArgs, AiPreview>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ReadsOnly = true };

    protected override async ValueTask<Result<AiPreview>> Run(Call<CopyArgs> c) => await SendOnMachine.PreviewAsync(c.In, c.Caller, access, move: true, c.Ct);
}
