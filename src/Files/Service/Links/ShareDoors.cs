using Base.Service;
using Base.Ui;
using Files.Explorer;

namespace Files.Links;

/// <summary>
/// <c>GET /s/{token}/file</c>: the bytes of a share link for a person without an account (decision 29, FILE-04). The token is the only proof; every refusal is the base's 404 (a guesser who misses too often gets a 429, as the base's public door).
/// The answer is an attachment of an unknown type with <c>nosniff</c> and a policy that allows nothing, in a sandbox; <c>?inline=1</c> shows a picture of the four types (by its bytes) and nothing else. No cache, no referrer, same-origin resources only.
/// // stopgap until base offers path share links (C-14).
/// </summary>
internal static class ShareDoors
{
    public static void MapShareDoors(this IEndpointRouteBuilder app) => app.MapGet(ExplorerPaths.ShareFile, ctx => Bytes(ctx)).ExcludeFromDescription();

    private static async Task Bytes(HttpContext ctx)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        scope.SetClient(ctx.RequestServices.GetRequiredService<IClientReader>().Read(ctx));
        var token = ctx.Request.RouteValues["token"]?.ToString();
        var inline = ctx.Request.Query["inline"].ToString() == "1";
        var result = await scope.Run(ctx.RequestServices.GetRequiredService<OpenShare>(), new ShareOpen(token, inline), ctx.RequestAborted);
        if (!result.Ok) { await ctx.RequestServices.GetRequiredService<ErrorPages>().WriteAsync(ctx, result.Error!); return; }
        await using var file = result.Value;
        var h = ctx.Response.Headers;
        h["X-Content-Type-Options"] = "nosniff";
        h["Referrer-Policy"] = "no-referrer";
        h["Cross-Origin-Resource-Policy"] = "same-origin";
        if (file.Type is { } picture)
        {
            ctx.Response.ContentType = picture.ContentType;
            h.ContentDisposition = FilePreview.ContentDisposition(file.Name, "inline");
            h["Content-Security-Policy"] = "sandbox; default-src 'none'; img-src 'self'; style-src 'unsafe-inline'";
        }
        else
        {
            ctx.Response.ContentType = "application/octet-stream";
            h.ContentDisposition = FilePreview.ContentDisposition(file.Name);
            h["Content-Security-Policy"] = "sandbox; default-src 'none'; style-src 'unsafe-inline'";
        }
        ctx.Response.ContentLength = file.Length;
        await file.DoneAsync(await FileDoors.Send(ctx, file.Stream, 0, file.Length, file.Head));
    }
}
