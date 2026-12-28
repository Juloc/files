using Files.Trash;
using Base.Core;
using Base.Service;
using Microsoft.AspNetCore.Http;

namespace Files.Explorer;

/// <summary>
/// What every changing step of the explorer shares. The old JulOS asked in TWO steps (prepare, then run with a token of 60 seconds); the base's own pieces take the place of that (decision 3): no step-up (decision 72: only a share link and the removal of a machine are critical steps, AUTH-15), a question page before what cannot be undone (<c>Confirm</c>), the switch "Write files" (off by default) and the history, fail-closed: the line "started" is written before the first changing step and nothing is done when it cannot be. All these
/// services are Execute services over places (a transfer holds no transaction) and every one is the person's own: they work on the person's places only.
/// </summary>
internal static class Changes
{
    public static bool Root(FilePlace place) => place.Root;

    /// <summary>The word that goes with "started" in the history: "root" when the place works as root.</summary>
    public static string? Level(FilePlace place) => place.Root ? "root" : null;
}

/// <summary>Makes a folder named <see cref="MakeFolderInput.Name"/> in <see cref="MakeFolderInput.Dir"/>; answers with its path.</summary>
[NoTool("the AI's tool is Files.Tools.MakeFolder, which records an undo (decision 92)")]
public sealed class MakeFolder(PlaceAccess access) : Service<MakeFolderInput, string>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<string>> Run(Call<MakeFolderInput> c) => await ForAsync(c.Caller, c.In, c.Ct);

    /// <summary>The same step for the browser and for the AI's tool (<c>Files.Tools.MakeFolder</c>).</summary>
    internal async Task<Result<string>> ForAsync(Caller caller, MakeFolderInput i, CancellationToken ct, bool asked = false)
    {
        var user = caller.UserId;
        if (!access.Within(caller, "write", 120)) return FileErrors.Of("rate_limited");
        OpenedPlace opened;
        try { opened = await access.OpenForAsync(caller, i.Place, null, null, ct, asked: asked); }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        await using var session = opened.Session;
        var place = opened.Place;
        var config = await access.Settings.ReadAsync(ct);
        if (await access.WriteGateAsync(user, place, "mkdir", i.Dir) is { } denied) return denied;
        if (!RemotePath.ValidName(i.Name)) return FileErrors.Of("invalid_name");
        string? target = null;
        try
        {
            var folder = RemotePath.Normalize(i.Dir, session.HomeDirectory);
            if (folder is null) return FileErrors.Of("invalid_path");
            target = RemotePath.Join(folder, i.Name!);
            if (await access.AsksThereAsync(caller, asked, ct, (place.Id, target)) is { } ask) return ask;
            if (await access.StartedAsync(user, place, "mkdir", target, 1, Changes.Level(place)) is { } stopped) return stopped;
            await session.CreateDirectoryAsync(target, ct);
            await access.AuditAsync(user, place, "mkdir", target, "ok", null, 1);
            return target;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await access.AuditAsync(user, place, "mkdir", target ?? i.Dir, "failed", FileErrors.Code(e));
            return FileErrors.Of(e);
        }
    }
}

/// <summary>Renames inside the same folder (moving into another folder is <see cref="CopyEntries"/> with Move). A file may replace a file with <c>Overwrite</c>; a folder and a link are never replaced and never replace anything. Answers with the new path.</summary>
[NoTool("the AI's tool is Files.Tools.Rename, which never replaces and can be undone (decision 92)")]
public sealed class RenameEntry(PlaceAccess access, TrashBin bin) : Service<RenameInput, string>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<string>> Run(Call<RenameInput> c) => await ForAsync(c.Caller, c.In, c.Ct);

    /// <summary>The same step for the browser and for the AI's tool in <c>Files.Tools</c>. <paramref name="version"/>: what the person approved for the entry, compared right before it gets its new name (decision 110).</summary>
    /// <param name="intoFolder">The drive's MOVE within one place: the folder it goes to (null: it stays in its folder). The page and the tools move with <see cref="CopyEntries"/>.</param>
    internal async Task<Result<string>> ForAsync(Caller caller, RenameInput i, CancellationToken ct, bool asked = false, string? version = null, string? intoFolder = null, Func<CancellationToken, Task>? still = null)
    {
        var user = caller.UserId;
        if (!access.Within(caller, "write", 120)) return FileErrors.Of("rate_limited");
        OpenedPlace opened;
        try { opened = await access.OpenForAsync(caller, i.Place, null, null, ct, asked: asked); }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        await using var session = opened.Session;
        var place = opened.Place;
        var config = await access.Settings.ReadAsync(ct);
        if (await access.WriteGateAsync(user, place, "rename", i.Path) is { } denied) return denied;
        if (!RemotePath.ValidName(i.Name)) return FileErrors.Of("invalid_name");
        try
        {
            var from = RemotePath.Normalize(i.Path, null);
            if (from is null || from == "/") return FileErrors.Of("invalid_path");
            var folder = intoFolder is null ? RemotePath.Parent(from) : RemotePath.Normalize(intoFolder, null);
            if (folder is null) return FileErrors.Of("invalid_path");
            var to = RemotePath.Join(folder, i.Name!);
            if (to == from) return FileErrors.Of("same_place");
            var source = await session.StatAsync(from, follow: false, ct);
            if (source is null) return FileErrors.Of("not_found");
            if (intoFolder is not null)
            {
                if (source.Kind == RemoteKind.Directory && RemotePath.IsInside(from, folder)) return FileErrors.Of("into_itself");
                if (folder != "/" && (await session.StatAsync(folder, follow: true, ct))?.Kind != RemoteKind.Directory) return FileErrors.Of("not_found");
            }
            var there = await session.StatAsync(to, follow: false, ct);
            // only a file replaces a file, and only with overwrite; a folder is never replaced; a link neither replaces nor is replaced
            if (there is not null && (there.Kind == RemoteKind.Link || source.Kind == RemoteKind.Link)) return FileErrors.Of("target_is_link");
            if (there is not null && !i.Overwrite) return FileErrors.Of("exists");
            if (there is not null && (there.Kind == RemoteKind.Directory || source.Kind == RemoteKind.Directory)) return FileErrors.Of("type_mismatch");
            if (await access.AsksThereAsync(caller, asked, ct, (place.Id, from), (place.Id, to)) is { } ask) return ask;
            var label = $"{from} → {(intoFolder is null ? i.Name : to)}";
            if (await access.StartedAsync(user, place, "rename", label, 1, Changes.Level(place)) is { } stopped) return stopped;
            if (version is not null)
            {
                source = await session.StatAsync(from, follow: false, ct) ?? throw new RemoteFileException(RemoteFileError.NotFound, "Path not found.");
                await Files.Tools.AiVersion.ApproveAsync(session, source, new Dictionary<string, string> { [from] = version }, sent: false, ct);
            }
            Task Take(bool over) => session.RenameAsync(from, to, over, source.Kind == RemoteKind.Link, ct);
            if (still is not null) await still(ct);
            // only what was seen may be replaced: a name that was free is taken without replacing, so a file that came meanwhile stays and the step is "exists"
            if (there is not null && FormerVersion.Keeper(bin, session, user, place.Id, final: false, ct) is { } keep) await keep(there, Take); else await Take(there is not null && i.Overwrite);
            await access.AuditAsync(user, place, "rename", label, "ok", there is not null ? "overwrite" : null, 1);
            return to;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await access.AuditAsync(user, place, "rename", i.Path, "failed", FileErrors.Code(e));
            return FileErrors.Of(e);
        }
    }
}

/// <summary>
/// Deletes entries as a JOB (at most two running per person; the page follows it and can cancel). In the app's own places (My files, Shared) nothing is removed: every named entry moves to the recycle bin (decision 47, <see cref="TrashBin"/>), a rename that costs
/// nothing, and the answer carries the ids it has there (<c>Trash</c>; "Undo" restores them); a folder with content still needs <c>Recursive</c>. On a machine the delete stays permanent: links go as links, never their target, "/" is never deleted, everything is counted BEFORE
/// anything goes (at most 50 000 entries and 20 levels). Answers with the id of the job. When the bin cannot take the item because it lies on another disk the answer is <c>trash_other_disk</c> (nothing is removed); <c>Permanent</c> then deletes for good.
/// </summary>
[NoTool("the AI's tool is Files.Tools.Delete, which asks the person each time and never deletes for good in an own place (decision 92)")]
public sealed class DeleteEntries(PlaceAccess access, FileJobs jobs, TrashBin bin) : Service<DeleteInput, DeleteStarted>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<DeleteStarted>> Run(Call<DeleteInput> c) => await ForAsync(c.Caller, c.In, c.Ct);

    /// <summary>
    /// The same step for the browser and for the AI's tool in <c>Files.Tools</c>. <paramref name="versions"/>: per cleaned path what the person approved (<see cref="Files.Tools.AiVersion"/>), compared right before each entry goes; on a machine nothing goes that was
    /// not in it (decision 110).
    /// </summary>
    internal async Task<Result<DeleteStarted>> ForAsync(Caller caller, DeleteInput i, CancellationToken ct, IReadOnlyDictionary<string, string>? versions = null, bool asked = false, Func<CancellationToken, Task>? still = null)
    {
        var user = caller.UserId;
        if (!access.Within(caller, "write", 120)) return FileErrors.Of("rate_limited");
        OpenedPlace opened;
        try { opened = await access.OpenForAsync(caller, i.Place, null, null, ct, job: true, asked: asked); }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        var place = opened.Place;
        var config = await access.Settings.ReadAsync(ct);
        if (await access.WriteGateAsync(user, place, "delete", PlaceAccess.Describe(i.Paths)) is { } denied) { await opened.Session.DisposeAsync(); return denied; }
        if (i.Paths is not { Length: > 0 and <= FileLimits.MaxNames }) { await opened.Session.DisposeAsync(); return FileErrors.Of("invalid_request"); }
        var paths = PlaceAccess.NormalizeAll(i.Paths);
        if (paths is null) { await opened.Session.DisposeAsync(); return FileErrors.Of("invalid_path"); }
        if (await access.ReleaseRefusalAsync(caller, ct, [.. paths.Select(x => ((string?)place.Id, (string?)x))]) is { } closed) { await opened.Session.DisposeAsync(); return closed; }          // decision 93
        var describe = PlaceAccess.Describe(paths);
        var recursive = i.Recursive;
        if (await access.StartedAsync(user, place, "delete", describe, null, Changes.Level(place)) is { } stopped) { await opened.Session.DisposeAsync(); return stopped; }
        // a drive deletes one entry after the other and reads each answer: no job (two at once would be "busy"), and a failure is the answer
        if (PlaceAccess.ByDriveKey(caller)) return await ToTrashNow(user, ct, (ILocalFiles)opened.Session, place, paths, describe, recursive, still);
        if (opened.Session is ILocalFiles local && !i.Permanent) return await ToTrash(user, ct, local, place, paths, describe, recursive, versions);
        var limits = FileLimits.Default with { MaxBytes = config.MaxBytes };
        var job = jobs.Start(user, "delete", place.Name, async (j, ct) =>
        {
            await using (opened.Session) j.Result = await FileTransfer.DeleteAsync(opened.Session, paths, recursive, limits, j.Progress, ct,
                versions is null ? null : e => Files.Tools.AiVersion.ApproveAsync(opened.Session, e, versions, sent: false, ct));
        }, j => AuditJob(access, j, place, "delete", describe, recursive ? "recursive" : null), Touched(place.Id, paths));
        if (job is null) { await access.AuditAsync(user, place, "delete", describe, "failed", "busy"); await opened.Session.DisposeAsync(); return FileErrors.Of("busy"); }
        return new DeleteStarted(job.Id, []);
    }

    /// <summary>
    /// The own places: the job exists so the page and the history work as before, but the moves are done here, before the answer, so the ids are in the bin (and restorable) the moment the client has them. The job waits for them; a failure of one entry stops the rest
    /// and fails the job (the page shows it as before), and the ids of what was moved before it are answered all the same, so even a half delete can be undone.
    /// </summary>
    private async ValueTask<Result<DeleteStarted>> ToTrash(Guid user, CancellationToken ct, ILocalFiles local, FilePlace place, string[] paths, string describe, bool recursive, IReadOnlyDictionary<string, string>? versions)
    {
        var gate = new TaskCompletionSource<TransferResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = jobs.Start(user, "delete", place.Name, async (j, ct) =>
        {
            await using (local) j.Result = await gate.Task.WaitAsync(ct);
        }, j => AuditJob(access, j, place, "delete", describe, recursive ? "recursive" : "trash"), Touched(place.Id, paths));
        if (job is null) { await access.AuditAsync(user, place, "delete", describe, "failed", "busy"); await local.DisposeAsync(); return FileErrors.Of("busy"); }
        var ids = new List<Guid>();
        int files = 0, dirs = 0;
        try
        {
            job.Progress.SetTotals(paths.Length, 0);
            foreach (var p in paths)
            {
                var (id, folder) = await TrashOne(user, ct, local, place, p, recursive, versions);
                ids.Add(id);
                if (folder) dirs++; else files++;
                job.Progress.ItemDone();
            }
            gate.SetResult(new TransferResult(files, dirs, 0, 0));
        }
        catch (Exception e)
        {
            gate.SetException(e);
            // the bin is on another disk than the place: nothing moved, so the door answers with its own code and the client may ask for a permanent delete (Permanent = true); never a silent one
            if (e is RemoteFileException { Error: RemoteFileError.OtherDevice } && ids.Count == 0) return FileErrors.Of("trash_other_disk");
            // an approved entry that became another one is refused as such, not answered as a delete that started
            if (e is FileRuleException { Code: "changed" } && ids.Count == 0) return FileErrors.Of("changed");
        }
        return new DeleteStarted(job.Id, ids);
    }

    private async ValueTask<(Guid Id, bool Folder)> TrashOne(Guid user, CancellationToken ct, ILocalFiles local, FilePlace place, string p, bool recursive, IReadOnlyDictionary<string, string>? versions)
    {
        ct.ThrowIfCancellationRequested();
        if (p == "/") throw new FileRuleException("root_forbidden", "The root folder is never deleted.");
        var entry = await local.StatAsync(p, follow: false, ct) ?? throw new RemoteFileException(RemoteFileError.NotFound, "Path not found.");
        if (entry.Kind == RemoteKind.Directory && !recursive && (await local.ListAsync(p, 1, ct)).Entries.Count > 0) throw new RemoteFileException(RemoteFileError.NotEmpty, "The folder is not empty.");
        if (versions is not null) await Files.Tools.AiVersion.ApproveAsync(local, entry, versions, sent: false, ct);
        return (await bin.TrashAsync(local, user, place.Id, p, entry, ct), entry.Kind == RemoteKind.Directory);
    }

    /// <summary>Always into the bin: a drive never deletes for good. A bin on another disk refuses (<c>trash_other_disk</c>).</summary>
    private async ValueTask<Result<DeleteStarted>> ToTrashNow(Guid user, CancellationToken ct, ILocalFiles local, FilePlace place, string[] paths, string describe, bool recursive, Func<CancellationToken, Task>? still)
    {
        await using var session = local;
        var ids = new List<Guid>();
        try
        {
            foreach (var p in paths)
            {
                if (still is not null) await still(ct);
                ids.Add((await TrashOne(user, ct, local, place, p, recursive, null)).Id);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await access.AuditAsync(user, place, "delete", describe, "failed", FileErrors.Code(e), ids.Count);
            return FileErrors.Of(e);
        }
        await access.AuditAsync(user, place, "delete", describe, "ok", "trash", ids.Count);
        return new DeleteStarted(Guid.Empty, ids);
    }

    private static List<(string, string)> Touched(string placeId, string[] paths) => paths.Select(p => (placeId, p)).ToList();

    internal static Task AuditJob(PlaceAccess access, FileJob j, FilePlace place, string action, string path, string? detail, string? placeName = null)
    {
        var result = j.Outcome switch { "done" => "ok", "cancelled" => "cancelled", _ => "failed" };
        var items = j.Result is { } r ? r.Files + r.Directories : j.Progress.ItemsDone;
        return access.AuditAsync(j.UserId, place, action, path, result, j.Outcome == "failed" ? j.Error : j.Progress.Left > 0 ? $"left {j.Progress.Left}" : detail, items, placeName);
    }
}

/// <summary>
/// Copies or moves entries, also from one place to another (the server reads from the source place and writes to the target place in a stream, nothing is stored on it), as a JOB. Folders are merged, links and special files skipped; an existing file is never
/// touched without <c>Overwrite</c> (the page shows which names would be replaced and asks). A move across places copies first and deletes only what arrived safely. Both places must allow writing (the shared folder is read only).
/// </summary>
[NoTool("the AI's tools are Files.Tools.Copy and Move, which never replace or merge and can be undone (decision 92)")]
public sealed class CopyEntries(PlaceAccess access, FileJobs jobs, TrashBin bin, AiReleases releases, Files.Tools.AiMarks marks) : Service<CopyInput, Guid>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<Guid>> Run(Call<CopyInput> c) => await ForAsync(c.Caller, c.In, c.Ct);

    /// <summary>The same step for the browser and for the AI's tool in <c>Files.Tools</c>. <paramref name="marked"/>: the job keeps what arrived, for the undo (decision 98). <paramref name="versions"/>: per cleaned path what the person
    /// approved (<see cref="Files.Tools.AiVersion"/>), compared in the job right before each entry (decision 110).</summary>
    /// <param name="newName">The drive's COPY and MOVE: the one entry arrives under this name.</param>
    /// <remarks>For a drive key the transfer runs in the call (its answer is the outcome) and neither replaces nor merges a folder.</remarks>
    internal async Task<Result<Guid>> ForAsync(Caller caller, CopyInput i, CancellationToken ct, bool marked = false, bool asked = false, IReadOnlyDictionary<string, string>? versions = null, string? newName = null, Func<CancellationToken, Task>? still = null)
    {
        var user = caller.UserId;
        var now = PlaceAccess.ByDriveKey(caller);
        // a copy writes bytes: whoever asks counts in the same minute (a drive too)
        if (!access.Within(user, "write", 120)) return FileErrors.Of("rate_limited");
        var action = i.Move ? "move" : "copy";
        OpenedPlace src;
        try { src = await access.OpenForAsync(caller, i.Place, null, null, ct, job: true, asked: asked); }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        var config = await access.Settings.ReadAsync(ct);
        var same = string.IsNullOrEmpty(i.TargetPlace) || i.TargetPlace == i.Place;
        OpenedPlace? dst = null;
        async Task<Result<Guid>> Fail(Error e) { await src.Session.DisposeAsync(); if (dst is not null) await dst.Session.DisposeAsync(); return e; }
        if (await access.WriteGateAsync(user, src.Place, action, PlaceAccess.Describe(i.Paths)) is { } denied) return await Fail(denied);
        if (i.Paths is not { Length: > 0 and <= FileLimits.MaxNames }) return await Fail(FileErrors.Of("invalid_request"));
        var paths = PlaceAccess.NormalizeAll(i.Paths);
        if (paths is null) return await Fail(FileErrors.Of("invalid_path"));
        if (newName is not null && (paths.Length != 1 || !RemotePath.ValidName(newName))) return await Fail(FileErrors.Of("invalid_name"));
        string Arrives(string p) => newName ?? RemotePath.NameOf(p);
        if (!same)
        {
            try { dst = await access.OpenForAsync(caller, i.TargetPlace, null, null, ct, job: true, asked: asked); }
            catch (Exception e) when (e is not OperationCanceledException) { await access.AuditAsync(user, src.Place, action, PlaceAccess.Describe(paths), "failed", FileErrors.Code(e)); return await Fail(FileErrors.Of(e)); }
            if (await access.WriteGateAsync(user, dst.Place, action, PlaceAccess.Describe(paths)) is { } deniedTarget) return await Fail(deniedTarget);
        }
        var target = dst ?? src;
        var dir = RemotePath.Normalize(i.TargetDir, target.Session.HomeDirectory);
        if (dir is null) return await Fail(FileErrors.Of("invalid_path"));
        if (await access.ReleaseRefusalAsync(caller, ct, [.. paths.Select(p => ((string?)src.Place.Id, (string?)p)), (target.Place.Id, dir)]) is { } closed) return await Fail(closed);
        // what changes: what arrives, and for a move what goes (decision 105)
        var ends = paths.Select(p => ((string?)target.Place.Id, (string?)RemotePath.Join(dir, Arrives(p)))).Concat(i.Move ? paths.Select(p => ((string?)src.Place.Id, (string?)p)) : []).ToArray();
        if (await access.AsksThereAsync(caller, asked, ct, ends) is { } ask) return await Fail(ask);
        try
        {
            foreach (var (at, path) in ends)
                if ((at == target.Place.Id ? target : src).Session is ReleasedSession guard && !await guard.MayChangeAsync(path!, ct)) return await Fail(FileErrors.Of("asks_there"));
        }
        catch (Exception e) when (e is not OperationCanceledException) { return await Fail(FileErrors.Of(e)); }
        var replaces = false;
        if (now)
        {
            try
            {
                foreach (var p in paths)
                {
                    var from = await src.Session.StatAsync(p, follow: false, ct) ?? throw new RemoteFileException(RemoteFileError.NotFound, "Path not found.");
                    var to = RemotePath.Join(dir, Arrives(p));
                    if (same && from.Kind == RemoteKind.Directory && RemotePath.IsInside(p, to)) return await Fail(FileErrors.Of("into_itself"));
                    if (await target.Session.StatAsync(to, follow: false, ct) is not { } there) continue;
                    if (there.Kind == RemoteKind.Link) return await Fail(FileErrors.Of("target_is_link"));
                    if (there.Kind != RemoteKind.File || from.Kind == RemoteKind.Directory) return await Fail(FileErrors.Of("type_mismatch"));
                    if (!i.Overwrite) return await Fail(FileErrors.Of("exists"));
                    replaces = true;
                }
            }
            catch (Exception e) when (e is not OperationCanceledException) { return await Fail(FileErrors.Of(e)); }
        }
        var place = src.Place.Name + (same ? "" : " → " + target.Place.Name);
        var label = $"{PlaceAccess.Describe(paths)} → {(newName is null ? dir : RemotePath.Join(dir, newName))}";
        // the line "started" says "root" when the source or the target works as root (a copy TO a root place counts as root)
        var level = src.Place.Root || target.Place.Root ? "root" : null;
        if (await access.StartedAsync(user, src.Place, action, label, null, level, place) is { } stopped) return await Fail(stopped);
        var move = i.Move;
        var beside = i.Beside && !i.Move;
        var overwrite = i.Overwrite;
        var limits = FileLimits.Default with { MaxBytes = config.MaxBytes };
        // what the person released of the things they move (decision 93): it goes with them, also when a move is a copy and a delete (which alone would end it). A job of the AI carries and makes none (decision 97).
        var carried = move && !PlaceAccess.IsAi(caller) ? (await releases.ListAsync(user, ct)).Where(r => r.Place == src.Place.Id && paths.Any(p => RemotePath.IsInside(p, r.Path))).ToList() : [];
        async Task<TransferResult> Transfer(Guid id, TransferProgress progress, CancellationToken ct)
        {
            TransferResult result;
            await using (src.Session) await using (same ? null : dst!.Session)
            {
                var keep = overwrite ? FormerVersion.Keeper(bin, target.Session, user, target.Place.Id, final: false, ct) : null;          // in an own place nothing is replaced for good (decision 127)
                Func<RemoteEntry, Task<Approved>>? approve = versions is null ? null : e => Files.Tools.AiVersion.ApproveAsync(src.Session, e, versions, sent: true, ct);
                var shapes = marked ? await Files.Tools.AiMarks.ShapesAsync(src.Session, paths, dir, ct) : null;
                // what a move between two places takes from an own place is not deleted for good: it is in the bin too
                Func<RemoteEntry, Task>? discard = !same && src.Session is ILocalFiles own ? e => bin.TrashAsync(own, user, src.Place.Id, e.Path, e, ct) : null;
                result = move ? await FileTransfer.MoveAsync(src.Session, target.Session, paths, dir, same, overwrite, limits, progress, ct, approve, keep, newName, discard)
                              : await FileTransfer.CopyAsync(src.Session, target.Session, paths, dir, same, overwrite, limits, progress, ct, approve, keep, newName, beside);
                if (shapes is not null) await marks.KeepAsync(user, id, target.Session, shapes, ct);
            }
            foreach (var r in carried)
            {
                var moved = paths.First(p => RemotePath.IsInside(p, r.Path));
                var arrived = RemotePath.Join(dir, Arrives(moved)) + r.Path[moved.Length..];
                await releases.AddAsync(user, target.Place.Id, arrived, null, access.FolderOf(user, target.Place.Id, arrived), CancellationToken.None);
            }
            return result;
        }
        if (now)
        {
            // not a job, but bounded like the other streams of the drive
            if (!access.Enter(user, "drive-copy", PlaceAccess.MaxStreams)) { await access.AuditAsync(user, src.Place, action, label, "failed", "busy", null, place); return await Fail(FileErrors.Of("busy")); }
            try
            {
                var progress = new TransferProgress { Still = still };
                var done = await Transfer(Guid.Empty, progress, ct);
                // a source that changed while it was copied stays where it was: said, not hidden behind a "moved"
                if (progress.Left > 0) { await access.AuditAsync(user, src.Place, action, label, "failed", "changed", done.Files + done.Directories, place); return FileErrors.Of("changed"); }
                // a link is never copied: nothing arrived, so nothing is said to have
                if (done.Files + done.Directories == 0 && done.Skipped > 0) { await access.AuditAsync(user, src.Place, action, label, "failed", "denied", 0, place); return FileErrors.Of("denied"); }
                await access.AuditAsync(user, src.Place, action, label, "ok", replaces ? "overwrite" : null, done.Files + done.Directories, place);
                return Guid.Empty;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                await access.AuditAsync(user, src.Place, action, label, "failed", FileErrors.Code(e), null, place);
                return FileErrors.Of(e);
            }
            catch (OperationCanceledException)
            {
                await access.AuditAsync(user, src.Place, action, label, "cancelled", null, null, place);
                throw;
            }
            finally { access.Leave(user, "drive-copy"); }
        }
        var job = jobs.Start(user, action, place, async (j, ct) => j.Result = await Transfer(j.Id, j.Progress, ct), j => DeleteEntries.AuditJob(access, j, src.Place, action, label, overwrite ? "overwrite" : null, place),
            [.. paths.Select(p => (src.Place.Id, p)), (target.Place.Id, dir)]);
        if (job is null) { await access.AuditAsync(user, src.Place, action, label, "failed", "busy", null, place); return await Fail(FileErrors.Of("busy")); }
        return job.Id;
    }
}

/// <summary>What a paste would replace, asked before it so that the question can say it (decision 127): the number of files, the first by name, whether folders are merged, and whether the place keeps the former files in its bin.</summary>
[NoTool("the AI's copy and move never replace anything")]
public sealed class ReadTaken(PlaceAccess access) : Service<CopyInput, TakenView>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ReadsOnly = true };

    protected override async ValueTask<Result<TakenView>> Run(Call<CopyInput> c)
    {
        if (PlaceAccess.IsAi(c.Caller)) return FileErrors.Of("not_released");
        if (!access.Within(c.UserId, "write", 120)) return FileErrors.Of("rate_limited");
        if (c.In.Paths is not { Length: > 0 and <= FileLimits.MaxNames }) return FileErrors.Of("invalid_request");
        if (PlaceAccess.NormalizeAll(c.In.Paths) is not { } paths) return FileErrors.Of("invalid_path");
        var same = string.IsNullOrEmpty(c.In.TargetPlace) || c.In.TargetPlace == c.In.Place;
        try
        {
            var from = await access.OpenAsync(c.Caller, c.In.Place, null, null, c.Ct);
            await using var src = from.Session;
            var to = same ? from : await access.OpenAsync(c.Caller, c.In.TargetPlace, null, null, c.Ct);
            await using var dst = same ? null : to.Session;
            if (RemotePath.Normalize(c.In.TargetDir, to.Session.HomeDirectory) is not { } dir) return FileErrors.Of("invalid_path");
            var (files, first, merges) = await FileTransfer.TakenAsync(src, to.Session, paths, dir, same, FileLimits.Default, c.Ct);
            return new TakenView(files, first, merges, to.Session is ILocalFiles);
        }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
    }
}

public sealed record TakenView(int Files, string? First, bool Merges, bool Bin);

/// <summary>
/// Replacing a file in an own place keeps the former one in the recycle bin (the plan's "Alte Fassung beim Überschreiben in den Papierkorb", decision 113). The new one is written whole beside it first; only then the former one goes to the bin and the new one gets
/// the name, so there is no moment with half a file, and when the name cannot be given the former one comes back. A machine has no bin: there the file is replaced for good. A bin on another disk cannot take it by a rename: that is <c>trash_other_disk</c> unless the replacing is <c>final</c>, which the explorer and the editor ask for in words.
/// </summary>
internal static class FormerVersion
{
    public static Task<long> ReplaceAsync(TrashBin bin, IFileSession session, Guid user, string placeId, string path, Stream body, long maxBytes, bool final, CancellationToken ct, bool dropEmpty = false, Func<long, Task>? last = null) =>
        FileTransfer.WriteAtomicAsync(session, path, body, overwrite: true, maxBytes, FileLimits.Default.BufferSize, null, ct, last, keep: Keeper(bin, session, user, placeId, final, ct, dropEmpty));

    /// <summary>What keeps a replaced file of a place (upload, editor, paste, rename); null for a machine, which has no bin.</summary>
    public static KeepFormer? Keeper(TrashBin bin, IFileSession session, Guid user, string placeId, bool final, CancellationToken ct, bool dropEmpty = false) => session is not ILocalFiles local ? null : async (former, take) =>
    {
        Guid? kept = null;
        try { kept = await bin.TrashAsync(local, user, placeId, former.Path, former, ct); }
        catch (RemoteFileException e) when (final && e.Error == RemoteFileError.OtherDevice) { /* the person knows: replaced for good */ }
        try { await take(kept is null); }
        catch when (kept is not null)
        {
            if ((await bin.FindAsync(user, [kept.Value], CancellationToken.None)).FirstOrDefault() is { } row) await bin.RestoreAsync(local, user, row, CancellationToken.None);
            throw;
        }
        // nothing to keep only when what really lies in the bin is empty: an earlier look ("it had no bytes") may be old by now
        if (dropEmpty && kept is not null && (await bin.FindAsync(user, [kept.Value], CancellationToken.None)).FirstOrDefault() is { IsDir: false } empty
            && bin.BytesOf(empty) is { } bytes && new FileInfo(bytes).Length == 0) await bin.PurgeAsync(user, [empty], CancellationToken.None);
    };
}

/// <summary>
/// An upload: the raw body is streamed under a temporary name (<c>.files-….part</c>) next to the target and renamed when all of it arrived; a failure or too large a body removes the temporary file. An existing target only with <c>Overwrite</c>
/// (the page asks). At most 3 transfers at once per person, 60 per minute. The body is limited to the setting <c>files.max_mb</c> by the door before anything is read.
/// </summary>
[NoTool("the explorer is the person's own window on machines, not a tool (decision 9)")]
public sealed class UploadFile(PlaceAccess access, TrashBin bin) : Service<UploadInput, UploadedView>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<UploadedView>> Run(Call<UploadInput> c)
    {
        if (!access.Within(c.Caller, "transfer", 60)) return FileErrors.Of("rate_limited");
        OpenedPlace opened;
        try { opened = await access.OpenForAsync(c.Caller, c.In.Place, null, null, c.Ct); }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        await using var session = opened.Session;
        var place = opened.Place;
        var config = await access.Settings.ReadAsync(c.Ct);
        if (await access.WriteGateAsync(c.UserId, place, "upload", c.In.Dir) is { } denied) return denied;
        if (!RemotePath.ValidName(c.In.Name)) return FileErrors.Of("invalid_name");
        if (c.In.Length is > 0 and var len && len > config.MaxBytes) return FileErrors.Of("too_large");
        var slot = PlaceAccess.Streams(c.Caller, "transfer");
        if (!access.Enter(c.UserId, slot, PlaceAccess.MaxStreams)) return FileErrors.Of("busy");
        string? target = null;
        try
        {
            var folder = RemotePath.Normalize(c.In.Dir, session.HomeDirectory);
            if (folder is null) return FileErrors.Of("invalid_path");
            target = RemotePath.Join(folder, c.In.Name!);
            var there = await session.StatAsync(folder, follow: true, c.Ct);
            if (there is null) return FileErrors.Of("not_found");
            if (there.Kind != RemoteKind.Directory) return FileErrors.Of("not_a_directory");
            var existed = await session.StatAsync(target, follow: false, c.Ct) is not null;
            if (session is ILocalFiles room) await room.EnsureRoomAsync(c.In.Length ?? 0, c.Ct);
            // a replacing upload is marked from its first line on: the history keeps it as long as a deletion
            if (await access.StartedAsync(c.UserId, place, "upload", target, 1, Changes.Level(place) ?? (existed ? "overwrite" : null)) is { } stopped) return stopped;
            // asked again after the whole body is here, right before it gets the name
            Func<long, Task>? last = c.In.Still is { } still ? _ => still(c.Ct) : null;
            // with "replace" the former file is looked for again when the new one is whole: one that came meanwhile is kept too, not replaced for good.
            // A drive makes an empty file first and writes it after (LOCK, or Windows' PUT of nothing): an empty former one holds nothing to keep
            var bytes = c.In.Overwrite ? await FormerVersion.ReplaceAsync(bin, session, c.UserId, place.Id, target, c.In.Body, config.MaxBytes, c.In.Final, c.Ct, dropEmpty: PlaceAccess.ByDriveKey(c.Caller), last)
                : await FileTransfer.WriteAtomicAsync(session, target, c.In.Body, overwrite: false, config.MaxBytes, FileLimits.Default.BufferSize, null, c.Ct, last);
            await access.AuditAsync(c.UserId, place, "upload", target, "ok", existed ? "overwrite" : null, 1);
            return new UploadedView(target, bytes, existed);
        }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge || !PlaceAccess.ByDriveKey(c.Caller)) { await access.AuditAsync(c.UserId, place, "upload", target ?? c.In.Dir, "failed", "too_large"); return FileErrors.Of("too_large"); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await access.AuditAsync(c.UserId, place, "upload", target ?? c.In.Dir, "failed", FileErrors.Code(e));
            return FileErrors.Of(e);
        }
        finally { access.Leave(c.UserId, slot); }
    }
}

/// <summary>
/// Saves the text of the editor over an EXISTING file (never creates one: a new file is an upload of nothing). At most 1 MiB (what the editor can read), also for the file that is there: an existing file over 1 MiB is <c>too_large</c>; a file that is no regular file, or that has a size other than the one the editor read, is not overwritten
/// (<c>changed</c>: somebody changed it meanwhile). The bytes go under a temporary name and are renamed when all arrived, as an upload does, so a failure never leaves half a file.
/// </summary>
[NoTool("the AI's tools are Files.Tools.SaveText and SaveTextOnMachine, which ask for the version that was read (decision 92)")]
public sealed class SaveText(PlaceAccess access, TrashBin bin) : Service<SaveTextInput, UploadedView>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<UploadedView>> Run(Call<SaveTextInput> c)
    {
        if (!access.Within(c.UserId, "transfer", 60)) return FileErrors.Of("rate_limited");
        var bytes = new System.Text.UTF8Encoding(false).GetBytes(c.In.Text ?? "");
        if (bytes.Length > FileLimits.Default.MaxPreview) return FileErrors.Of("too_large");
        OpenedPlace opened;
        try { opened = await access.OpenAsync(c.Caller, c.In.Place, null, null, c.Ct); }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        await using var session = opened.Session;
        var place = opened.Place;
        var config = await access.Settings.ReadAsync(c.Ct);
        if (await access.WriteGateAsync(c.UserId, place, "save", c.In.Path) is { } denied) return denied;
        string? target = null;
        try
        {
            target = RemotePath.Normalize(c.In.Path, session.HomeDirectory);
            if (target is null || target == "/") return FileErrors.Of("invalid_path");
            var there = await session.StatAsync(target, follow: false, c.Ct);
            if (there is null) return FileErrors.Of("not_found");
            if (there.Kind != RemoteKind.File) return FileErrors.Of("not_a_file");
            if (there.Size > FileLimits.Default.MaxPreview) return FileErrors.Of("too_large");       // the editor cannot have read it (A4-5)
            if (there.Size != c.In.Size) return FileErrors.Of("changed");
            if (await access.StartedAsync(c.UserId, place, "save", target, 1, Changes.Level(place)) is { } stopped) return stopped;
            await using var body = new MemoryStream(bytes);
            var written = await FormerVersion.ReplaceAsync(bin, session, c.UserId, place.Id, target, body, FileLimits.Default.MaxPreview, c.In.Final, c.Ct);
            await access.AuditAsync(c.UserId, place, "save", target, "ok", null, 1);
            return new UploadedView(target, written, true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await access.AuditAsync(c.UserId, place, "save", target ?? c.In.Path, "failed", FileErrors.Code(e));
            return FileErrors.Of(e);
        }
    }
}
