using System.Text.Json;
using System.Text.Json.Serialization;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web;
using Files.Explorer;

namespace Files.Pick;

/// <summary>The body of <c>POST /pick/redeem</c>: the ticket, and the subject of the consumer's caller (null when the caller has none). The app is never in it: the door takes it from the key.</summary>
public sealed record RedeemBody(string? Ticket = null, string? Sub = null);

/// <summary>
/// The door <c>/api/files/v1</c> for other apps (decision 74, SEC-07, CONTRACT-03): the key of a connected app with the scope <c>files.pick</c> (<c>POST /pick/redeem</c>) or <c>files.save</c> (<c>PUT /save/{slot}</c>) opens it, a wrong, revoked or too weak key is a 401 before anything else.
/// The calling app is what <see cref="ConnectedApps.Current"/> says, never what a body or a header says; the key alone opens nothing, a ticket or a slot of THIS app is needed. Every refusal is <c>{"code","message"}</c> (404 not_found for everything that is not
/// the caller's to have, 409 changed, 413 too_large). Nothing is cached and no key or path is ever in an answer.
/// </summary>
public static class PickDoor
{
    public const string Prefix = "/api/files/v1", RedeemPath = "/pick/redeem", SavePath = "/save";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>The body of a save may be as large as the largest file the settings allow; the service holds it to the size of the slot.</summary>
    public static ApiDoor Door => new(Prefix, Check, FilesSettings.MaxMbLimit * 1024L * 1024L) { Refuse = WriteErrorAsync };

    private static ValueTask<bool> Check(HttpContext ctx) =>
        ctx.RequestServices.GetRequiredService<ConnectedApps>().PassAsync(ctx, ctx.Request.Path.StartsWithSegments(Prefix + SavePath, StringComparison.OrdinalIgnoreCase) ? PickScopes.Save : PickScopes.Pick);

    public static IEndpointRouteBuilder MapPickDoor(this IEndpointRouteBuilder routes)
    {
        var g = routes.MapGroup(Prefix);
        g.MapPost(RedeemPath, Redeem).ExcludeFromDescription();
        g.MapPut(SavePath + "/{slot}", Save).ExcludeFromDescription();
        return routes;
    }

    private static async Task Redeem(HttpContext ctx)
    {
        if (ConnectedApps.Current(ctx) is not { } connected) { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return; }
        ctx.Response.Headers.CacheControl = "no-store";
        if (ctx.Request.ContentType is not { } type || !type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) || ctx.Request.ContentLength is null or > 4096) { await Bad(ctx); return; }
        RedeemBody? body;
        try { body = await JsonSerializer.DeserializeAsync<RedeemBody>(ctx.Request.Body, Json, ctx.RequestAborted); }
        catch (Exception e) when (e is JsonException or BadHttpRequestException or InvalidDataException or NotSupportedException) { await Bad(ctx); return; }
        if (body is null || (body.Sub?.Length ?? 0) > 200) { await Bad(ctx); return; }
        long? max = null;
        if (ctx.Request.Headers.TryGetValue("X-Max-Bytes", out var header))
        {
            if (!long.TryParse(header.ToString(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var m)) { await Bad(ctx); return; }
            max = m;
        }
        var app = PickApps.Of(connected);
        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        var result = await scope.Run(ctx.RequestServices.GetRequiredService<RedeemPick>(), new RedeemInput(app.ConnectionId, app.App, body.Ticket, string.IsNullOrEmpty(body.Sub) ? null : body.Sub, max), ctx.RequestAborted);
        if (!result.Ok) { await Refuse(ctx, result.Error!); return; }
        await using var file = result.Value;
        ctx.Response.ContentType = "application/octet-stream";
        ctx.Response.Headers["X-File-Name"] = "UTF-8''" + Uri.EscapeDataString(file.Name);
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
        ctx.Response.ContentLength = file.Length;
        await file.DoneAsync(await FileDoors.Send(ctx, file.Stream, 0, file.Length));
    }

    private static async Task Save(HttpContext ctx)
    {
        if (ConnectedApps.Current(ctx) is not { } connected) { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return; }
        ctx.Response.Headers.CacheControl = "no-store";
        var sub = ctx.Request.Headers.TryGetValue("X-Hub-Subject", out var s) ? s.ToString() : null;
        if ((sub?.Length ?? 0) > 200) { await Bad(ctx); return; }
        var app = PickApps.Of(connected);
        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        var result = await scope.Run(ctx.RequestServices.GetRequiredService<StoreSave>(),
            new StoreInput(app.ConnectionId, app.App, ctx.Request.RouteValues["slot"]?.ToString(), string.IsNullOrEmpty(sub) ? null : sub, ctx.Request.Body, ctx.Request.ContentLength), ctx.RequestAborted);
        if (!result.Ok) { await Refuse(ctx, result.Error!); return; }
        var saved = result.Value;
        // the app's own address (the setting site.address, as base uses it: never what the Host header says); without one the address the request came to
        var own = ctx.RequestServices.GetRequiredService<PasskeySite>().Where?.Origin ?? $"{ctx.Request.Scheme}://{ctx.Request.Host}";
        var link = own + FileLinks.Entry(saved.Place, saved.Path);
        ctx.Response.ContentType = "application/json; charset=utf-8";
        await JsonSerializer.SerializeAsync(ctx.Response.Body, new { place = saved.Place, path = saved.Path, name = saved.Name, link }, Json, ctx.RequestAborted);
    }

    private static Task Bad(HttpContext ctx) => Refuse(ctx, Error.Invalid("invalid", "The request is not of the expected shape."));

    private static async Task Refuse(HttpContext ctx, Error error)
    {
        ctx.Response.StatusCode = error.Status;
        await WriteErrorAsync(ctx, error);
    }

    /// <summary>The body of every refusal of this door: <c>{"code","message"}</c>; the code of an explorer error loses its <c>files.</c> (<c>not_found</c>, <c>changed</c>, <c>too_large</c>). The status is the caller's.</summary>
    public static Task WriteErrorAsync(HttpContext ctx, Error error)
    {
        ctx.Response.ContentType = "application/json; charset=utf-8";
        var code = error.Code.StartsWith("files.", StringComparison.Ordinal) ? error.Code[6..] : error.Code;
        return JsonSerializer.SerializeAsync(ctx.Response.Body, new { code, message = error.Message }, Json, ctx.RequestAborted);
    }
}
