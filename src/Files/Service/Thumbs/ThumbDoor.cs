using Base.Service;
using Base.Web;
using Files.Explorer;

namespace Files.Thumbs;

/// <summary>
/// <c>GET /api/files/thumb?place=&amp;path=</c>: the thumbnail of a picture (<see cref="OpenThumb"/> holds every rule). The guard is the one of the other doors (<see cref="FileDoors.EnterAsync"/>). The answer is a JPEG with <c>nosniff</c>, a policy that allows
/// nothing, <c>Cache-Control: private, max-age=86400</c> and a tag; the browser's tag gets a 304. Everything that is no thumbnail is a 404 with the base's error shape (no reason is told), except a wait (429).
/// // stopgap until base offers path thumbnails (C-14).
/// </summary>
internal static class ThumbDoor
{
    public static void MapThumbDoor(this IEndpointRouteBuilder app) => app.MapGet(ExplorerPaths.Thumb, ctx => Thumb(ctx)).ExcludeFromDescription();

    private static async Task Thumb(HttpContext ctx)
    {
        if (await FileDoors.EnterAsync(ctx, post: false) is not { } scope) return;
        var tag = ctx.Request.Headers.IfNoneMatch.ToString();
        var result = await scope.Run(ctx.RequestServices.GetRequiredService<OpenThumb>(), new(FileDoors.Q(ctx, "place"), FileDoors.Q(ctx, "path"), tag.Length is > 0 and <= 200 ? tag : null), ctx.RequestAborted);
        if (!result.Ok)
        {
            await HttpErrors.WriteAsync(ctx, result.Error!.Code is "files.rate_limited" or "files.busy" ? result.Error : FileErrors.Of("not_found"));
            return;
        }
        var h = ctx.Response.Headers;
        h["X-Content-Type-Options"] = "nosniff";
        h["Content-Security-Policy"] = "default-src 'none'; sandbox";
        h["Cross-Origin-Resource-Policy"] = "same-origin";
        h.CacheControl = "private, max-age=86400";
        h.ETag = result.Value.Etag;
        if (result.Value.File is not { } path) { ctx.Response.StatusCode = StatusCodes.Status304NotModified; return; }
        FileStream stream;
        try { stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { h.Remove("ETag"); h.CacheControl = "no-store"; await HttpErrors.WriteAsync(ctx, FileErrors.Of("not_found")); return; }
        await using (stream)
        {
            ctx.Response.ContentType = "image/jpeg";
            ctx.Response.ContentLength = stream.Length;
            await stream.CopyToAsync(ctx.Response.Body, ctx.RequestAborted);
        }
    }
}
