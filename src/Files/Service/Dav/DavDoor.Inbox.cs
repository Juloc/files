using Base.Core;
using Base.Service;
using Base.Web.Notifications;
using Files.Explorer;
using Files.Trash;
using Microsoft.AspNetCore.Http.Features;

namespace Files.Dav;

/// <summary>
/// "Send to": <c>PUT /dav/inbox/&lt;name&gt;</c>, behind the same key as the drive. The file lands in the inbox folder of My files (made on first use, named in the person's language, the name stays). A taken name gets a number, nothing is
/// overwritten; the answer is the name the file has. The work is done by <see cref="ReadEntry"/>, <see cref="MakeFolder"/> and <see cref="UploadFile"/> like any write of the drive.
/// </summary>
internal static partial class DavDoor
{
    private const int MaxNumber = 1000;

    private static readonly Error LockedFolder = new(ErrorKind.Conflict, "files.locked", "Another computer holds a lock there.");

    /// <summary>A stream that says whether any of it was read: a name that turns out taken can be retried only before.</summary>
    private sealed class Watched(Stream inner) : Stream
    {
        public bool Started { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Started = true;
            return await inner.ReadAsync(buffer, cancellationToken);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A name with a number in front of the ending, short enough for a file system (255 bytes): the part before the ending is cut.</summary>
    private static string NumberedInbox(string name, int n)
    {
        var ending = name.LastIndexOf('.') is > 0 and var dot && name.Length - dot <= 20 ? name[dot..] : "";
        var stem = name[..^ending.Length];
        while (true)
        {
            var whole = stem + ending;
            var numbered = n == 1 ? whole : TrashBin.Numbered(whole, n, isDir: false);
            if (System.Text.Encoding.UTF8.GetByteCount(numbered) <= 255 || stem.Length <= 1) return numbered;
            stem = stem[..(char.IsSurrogatePair(stem[^2], stem[^1]) ? ^2 : ^1)];
        }
    }

    private static async Task ReceiveInbox(HttpContext ctx, RequestScope scope, Caller caller)
    {
        var raw = ctx.Features.Get<IHttpRequestFeature>()?.RawTarget ?? "";
        var query = raw.IndexOf('?');
        if (DavTarget.InboxName(query < 0 ? raw : raw[..query]) is not { } name) { End(ctx, 400); return; }
        if (name.StartsWith('.')) { End(ctx, 403); return; }          // Files keeps no hidden names
        var request = ctx.Request;
        if (request.Headers.ContainsKey("Content-Range")) { End(ctx, 400); return; }
        var c = new Call(ctx, scope, caller, new DavTarget(FilePlaces.MineId, "/"), ctx.RequestServices.GetRequiredService<DavLocks>());
        var max = (await c.Get<FilesSettings>().ReadAsync(c.Ct)).MaxBytes;
        var announced = request.ContentLength;
        if (announced > max) { End(ctx, 413); return; }
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = max;

        var notice = c.Get<InboxNotice>();
        string? arrived = null;
        // the history says that it came from this computer, as for every other method
        using var through = FileAudit.Through(caller.Client ?? "");
        notice.Begin(caller.UserId);
        try
        {
            var (folder, refused) = await InboxFolderAsync(c);
            if (folder is null) { if (refused == LockedFolder) End(ctx, LockedStatus); else await Refuse(c, refused!); return; }

            Stream body = new LimitedBody(request.Body, max);
            if (announced is { } expected) body = new Whole(body, expected);
            var watched = new Watched(body);
            var names = c.Get<InboxNames>();
            // the folder is read once; a name it does not show (a link that leads outside, a later one) is met by the upload, before anything is read
            var listed = await c.Run<ListFolder, ListInput, FolderView>(new ListInput(FilePlaces.MineId, folder));
            if (!listed.Ok) { await Refuse(c, listed.Error!); return; }
            var there = listed.Value.Entries.Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
            for (var n = 1; n <= MaxNumber; n++)
            {
                var candidate = NumberedInbox(name, n);
                if (there.Contains(candidate) || !names.Take(caller.UserId, candidate)) continue;
                try
                {
                    var path = RemotePath.Join(folder, candidate);
                    if (c.Locks.Blocked(c.Space(FilePlaces.MineId), path, c.Caller.SessionId, member: true)) { End(ctx, LockedStatus); return; }
                    var result = await c.Run<UploadFile, UploadInput, UploadedView>(new UploadInput(FilePlaces.MineId, folder, candidate, Overwrite: false, watched, announced,
                        Still: Still(c, () => c.Locks.Blocked(c.Space(FilePlaces.MineId), path, c.Caller.SessionId, member: true))));          // asked again when the file is here: the key may be ended, the folder locked
                    if (result.Ok)
                    {
                        arrived = result.Value.Path;
                        ctx.Response.StatusCode = StatusCodes.Status201Created;
                        ctx.Response.ContentType = "text/plain; charset=utf-8";
                        await ctx.Response.WriteAsync(candidate, c.Ct);
                        return;
                    }
                    // taken by what cannot be seen (a link that leads outside) or meanwhile: the next number, as long as nothing was read
                    var status = StatusOf(result.Error!);
                    if (!watched.Started && result.Error!.Code.Split('.')[^1] is "exists" or "target_is_link" or "type_mismatch") continue;
                    End(ctx, status == 412 ? 409 : status);
                    return;
                }
                finally { names.Free(caller.UserId, candidate); }
            }
            End(ctx, 409);
        }
        catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested) { }
        finally { notice.End(caller.UserId, arrived); }
    }

    /// <summary>The inbox folder of the person, made when it is not there. A file that took its name leaves the file alone: the folder gets a number, which is then the stored name.</summary>
    private static async Task<(string? Folder, Error? Refused)> InboxFolderAsync(Call c)
    {
        var store = c.Get<InboxStore>();
        var stored = await store.ReadAsync(c.Caller.UserId, c.Ct);
        var wanted = stored ?? PersonTexts.Plain(await c.Get<PersonTexts>().ForAsync(c.Caller.UserId, c.Ct), "files.inbox.folder");
        for (var n = 1; n <= 100; n++)
        {
            var name = n == 1 ? wanted : TrashBin.Numbered(wanted, n, isDir: true);
            var path = "/" + name;
            var there = await c.Run<ReadEntry, FileInput, EntryView>(new FileInput(FilePlaces.MineId, path));
            if (there.Ok && !IsFolder(there.Value.Entry)) continue;
            if (!there.Ok)
            {
                if (c.Locks.Blocked(c.Space(FilePlaces.MineId), path, c.Caller.SessionId, member: true)) return (null, LockedFolder);
                if (StatusOf(there.Error!) != 404) return (null, there.Error);
                var made = await c.Run<MakeFolder, MakeFolderInput, string>(new MakeFolderInput(FilePlaces.MineId, "/", name));
                if (!made.Ok)
                {
                    // made by another file of the same moment; or the name is taken by what cannot be seen (a link that leads outside), like a file in the way
                    if (!(await c.Run<ReadEntry, FileInput, EntryView>(new FileInput(FilePlaces.MineId, path)) is { Ok: true } now && IsFolder(now.Value.Entry)))
                    {
                        if (made.Error!.Code.Split('.')[^1] == "exists") continue;
                        return (null, made.Error);
                    }
                }
            }
            if (name != stored) await store.SaveAsync(c.Caller.UserId, name, c.Ct);
            return (path, null);
        }
        return (null, FileErrors.Of("exists"));
    }
}
