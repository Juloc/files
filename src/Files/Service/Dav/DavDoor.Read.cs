using System.Globalization;
using System.Xml.Linq;
using Base.Web.Notifications;
using Files.Explorer;

namespace Files.Dav;

internal static partial class DavDoor
{
    /// <summary>The body of an XML request: at most <see cref="DavXml.MaxBytes"/>; null when it is larger.</summary>
    private static async Task<byte[]?> BodyAsync(Call c)
    {
        var buffer = new byte[DavXml.MaxBytes + 1];
        var n = await c.Ctx.Request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, c.Ct);
        return n > DavXml.MaxBytes ? null : buffer[..n];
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
        if (await BodyAsync(c) is not { } body) { End(c.Ctx, 413); return; }
        IReadOnlyList<XName>? asked = null;
        var namesOnly = false;
        if (body.Length > 0)
        {
            if (DavXml.Read(body) is not { } root || root.Name != DavXml.Dav + "propfind") { End(c.Ctx, 400); return; }
            if (root.Element(DavXml.Dav + "prop") is { } prop) asked = [.. prop.Elements().Select(e => e.Name).Distinct()];
            else namesOnly = root.Element(DavXml.Dav + "propname") is not null;
            if (asked is not null && (asked.Count > DavXml.MaxAsked || asked.Sum(n => n.LocalName.Length + n.NamespaceName.Length) > DavXml.MaxAskedLength)) { End(c.Ctx, 400); return; }
        }

        var resources = new List<DavResource>();
        var target = c.Target;
        if (target.IsRoot)
        {
            resources.Add(Resource(c, null, "/", PlaceFolder, ""));
            if (depth == "1")
            {
                var names = c.Get<DavFolders>().In((await c.Get<PersonTexts>().ForAsync(c.Caller.UserId, c.Ct)).Language);
                foreach (var place in PlaceAccess.OwnPlaces)
                {
                    var name = place.Id == FilePlaces.MineId ? names.Mine : names.Shared;
                    resources.Add(Resource(c with { Target = new DavTarget(place.Id, "/") { Folder = name } }, place.Id, "/", PlaceFolder, name));
                }
            }
        }
        else
        {
            if (target.Hidden) { End(c.Ctx, 404); return; }
            var (path, entry, refused) = await FindAsync(c, target.Place!, target.Path);
            if (refused is not null) { await Refuse(c, refused); return; }
            if (entry is null) { End(c.Ctx, 404); return; }
            var self = Resource(c, target.Place, path, entry, path == "/" ? target.Folder! : RemotePath.NameOf(path));
            resources.Add(self);
            if (depth == "1" && self.Folder)
            {
                var list = await c.Run<ListFolder, ListInput, FolderView>(new ListInput(target.Place, path));
                if (!list.Ok) { await Refuse(c, list.Error!); return; }
                // what cannot be a part of a path or stand in XML is not listed; a link shows as what it points to, one to anything else not at all
                foreach (var e in list.Value.Entries)
                    if (RemotePath.SafeSegment(e.Name) && DavXml.Carries(e.Name) && (e.Kind is RemoteKind.File or RemoteKind.Directory || e is { Kind: RemoteKind.Link, Resolved: RemoteKind.File or RemoteKind.Directory }))
                        resources.Add(Resource(c, target.Place, RemotePath.Join(path, e.Name), e, e.Name));
            }
        }
        await Xml(c.Ctx, 207, DavXml.MultiStatus(resources, asked, namesOnly, c.Caller.SessionId));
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
