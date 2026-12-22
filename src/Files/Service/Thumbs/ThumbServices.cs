using Base.Core;
using Base.Service;
using Files.Explorer;
using Files.Links;

namespace Files.Thumbs;

/// <summary>
/// The thumbnail of a picture of a place (decision 31): the same session and the same access rules as <see cref="OpenPreview"/> (the person's own places, the file must be a file, at most <c>files.preview_mb</c>), and a picture by CONTENT, never by name
/// (<see cref="Pictures"/>). A root place never gets one (it reads only with a ticket). Everything that is not a thumbnail is the same <c>not_found</c>: a path outside the place, a folder, a file that is no picture, a broken or too large picture.
/// At most 600 a minute per person (a folder of pictures asks for many). The tag is made from the size and the time of the file, so a browser that has the current one gets a 304 before anything is read or rendered.
/// // stopgap until base offers path thumbnails (C-14).
/// </summary>
[NoTool("the explorer is the person's own window on machines, not a tool (decision 9)")]
public sealed class OpenThumb(PlaceAccess access, ThumbCache cache) : Service<ThumbInput, ThumbResult>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<ThumbResult>> Run(Call<ThumbInput> c)
    {
        if (!access.Within(c.UserId, "thumb", 600)) return FileErrors.Of("rate_limited");
        var file = RemotePath.Normalize(c.In.Path, null);
        if (file is null || file == "/") return FileErrors.Of("not_found");
        if (c.In.Place == FilePlaces.DriveId) return FileErrors.Of("not_found");          // no thumbnails of Drive (decision 78)
        OpenedPlace opened;
        try { opened = await access.OpenAsync(c.UserId, c.In.Place, null, null, c.Ct); }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of("not_found"); }
        await using var session = opened.Session;
        var place = opened.Place;
        if (place.Root) return FileErrors.Of("not_found");
        try
        {
            var entry = await session.StatAsync(file, follow: true, c.Ct);
            if (entry is null || entry.Kind != RemoteKind.File || entry.Size < 1) return FileErrors.Of("not_found");
            var config = await access.Settings.ReadAsync(c.Ct);
            if (entry.Size > config.PreviewBytes || entry.Size > config.MaxBytes) return FileErrors.Of("not_found");
            var key = ThumbCache.KeyOf(c.UserId, place.Id, file, entry.Size, entry.Modified);
            var etag = ThumbCache.EtagOf(key);
            if (c.In.IfNoneMatch is { } sent && sent.Contains(etag, StringComparison.Ordinal)) return new ThumbResult(etag, null);
            if (cache.Has(key)) return new ThumbResult(etag, cache.PathOf(key));
            if (!access.Enter(c.UserId, "thumb", 16)) return FileErrors.Of("busy");     // a folder of pictures asks for many at once; the cache renders 2 at a time, the rest wait their turn
            try
            {
                await using var stream = await session.OpenReadAsync(file, c.Ct);
                var (type, _) = await Pictures.ReadAsync(stream, c.Ct);
                if (type is null) return FileErrors.Of("not_found");
                if (stream.CanSeek) stream.Seek(0, SeekOrigin.Begin);
                else return FileErrors.Of("not_found");
                var failed = await cache.MakeAsync(key, stream, c.Ct);
                if (failed is not null) return FileErrors.Of(failed);
                return new ThumbResult(etag, cache.PathOf(key));
            }
            finally { access.Leave(c.UserId, "thumb"); }
        }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of("not_found"); }
    }
}
