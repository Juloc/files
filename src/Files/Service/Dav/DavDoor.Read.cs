using Base.Web.Notifications;
using System.Globalization;
using System.Xml.Linq;
using Files.Explorer;

namespace Files.Dav;

internal static partial class DavDoor
{
    /// <summary>
    /// The body of an XML request: at most <see cref="DavXml.MaxBytes"/> and all of it within <see cref="DavLimits.BodyTimeout"/>. Null with the status of the refusal (413, 408); a client that stalls does not hold anything for longer.
    /// </summary>
    private static async Task<byte[]?> BodyAsync(Call c)
    {
        var buffer = new byte[DavXml.MaxBytes + 1];
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(c.Ct);
        limit.CancelAfter(c.Get<DavLimits>().BodyTimeout);
        int n;
        try { n = await c.Ctx.Request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, limit.Token); }
        catch (OperationCanceledException) when (!c.Ct.IsCancellationRequested) { End(c.Ctx, 408); return null; }
        if (n <= DavXml.MaxBytes) return buffer[..n];
        End(c.Ctx, 413);
        return null;
    }

    private static DavResource Resource(Call c, string? place, string path, RemoteEntry entry, string name)
    {
        var folder = entry.IsDirectory || (entry.Kind == RemoteKind.Link && entry.Resolved == RemoteKind.Directory);
        DateTimeOffset? modified = entry.Modified == DateTimeOffset.UnixEpoch ? null : entry.Modified;
        return new(Href(c, place, path, folder), name, folder, entry.Size, modified, entry.Made ?? modified, place is null ? [] : c.Locks.On(c.Space(place), path));
    }

    private static async Task PropFind(Call c)
    {
        var depth = c.Ctx.Request.Headers["Depth"].ToString();
        if (depth is not ("0" or "1")) { await Xml(c.Ctx, 403, DavXml.Error("propfind-finite-depth")); return; }
        var limits = c.Get<DavLimits>();
        var access = c.Get<PlaceAccess>();
        // a listing holds a folder in memory: a person has only so many at once, over all their computers
        if (!access.Enter(c.Caller.UserId, "drive-list", limits.ListingsAtOnce)) { End(c.Ctx, 503); return; }
        try { await ListAsync(c, depth, limits); }
        finally { access.Leave(c.Caller.UserId, "drive-list"); }
    }

    private static async Task ListAsync(Call c, string depth, DavLimits limits)
    {
        if (await BodyAsync(c) is not { } body) return;
        IReadOnlyList<XName>? asked = null;
        var namesOnly = false;
        if (body.Length > 0)
        {
            if (DavXml.Read(body) is not { } root || root.Name != DavXml.Dav + "propfind") { End(c.Ctx, 400); return; }
            if (root.Element(DavXml.Dav + "prop") is { } prop) asked = [.. prop.Elements().Select(e => e.Name).Distinct()];
            else namesOnly = root.Element(DavXml.Dav + "propname") is not null;
            if (asked is not null && (asked.Count > DavXml.MaxAsked || DavXml.WrittenLength(asked) > DavXml.MaxAskedLength)) { End(c.Ctx, 400); return; }
        }

        var target = c.Target;
        DavResource? self = null;
        IReadOnlyList<RemoteEntry> children = [];
        var folder = target.Path;
        if (!target.IsRoot)
        {
            if (target.Hidden) { End(c.Ctx, 404); return; }
            var (path, entry, refused) = await FindAsync(c, target.Place!, target.Path);
            if (refused is not null) { await Refuse(c, refused); return; }
            if (entry is null) { End(c.Ctx, 404); return; }
            folder = path;
            self = Resource(c, target.Place, path, entry, path == "/" ? target.Folder! : RemotePath.NameOf(path));
            if (depth == "1" && self.Folder)
            {
                var list = await c.Run<ListFolder, ListInput, FolderView>(new ListInput(target.Place, path));
                if (!list.Ok) { await Refuse(c, list.Error!); return; }
                children = list.Value.Entries;
            }
        }

        // the two folders stand under the names the person reads in the app
        (string Place, string Name)[] places = [];
        if (self is null && depth == "1")
        {
            var names = c.Get<DavFolders>().In((await c.Get<PersonTexts>().ForAsync(c.Caller.UserId, c.Ct)).Language);
            places = [.. PlaceAccess.OwnPlaces.Select(p => (p.Id, p.Id == FilePlaces.MineId ? names.Mine : names.Shared))];
        }

        // made one at a time while the answer is written
        IEnumerable<DavResource> Resources()
        {
            if (self is null)
            {
                yield return Resource(c, null, "/", PlaceFolder, "");
                foreach (var (place, name) in places) yield return Resource(c with { Target = new DavTarget(place, "/") { Folder = name } }, place, "/", PlaceFolder, name);
                yield break;
            }
            yield return self;
            // what cannot be a part of a path or stand in XML is not listed; a link shows as what it points to, one to anything else not at all
            foreach (var e in children)
                if (RemotePath.SafeSegment(e.Name) && DavXml.Carries(e.Name) && (e.Kind is RemoteKind.File or RemoteKind.Directory || e is { Kind: RemoteKind.Link, Resolved: RemoteKind.File or RemoteKind.Directory }))
                    yield return Resource(c, target.Place, RemotePath.Join(folder, e.Name), e, e.Name);
        }

        // measured first, so a too large answer is a refusal and not half an answer
        if (await DavXml.MultiStatusAsync(Stream.Null, Resources(), asked, namesOnly, c.Caller.SessionId, limits.MaxAnswer, c.Ct) > limits.MaxAnswer) { End(c.Ctx, 507); return; }
        c.Ctx.Response.StatusCode = 207;
        c.Ctx.Response.ContentType = "application/xml; charset=utf-8";
        await DavXml.MultiStatusAsync(c.Ctx.Response.Body, Resources(), asked, namesOnly, c.Caller.SessionId, long.MaxValue, c.Ct);
    }

    /// <summary>
    /// GET and HEAD. A file is ALWAYS a download of an unknown type with <c>nosniff</c> and a policy that runs and loads nothing, so a stored HTML or SVG file never runs as a page of the app. One range or the whole file.
    /// </summary>
    private static async Task Get(Call c, bool body)
    {
        var target = c.Target;
        if (target.IsFixed) { c.Ctx.Response.ContentLength = 0; End(c.Ctx, body ? 405 : 200); return; }
        if (target.Hidden) { End(c.Ctx, 404); return; }
        var (path, entry, refused) = await FindAsync(c, target.Place!, target.Path);
        if (refused is not null) { await Refuse(c, refused); return; }
        if (entry is null) { End(c.Ctx, 404); return; }
        if (entry.IsDirectory || entry is { Kind: RemoteKind.Link, Resolved: RemoteKind.Directory }) { c.Ctx.Response.ContentLength = 0; End(c.Ctx, body ? 405 : 200); return; }

        var h = c.Ctx.Response.Headers;
        var tag = DavXml.ETag(entry.Modified, entry.Size);
        h.ETag = tag;
        h.LastModified = entry.Modified.UtcDateTime.ToString("R", CultureInfo.InvariantCulture);
        if (c.Ctx.Request.Headers.IfNoneMatch.ToString() == tag) { End(c.Ctx, 304); return; }
        h.XContentTypeOptions = "nosniff";
        h.ContentSecurityPolicy = "default-src 'none'; sandbox";
        h["Cross-Origin-Resource-Policy"] = "same-origin";
        h.AcceptRanges = "bytes";
        h.ContentDisposition = FilePreview.ContentDisposition(RemotePath.NameOf(path));
        c.Ctx.Response.ContentType = "application/octet-stream";
        if (!body) { c.Ctx.Response.ContentLength = entry.Size; return; }

        var opened = await c.Run<OpenDownload, FileInput, OpenedFile>(new FileInput(target.Place, path));
        if (!opened.Ok) { h.Remove("Content-Disposition"); await Refuse(c, opened.Error!); return; }
        await using var file = opened.Value;
        var range = FilePreview.ResolveRange(c.Ctx.Request.Headers.Range.ToString(), c.Ctx.Request.Headers.ContainsKey("If-Range"), file.Length, allowed: true);
        if (range.Unsatisfiable)
        {
            h.ContentRange = $"bytes */{file.Length}";
            End(c.Ctx, 416);
            await file.DoneAsync(null);
            return;
        }
        var count = range.End - range.Start + 1;
        if (range.Partial) { c.Ctx.Response.StatusCode = 206; h.ContentRange = $"bytes {range.Start}-{range.End}/{file.Length}"; }
        c.Ctx.Response.ContentLength = count;
        await file.DoneAsync(await FileDoors.Send(c.Ctx, file.Stream, range.Start, count));
    }
}
