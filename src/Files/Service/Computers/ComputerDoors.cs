using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using Base.Accounts;
using Base.Service;
using Files.Dav;
using Microsoft.AspNetCore.Http.Features;

namespace Files.Computers;

/// <summary>
/// The two doors a computer uses while it is connected with one tap (docs/DRIVE.md): <c>POST /clients/connect</c> and <c>POST /clients/connect/ask</c>. No session: the cookie is never read. HTTPS only, and never for a browser (it sends <c>Origin</c> or
/// <c>Sec-Fetch-Site</c>), so no web site can start a request from a person's own address. A small form in, plain lines <c>word value</c> out, because a shell script reads them. Nothing of the body is ever logged.
/// </summary>
public static class ComputerDoors
{
    /// <summary>The largest body: a name or a secret.</summary>
    private const int MaxBody = 2048;

    /// <summary>Calls a minute of one address, before the database is asked (the real limits are <see cref="ComputerRequestRules.PerAddress"/> and the count of wrong secrets).</summary>
    private const int StartsPerMinute = 20, AsksPerMinute = 240;

    public static void MapComputerDoors(this IEndpointRouteBuilder app)
    {
        app.MapPost(DavPaths.ConnectStart, Start).ExcludeFromDescription();
        app.MapPost(DavPaths.ConnectAsk, Ask).ExcludeFromDescription();
    }

    private static async Task Start(HttpContext ctx)
    {
        if (await OpenAsync(ctx, "computer-start", StartsPerMinute, "name") is not { } sent) return;
        // the link is made of the stored address, never of the request's Host
        if (ClientScripts.Address(ctx.RequestServices.GetRequiredService<PasskeySite>()) is not { } address) { ctx.Response.StatusCode = StatusCodes.Status409Conflict; return; }
        var started = await sent.Scope.Run(ctx.RequestServices.GetRequiredService<StartComputerRequest>(), new ComputerStart(sent.Value, OwnAddress(ctx)), ctx.RequestAborted);
        if (!started.Ok) { Refuse(ctx, started.Error!); return; }
        var link = address + AllowComputerPage.Route + "?c=" + started.Value.Code;
        await WriteAsync(ctx,
        [
            ("device", started.Value.Device), ("number", started.Value.Number), ("link", link),
            ("wait", ComputerRequestRules.WaitSeconds.ToString(CultureInfo.InvariantCulture)), ("ends", ((int)ComputerRequestRules.Life.TotalSeconds).ToString(CultureInfo.InvariantCulture)),
            .. ComputerRequestRules.QrLines(link).Select(static line => ("qr", line)),
        ]);
    }

    private static async Task Ask(HttpContext ctx)
    {
        if (await OpenAsync(ctx, "computer-ask", AsksPerMinute, "device") is not { } sent) return;
        // not the request's own end: a computer that hangs up in this moment must not leave a key nobody was told about
        var asked = await sent.Scope.Run(ctx.RequestServices.GetRequiredService<AskComputerRequest>(), sent.Value, CancellationToken.None);
        if (!asked.Ok) { Refuse(ctx, asked.Error!); return; }
        if (asked.Value is not { Made: { } made, Person: { } person }) { await WriteAsync(ctx, [("state", asked.Value.Answer.ToString().ToLowerInvariant())]); return; }
        try { await ctx.RequestServices.GetRequiredService<ComputerNotice>().TellAsync(person, made, CancellationToken.None); }
        catch (Exception e)
        {
            // the key is made and used up: the computer gets it whether the person could be told or not
            ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ComputerDoors)).LogError("The word about a new computer could not be sent ({Type})", e.GetType().Name);
        }
        await WriteAsync(ctx, [("state", "key"), ("key", made.Token), ("name", ComputerRequestRules.OneLine(made.Name)), ("person", ComputerRequestRules.OneLine(made.PersonName))]);
    }

    /// <summary>What both doors begin with: the headers, HTTPS, no browser, the count per address, and the one field of the form. Null when the request was answered here.</summary>
    private static async Task<(RequestScope Scope, string Value)?> OpenAsync(HttpContext ctx, string bucket, int perMinute, string field)
    {
        Base.Service.SecurityHeaders.Apply(ctx);
        ctx.Response.Headers.CacheControl = "no-store";
        var request = ctx.Request;
        if (!request.IsHttps || request.Headers.ContainsKey("Origin") || request.Headers.ContainsKey("Sec-Fetch-Site")) { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return null; }
        var client = ctx.RequestServices.GetRequiredService<IClientReader>().Read(ctx);
        if (!ctx.RequestServices.GetRequiredService<Base.Web.RateLimit>().Allow(bucket, client.Address, perMinute, out var wait)) { Refuse(ctx, Base.Core.Error.TooMany(wait)); return null; }
        if (request.ContentType?.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) != true) { ctx.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType; return null; }
        if (request.ContentLength > MaxBody) { ctx.Response.StatusCode = StatusCodes.Status413PayloadTooLarge; return null; }
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = MaxBody;
        request.Body = new LimitedBody(request.Body, MaxBody);
        string value;
        try { value = (await request.ReadFormAsync(new FormOptions { ValueCountLimit = 8, KeyLengthLimit = 32, ValueLengthLimit = MaxBody }, ctx.RequestAborted))[field] is { Count: 1 } one ? one.ToString() : ""; }
        catch (InvalidDataException) { value = ""; }          // no form
        if (value.Length == 0) { ctx.Response.StatusCode = StatusCodes.Status400BadRequest; return null; }
        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        scope.SetClient(client);
        return (scope, value);
    }

    private static void Refuse(HttpContext ctx, Base.Core.Error error)
    {
        ctx.Response.StatusCode = error.Status;
        if (error.RetryAfter > 0) ctx.Response.Headers.RetryAfter = error.RetryAfter.ToString(CultureInfo.InvariantCulture);
    }

    private static Task WriteAsync(HttpContext ctx, IEnumerable<(string Word, string Value)> lines)
    {
        ctx.Response.ContentType = "text/plain; charset=utf-8";
        var text = new StringBuilder();
        foreach (var (word, value) in lines) text.Append(word).Append(' ').Append(value).Append('\n');
        return ctx.Response.WriteAsync(text.ToString(), CancellationToken.None);
    }

    /// <summary>The address of whoever asks, when it is surely their own (<see cref="ComputerRequestRules.OwnAddress"/>), else null: for the doors and for the page that compares.</summary>
    internal static string? OwnAddress(HttpContext ctx) =>
        ComputerRequestRules.OwnAddress(ClientInfo.Plain(ctx.Connection.RemoteIpAddress), ctx.Request.Headers.ContainsKey("X-Forwarded-For"), Gateways.Value);

    /// <summary>The gateways of this machine (in a container: Docker's), read once.</summary>
    private static readonly Lazy<IReadOnlyCollection<IPAddress>> Gateways = new(static () =>
    {
        try { return [.. NetworkInterface.GetAllNetworkInterfaces().SelectMany(static n => n.GetIPProperties().GatewayAddresses).Select(static g => g.Address)]; }
        catch (Exception e) when (e is NetworkInformationException or PlatformNotSupportedException or IOException) { return []; }
    });
}
