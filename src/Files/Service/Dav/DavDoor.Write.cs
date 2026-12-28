using Base.Core;
using Base.Service;
using Files.Explorer;
using Files.Trash;
using Microsoft.AspNetCore.Http.Features;

namespace Files.Dav;

internal static partial class DavDoor
{
    private const int LockedStatus = 423;

    /// <summary>The body of an upload that ends before the length the client announced is a broken one, never a shorter file.</summary>
    private sealed class Whole(Stream inner, long expected) : Stream
    {
        private long _read;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var n = await inner.ReadAsync(buffer, cancellationToken);
            _read += n;
            return n == 0 && !buffer.IsEmpty && _read < expected ? throw new IOException("The upload ended early.") : n;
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

    /// <summary>The refusals every change shares: the root and the two places stay, a hidden name is not made (403; a side file of macOS is taken and dropped by the method itself).</summary>
    private static bool Fixed(Call c)
    {
        if (!c.Target.IsFixed && (!c.Target.Hidden || c.Target.SideFile)) return false;
        End(c.Ctx, 403);
        return true;
    }

    private static bool IsFolder(RemoteEntry e) => e.IsDirectory || e is { Kind: RemoteKind.Link, Resolved: RemoteKind.Directory };

    /// <summary>Whether the folder a new entry goes into is there.</summary>
    private static async Task<bool> HasParent(Call c, string place, string path)
    {
        var parent = RemotePath.Parent(path);
        return parent == "/" || (await FindAsync(c, place, parent)).Entry is { } folder && IsFolder(folder);
    }

    private static async Task Put(Call c)
    {
        var request = c.Ctx.Request;
        // the root: nothing is made beside the two places; a place itself is a folder, which is not written over
        if (c.Target is { IsRoot: false, Path: "/" }) { End(c.Ctx, 405); return; }
        if (Fixed(c)) return;
        if (request.Headers.ContainsKey("Content-Range")) { End(c.Ctx, 400); return; }          // a piece of a file must never become the file
        var max = (await c.Get<FilesSettings>().ReadAsync(c.Ct)).MaxBytes;
        // macOS sends large files in chunks and says their length in a header of its own
        var announced = request.ContentLength ?? (long.TryParse(request.Headers["X-Expected-Entity-Length"].ToString(), out var x) && x >= 0 ? x : null);
        if (announced > max) { End(c.Ctx, 413); return; }
        if (c.Ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = max;
        if (c.Target.SideFile) { await request.Body.CopyToAsync(Stream.Null, c.Ct); End(c.Ctx, 201); return; }

        var place = c.Target.Place!;
        var (path, entry, refused) = await FindAsync(c, place, c.Target.Path);
        if (refused is not null) { await Refuse(c, refused); return; }
        if (entry is not null && IsFolder(entry)) { End(c.Ctx, 405); return; }
        if (c.Locks.Blocked(c.Space(place), path, c.Caller.SessionId, member: entry is null)) { End(c.Ctx, LockedStatus); return; }
        var ifNone = request.Headers.IfNoneMatch.ToString();
        var ifMatch = request.Headers.IfMatch.ToString();
        if ((ifNone == "*" && entry is not null) || (ifMatch.Length > 0 && (entry is null || (ifMatch != "*" && !ifMatch.Contains(DavXml.ETag(entry.Modified, entry.Size)))))) { End(c.Ctx, 412); return; }

        Stream body = new LimitedBody(request.Body, max);
        if (announced is { } expected) body = new Whole(body, expected);
        var result = await c.Run<UploadFile, UploadInput, UploadedView>(new UploadInput(place, RemotePath.Parent(path), RemotePath.NameOf(path), Overwrite: ifNone != "*", body, announced,
            Still: Still(c, () => c.Locks.Blocked(c.Space(place), path, c.Caller.SessionId, member: entry is null))));
        if (!result.Ok)
        {
            var status = StatusOf(result.Error!);
            // no folder to write into, or a name taken by something that is not replaced (a link that leads outside is not seen, only met)
            End(c.Ctx, status is 404 or 412 ? 409 : status);
            return;
        }
        End(c.Ctx, result.Value.Replaced ? 204 : 201);
    }

    private static async Task MakeCollection(Call c)
    {
        if (c.Target is { IsRoot: false, Path: "/" }) { End(c.Ctx, 405); return; }
        if (c.Target.IsFixed || c.Target.Hidden) { End(c.Ctx, 403); return; }
        var one = new byte[1];
        if (await c.Ctx.Request.Body.ReadAsync(one, c.Ct) > 0) { End(c.Ctx, 415); return; }
        var place = c.Target.Place!;
        var (path, entry, refused) = await FindAsync(c, place, c.Target.Path);
        if (refused is not null) { await Refuse(c, refused); return; }
        if (entry is not null) { End(c.Ctx, 405); return; }
        if (!await HasParent(c, place, path)) { End(c.Ctx, 409); return; }
        if (c.Locks.Blocked(c.Space(place), path, c.Caller.SessionId, member: true)) { End(c.Ctx, LockedStatus); return; }
        var made = await c.Run<MakeFolder, MakeFolderInput, string>(new MakeFolderInput(place, RemotePath.Parent(path), RemotePath.NameOf(path)));
        if (!made.Ok) { End(c.Ctx, StatusOf(made.Error!) is 412 ? 405 : StatusOf(made.Error!)); return; }
        End(c.Ctx, 201);
    }

    private static async Task Delete(Call c)
    {
        if (Fixed(c)) return;
        if (c.Target.SideFile) { End(c.Ctx, 204); return; }
        var place = c.Target.Place!;
        var (path, entry, refused) = await FindAsync(c, place, c.Target.Path);
        if (refused is not null) { await Refuse(c, refused); return; }
        if (entry is null) { End(c.Ctx, 404); return; }
        if (c.Locks.Blocked(c.Space(place), path, c.Caller.SessionId, tree: true, member: true)) { End(c.Ctx, LockedStatus); return; }
        var still = Still(c, () => c.Locks.Blocked(c.Space(place), path, c.Caller.SessionId, tree: true, member: true));
        var deleted = await c.Get<DeleteEntries>().ForAsync(c.Caller, new DeleteInput(place, [path], Recursive: true), c.Ct, still: still);
        if (!deleted.Ok) { await Refuse(c, deleted.Error!); return; }
        c.Locks.Drop(c.Space(place), path);
        End(c.Ctx, 204);
    }

    /// <summary>The Destination of MOVE and COPY: a path of this server or the whole address of it, on this door. Its path is read as it was sent, like the request's own.</summary>
    private static (int Status, DavTarget? Target) Destination(Call c)
    {
        var request = c.Ctx.Request;
        var text = request.Headers["Destination"].ToString();
        if (text.Length == 0) return (400, null);
        var path = text;
        if (path[0] != '/')
        {
            var scheme = text.IndexOf("://", StringComparison.Ordinal);
            if (scheme < 0 || !Uri.TryCreate(text, UriKind.Absolute, out var uri)) return (400, null);
            // another server, or this one over another way: not this door
            var here = Uri.TryCreate(request.Scheme + "://" + request.Host.Value, UriKind.Absolute, out var own) ? own : null;
            if (here is null || !uri.Scheme.Equals(here.Scheme, StringComparison.OrdinalIgnoreCase) || !uri.Host.Equals(here.Host, StringComparison.OrdinalIgnoreCase) || uri.Port != here.Port) return (502, null);
            var slash = text.IndexOf('/', scheme + 3);
            if (slash < 0) return (403, null);
            path = text[slash..];
        }
        if (path.IndexOfAny(['?', '#']) is >= 0 and var cut) path = path[..cut];
        var prefix = request.PathBase.ToUriComponent();
        if (prefix.Length > 0)
        {
            if (!path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase)) return (403, null);
            path = path[prefix.Length..];
        }
        var parsed = DavTarget.Parse(path, c.Get<DavFolders>());
        return parsed.Target is null ? (parsed.Status == 404 ? 403 : parsed.Status, null) : parsed;
    }

    private static async Task Transfer(Call c, bool move)
    {
        if (Fixed(c)) return;
        var (status, to) = Destination(c);
        if (to is null) { End(c.Ctx, status); return; }
        if (to.IsFixed || (to.Hidden && !to.SideFile)) { End(c.Ctx, 403); return; }
        var from = c.Target;
        if (from.SideFile)
        {
            // a side file that was never kept: moving it to another side file is nothing to do
            End(c.Ctx, to.SideFile ? 201 : 404);
            return;
        }
        // nothing real turns into a side file, which would be dropped
        if (to.SideFile) { End(c.Ctx, 403); return; }

        var (source, entry, refused) = await FindAsync(c, from.Place!, from.Path);
        if (refused is not null) { await Refuse(c, refused); return; }
        if (entry is null) { End(c.Ctx, 404); return; }
        var (target, there, refusedThere) = await FindAsync(c, to.Place!, to.Path);
        if (refusedThere is not null) { await Refuse(c, refusedThere); return; }
        var same = from.Place == to.Place;
        // onto itself, or a folder into itself
        if (same && (source == target || (IsFolder(entry) && RemotePath.IsInside(source, target)))) { End(c.Ctx, 403); return; }
        if (!await HasParent(c, to.Place!, target)) { End(c.Ctx, 409); return; }
        var overwrite = !c.Ctx.Request.Headers["Overwrite"].ToString().Equals("F", StringComparison.OrdinalIgnoreCase);
        if (there is not null)
        {
            if (!overwrite) { End(c.Ctx, 412); return; }
            // a folder is never replaced and never merged, as in the explorer: the client deletes it first (it then lies in the bin)
            if (IsFolder(there) || IsFolder(entry)) { End(c.Ctx, 409); return; }
        }
        var key = c.Caller.SessionId;
        bool Locked() => (move && c.Locks.Blocked(c.Space(from.Place), source, key, tree: true, member: true)) || c.Locks.Blocked(c.Space(to.Place), target, key, tree: true, member: there is null);
        if (Locked()) { End(c.Ctx, LockedStatus); return; }
        var still = Still(c, Locked);

        var name = RemotePath.NameOf(target);
        var folder = RemotePath.Parent(target);
        Error? error = null;
        // a folder copied with depth 0 is the folder alone
        if (!move && IsFolder(entry) && c.Ctx.Request.Headers["Depth"].ToString() == "0")
            error = (await c.Run<MakeFolder, MakeFolderInput, string>(new MakeFolderInput(to.Place, folder, name))).Error;
        else if (move && same)
            error = (await c.Get<RenameEntry>().ForAsync(c.Caller, new RenameInput(from.Place, source, name, overwrite), c.Ct, intoFolder: folder == RemotePath.Parent(source) ? null : folder, still: still)).Error;
        else
            error = (await c.Get<CopyEntries>().ForAsync(c.Caller, new CopyInput(from.Place, [source], to.Place, folder, move, overwrite), c.Ct, newName: name, still: still)).Error;
        if (error is not null) { End(c.Ctx, StatusOf(error)); return; }
        if (move) c.Locks.Drop(c.Space(from.Place), source);
        End(c.Ctx, there is null ? 201 : 204);
    }
}
