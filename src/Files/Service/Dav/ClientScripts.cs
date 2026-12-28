using Base.Accounts;

namespace Files.Dav;

/// <summary>
/// The scripts a computer is set up with (<c>linux.sh</c> beside this file), sent as text with the app's own address put in (<c>site.address</c>, never the <c>Host</c> of the request). They hold no secret, so anybody may read them.
/// </summary>
internal static class ClientScripts
{
    private const string AddressMark = "@APP_ADDRESS@";

    private static readonly string Linux = Read("clients/linux.sh");

    private static string Read(string name)
    {
        using var stream = typeof(ClientScripts).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"The script {name} is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    /// <summary>The address a computer reaches the app at: the stored one when it is https, else null.</summary>
    public static string? Address(PasskeySite site) => site.Where?.Origin is { } origin && origin.StartsWith("https://", StringComparison.Ordinal) ? origin : null;

    /// <summary>The one line a person types to set a Linux computer up.</summary>
    public static string LinuxCommand(string address) => $"sh -c \"$(curl -fsSL {address}{DavPaths.LinuxScript})\"";

    public static void MapClientScripts(this IEndpointRouteBuilder app) =>
        app.MapGet(DavPaths.LinuxScript, async (HttpContext ctx) =>
        {
            Base.Service.SecurityHeaders.Apply(ctx);
            ctx.Response.ContentType = "text/plain; charset=utf-8";
            ctx.Response.Headers.CacheControl = "no-store";
            var script = Address(ctx.RequestServices.GetRequiredService<PasskeySite>()) is { } address
                ? Linux.Replace(AddressMark, address)
                : "echo 'This app has no https address yet. Ask the person who runs it.' >&2\nexit 1\n";
            await ctx.Response.WriteAsync(script, ctx.RequestAborted);
        }).ExcludeFromDescription();
}
