using System.Globalization;
using System.Xml.Linq;
using Files.Explorer;

namespace Files.Dav;

internal static partial class DavDoor
{
    /// <summary>The first "Second-n" of the Timeout header; "Infinite" is the longest there is.</summary>
    private static int? Timeout(Call c)
    {
        foreach (var part in c.Ctx.Request.Headers["Timeout"].ToString().Split(',', StringSplitOptions.TrimEntries))
        {
            if (part.Equals("Infinite", StringComparison.OrdinalIgnoreCase)) return DavLocks.MaxSeconds;
            if (part.StartsWith("Second-", StringComparison.OrdinalIgnoreCase) && long.TryParse(part.AsSpan(7), NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return (int)Math.Min(n, DavLocks.MaxSeconds);
        }
        return null;
    }

    private static async Task LockAnswer(Call c, DavLock made, string path, int status)
    {
        c.Ctx.Response.Headers["Lock-Token"] = "<" + made.Token + ">";
        await Xml(c.Ctx, status, DavXml.Locked(made, Href(c, c.Target.Place, path, folder: false)));
    }

    /// <summary>
    /// LOCK (exclusive write locks only, <see cref="DavLocks"/>). Without a body it gives the lock named in the If header more time. A name that is not there yet becomes an empty file first (RFC 4918 7.3), which Windows and macOS write afterwards.
    /// </summary>
    private static async Task Lock(Call c)
    {
        if (Fixed(c)) return;
        if (await BodyAsync(c) is not { } body) { End(c.Ctx, 413); return; }
        var place = c.Target.Place!;
        var key = c.Caller.SessionId;
        var space = c.Space(place);
        var (path, entry, refused) = c.Target.SideFile ? (c.Target.Path, null, null) : await FindAsync(c, place, c.Target.Path);
        if (refused is not null) { await Refuse(c, refused); return; }

        if (body.Length == 0)
        {
            var condition = c.Ctx.Request.Headers["If"].ToString();
            var at = condition.IndexOf("<opaquelocktoken:", StringComparison.Ordinal);
            var end = at < 0 ? -1 : condition.IndexOf('>', at);
            if (end < 0 || c.Locks.Refresh(space, path, key, condition[(at + 1)..end], Timeout(c)) is not { } longer) { End(c.Ctx, 412); return; }
            await LockAnswer(c, longer, path, 200);
            return;
        }

        if (DavXml.Read(body) is not { } root || root.Name != DavXml.Dav + "lockinfo") { End(c.Ctx, 400); return; }
        var depth = c.Ctx.Request.Headers["Depth"].ToString();
        if (depth is not ("" or "0" or "infinity")) { End(c.Ctx, 400); return; }
        var owner = DavXml.Clean(root.Element(DavXml.Dav + "owner")?.Value.Trim() ?? "");
        if (owner.Length > 200) owner = DavXml.Clean(owner[..200]);

        if (entry is null && !c.Target.SideFile && !await HasParent(c, place, path)) { End(c.Ctx, 409); return; }
        if (entry is null && c.Locks.Blocked(space, path, key, member: true)) { End(c.Ctx, LockedStatus); return; }
        var taken = c.Locks.Acquire(space, path, deep: depth != "0" && entry is not null && IsFolder(entry), key, c.Caller.UserId, owner, Timeout(c));
        if (taken.Lock is not { } made) { End(c.Ctx, taken.Full ? 507 : LockedStatus); return; }
        if (entry is null && !c.Target.SideFile)
        {
            var empty = await c.Run<UploadFile, UploadInput, UploadedView>(new UploadInput(place, RemotePath.Parent(path), RemotePath.NameOf(path), Overwrite: false, new MemoryStream(), 0));
            // somebody else was faster: the file is there, and the lock stands on it
            if (!empty.Ok && StatusOf(empty.Error!) != 412) { c.Locks.Release(space, path, key, made.Token); await Refuse(c, empty.Error!); return; }
        }
        await LockAnswer(c, made, path, entry is null ? 201 : 200);
    }

    private static async Task Unlock(Call c)
    {
        if (Fixed(c)) return;
        var token = c.Ctx.Request.Headers["Lock-Token"].ToString().Trim().TrimStart('<').TrimEnd('>');
        if (token.Length == 0) { End(c.Ctx, 400); return; }
        var place = c.Target.Place!;
        var path = c.Target.SideFile ? c.Target.Path : (await FindAsync(c, place, c.Target.Path)).Path;
        End(c.Ctx, c.Locks.Release(c.Space(place), path, c.Caller.SessionId, token) ? 204 : 409);
    }

    private static async Task PropPatch(Call c)
    {
        if (Fixed(c)) return;
        if (await BodyAsync(c) is not { } body) { End(c.Ctx, 413); return; }
        var place = c.Target.Place!;
        var (path, entry, refused) = c.Target.SideFile ? (c.Target.Path, null, null) : await FindAsync(c, place, c.Target.Path);
        if (refused is not null) { await Refuse(c, refused); return; }
        if (entry is null) { End(c.Ctx, 404); return; }
        if (c.Locks.Blocked(c.Space(place), path, c.Caller.SessionId)) { End(c.Ctx, LockedStatus); return; }
        List<XName> names = [];
        if (body.Length > 0)
        {
            if (DavXml.Read(body) is not { } root || root.Name != DavXml.Dav + "propertyupdate") { End(c.Ctx, 400); return; }
            names = [.. root.Elements().Where(e => e.Name == DavXml.Dav + "set" || e.Name == DavXml.Dav + "remove").Elements(DavXml.Dav + "prop").Elements().Select(e => e.Name).Distinct()];
        }
        await Xml(c.Ctx, 207, DavXml.Patched(Href(c, place, path, IsFolder(entry)), names));
    }
}
