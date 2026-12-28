using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web;
using Microsoft.AspNetCore.Http.Features;

namespace Files.Explorer;

/// <summary>
/// The doors of the explorer that carry the BODY of a file (<see cref="ExplorerPaths"/>): the download and the preview stream it out, the upload streams it in; nothing else (every rule is a service: <see cref="OpenDownload"/>, <see cref="OpenPreview"/>,
/// <see cref="UploadFile"/>, called through the request's scope with permission, step-up and counting). Downloads are ALWAYS an attachment of the type <c>application/octet-stream</c> with <c>nosniff</c>, so a stored HTML or SVG file never runs as a page
/// of this address; the preview is the one narrow inline answer of <see cref="FilePreview"/>. The upload takes the raw body (no form: a file of gigabytes must not be buffered), limited to <c>files.max_mb</c> before the first byte is read.
/// Errors are the base's <c>{"error": code}</c> with the status of their kind; a step-up that is due is the usual 403 <c>stepup.needed</c>.
/// </summary>
internal static class FileDoors
{
    public static void MapFileDoors(this IEndpointRouteBuilder app)
    {
        app.MapGet(ExplorerPaths.Download, ctx => Download(ctx)).ExcludeFromDescription();
        app.MapGet(ExplorerPaths.Preview, ctx => Preview(ctx)).ExcludeFromDescription();
        app.MapPost(ExplorerPaths.Upload, ctx => Upload(ctx)).ExcludeFromDescription();
    }

    /// <summary>The guard the doors share (as the base's JSON doors): a GET comes from this site (or typed in; <c>Sec-Fetch-Site</c> says so), a POST carries the own Origin and <c>X-Base: 1</c>; then the session. Null after the refusal was written.</summary>
    internal static async Task<RequestScope?> EnterAsync(HttpContext ctx, bool post)
    {
        var request = ctx.Request;
        ctx.Response.Headers.CacheControl = "no-store";
        var refused = post
            ? request.Headers[RequestChecks.Header] != "1" || !RequestChecks.SameOrigin(request) || !RequestChecks.FetchSiteOk(request)
            : request.Headers.TryGetValue("Sec-Fetch-Site", out var site) && site.ToString() is not ("same-origin" or "none");
        if (refused) { await HttpErrors.WriteAsync(ctx, FileErrors.Of("refused")); return null; }
        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        scope.SetClient(ctx.RequestServices.GetRequiredService<IClientReader>().Read(ctx));
        var app = ctx.RequestServices.GetRequiredService<AppId>();
        // the session of a window of the desk counts too, and a renewed one goes back to the browser (as in the base's own doors)
        var cookie = Cookies.ReadSession(app, request);
        var caller = await scope.ResolveCallerAsync(cookie.Value, ctx.RequestAborted);
        if (scope.NewSessionToken is { } fresh) Cookies.WriteSession(ctx.Response, request, app, fresh, cookie.Framed);
        if (caller is null) { await HttpErrors.WriteAsync(ctx, Error.Unauthorized()); return null; }
        return scope;
    }

    internal static string Q(HttpContext ctx, string name) => ctx.Request.Query[name].ToString();

    // ---- the download ----

    private static async Task Download(HttpContext ctx)
    {
        if (await EnterAsync(ctx, post: false) is not { } scope) return;
        var result = await scope.Run(ctx.RequestServices.GetRequiredService<OpenDownload>(), new FileInput(Q(ctx, "place"), Q(ctx, "path"), Q(ctx, "ticket")), ctx.RequestAborted);
        if (!result.Ok) { await HttpErrors.WriteAsync(ctx, result.Error!); return; }
        await using var file = result.Value;
        ctx.Response.ContentType = "application/octet-stream";
        ctx.Response.Headers.ContentDisposition = FilePreview.ContentDisposition(file.Name);
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
        ctx.Response.ContentLength = file.Length;
        var failure = await Send(ctx, file.Stream, 0, file.Length);
        await file.DoneAsync(failure);
    }

    /// <summary>Sends <paramref name="count"/> bytes from the stream in pieces; a failure or a short file aborts the connection (an incomplete file must never look complete). Returns the code of a failure, null when all went out; a cancel by the browser is "cancelled".</summary>
    internal static async Task<string?> Send(HttpContext ctx, Stream stream, long skip, long count, byte[]? head = null)
    {
        var ct = ctx.RequestAborted;
        long sent = 0;
        try
        {
            var buffer = new byte[FileLimits.Default.BufferSize];
            long position = head?.Length ?? 0;
            if (skip > 0 && stream.CanSeek) { stream.Seek(skip, SeekOrigin.Begin); position = skip; }
            while (position < skip)                                            // a stream that cannot seek: read and drop what lies before
            {
                var dropped = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, skip - position)), ct);
                if (dropped == 0) break;
                position += dropped;
            }
            if (head is not null && skip < head.Length && !(skip > 0 && stream.CanSeek))
            {
                var part = (int)Math.Min(head.Length - skip, count);
                await ctx.Response.Body.WriteAsync(head.AsMemory((int)skip, part), ct);
                sent += part;
            }
            while (sent < count)
            {
                var n = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, count - sent)), ct);
                if (n == 0) break;
                await ctx.Response.Body.WriteAsync(buffer.AsMemory(0, n), ct);
                sent += n;
            }
        }
        catch (OperationCanceledException) { return "cancelled"; }
        catch (Exception e) { ctx.Abort(); return FileErrors.Code(e); }
        if (sent < count) { ctx.Abort(); return "incomplete"; }
        return null;
    }

    // ---- the preview ----

    private static async Task Preview(HttpContext ctx)
    {
        if (await EnterAsync(ctx, post: false) is not { } scope) return;
        var result = await scope.Run(ctx.RequestServices.GetRequiredService<OpenPreview>(), new FileInput(Q(ctx, "place"), Q(ctx, "path"), Q(ctx, "ticket")), ctx.RequestAborted);
        if (!result.Ok) { await HttpErrors.WriteAsync(ctx, result.Error!); return; }
        await using var file = result.Value;
        var range = FilePreview.ResolveRange(ctx.Request.Headers.Range.ToString(), ctx.Request.Headers.ContainsKey("If-Range"), file.Length, allowed: !file.Root);
        if (range.Unsatisfiable)
        {
            ctx.Response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
            ctx.Response.Headers["Content-Range"] = $"bytes */{file.Length}";
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            await file.DoneAsync(null);
            return;
        }
        var type = file.Type!;
        // a part that does not start at the beginning is asked of a place that can give it (Google Drive), before the answer has begun
        (Stream Stream, long Before)? part = null;
        if (range.Partial && range.Start > 0 && file.Part is { } ask)
        {
            try { part = await ask(range.Start, range.End, ctx.RequestAborted); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                await file.DoneAsync(FileErrors.Code(e));
                await HttpErrors.WriteAsync(ctx, FileErrors.Of(e));
                return;
            }
        }
        await using var own = part?.Stream;
        var h = ctx.Response.Headers;
        ctx.Response.ContentType = type.ContentType;
        h["X-Content-Type-Options"] = "nosniff";
        // visiting the address itself runs nothing: sandbox without allow-scripts, nothing is loaded but images and media of the own origin (a page never frames it: frame-ancestors is in the general policy)
        // a PDF is the one exception to the sandbox: Chrome does not show its reader in a sandboxed document (the old JulOS found the same); the type is the server's, the policy still allows nothing but styles
        h["Content-Security-Policy"] = type.Kind == PreviewKind.Pdf ? "default-src 'none'; style-src 'unsafe-inline'" : "sandbox; default-src 'none'; img-src 'self'; media-src 'self'; style-src 'unsafe-inline'";
        h["Cross-Origin-Resource-Policy"] = "same-origin";
        h.ContentDisposition = FilePreview.ContentDisposition(file.Name, "inline");
        h.AcceptRanges = file.Root ? "none" : "bytes";
        var count = range.End - range.Start + 1;
        if (range.Partial) { ctx.Response.StatusCode = StatusCodes.Status206PartialContent; h.ContentRange = $"bytes {range.Start}-{range.End}/{file.Length}"; }
        ctx.Response.ContentLength = count;
        await file.DoneAsync(part is { } given ? await Send(ctx, given.Stream, given.Before, count) : await Send(ctx, file.Stream, range.Start, count, file.Head));
    }

    // ---- the upload ----

    private static async Task Upload(HttpContext ctx)
    {
        if (await EnterAsync(ctx, post: true) is not { } scope) return;
        // the largest body is the setting, read before the first byte of the body
        var config = await ctx.RequestServices.GetRequiredService<FilesSettings>().ReadAsync(ctx.RequestAborted);
        if (ctx.Request.ContentLength > config.MaxBytes) { await HttpErrors.WriteAsync(ctx, FileErrors.Of("too_large")); return; }
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = config.MaxBytes;
        ctx.Request.Body = new LimitedBody(ctx.Request.Body, config.MaxBytes);
        var input = new UploadInput(Q(ctx, "place"), Q(ctx, "dir"), Q(ctx, "name"), Q(ctx, "overwrite") is "1" or "final", ctx.Request.Body, ctx.Request.ContentLength, Final: Q(ctx, "overwrite") == "final");
        var result = await scope.Run(ctx.RequestServices.GetRequiredService<UploadFile>(), input, ctx.RequestAborted);
        if (!result.Ok) { await HttpErrors.WriteAsync(ctx, result.Error!); return; }
        ctx.Response.ContentType = "application/json; charset=utf-8";
        await ctx.Response.WriteAsync(JsonSerializer.Serialize(new { path = result.Value.Path, bytes = result.Value.Bytes, replaced = result.Value.Replaced }), Encoding.UTF8);
    }
}
