using System.Text.RegularExpressions;
using Base.Accounts;

namespace Files.Dav;

/// <summary>
/// The scripts a computer is set up with (<c>linux.sh</c> beside this file), sent as text with the app's own address put in (<c>site.address</c>, never the <c>Host</c> of the request). They hold no secret, so anybody may read them.
/// </summary>
public static partial class ClientScripts
{
    private const string AddressMark = "@APP_ADDRESS@";

    private static readonly string Linux = Read("clients/linux.sh");

    private static string Read(string name)
    {
        using var stream = typeof(ClientScripts).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"The script {name} is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    [GeneratedRegex(@"^https://[a-z0-9.-]+(:[0-9]+)?\z")]
    private static partial Regex Plain();

    /// <summary>The address a computer reaches the app at: the stored one when it is https and a plain host name (it goes into a shell command), else null.</summary>
    public static string? Address(PasskeySite site) => site.Where?.Origin is { } origin && Plain().IsMatch(origin) ? origin : null;

    /// <summary>Whether the stored address is the one this request came in at. Only compared: the request's host is never written anywhere.</summary>
    public static bool IsOpenAt(string address, HttpRequest request) => PasskeySite.Normalize(request.Scheme + "://" + request.Host.Value) == address;

    /// <summary>
    /// The one line a person types to set a Linux computer up. It fetches the script (curl, else wget; no redirect) and runs it only when a script came; else it says that it failed. Without more words the script asks for the person's "Allow";
    /// <paramref name="withKey"/> is the way with a key to paste, where a failure says that the key must NOT be pasted here, so it does not end up in the shell's history.
    /// </summary>
    public static string LinuxCommand(string address, bool withKey = false) =>
        $"sh -c 'u={address}{DavPaths.LinuxScript}; if command -v curl >/dev/null; then s=$(curl -fsS --proto =https \"$u\"); else s=$(wget -qO- --max-redirect=0 \"$u\"); fi; "
        + "case $s in \"#!/bin/sh\"*) exec sh -c \"$s\" \"$0\" \"$@\" ;; esac; echo \""
        + (withKey ? "Fehlgeschlagen. Den Schlüssel hier NICHT einfügen. / Failed: do NOT paste the key here." : "Fehlgeschlagen. Versuche es noch einmal. / Failed: try again.")
        + "\" >&2; exit 1' files" + (withKey ? " --key" : "");

    public static void MapClientScripts(this IEndpointRouteBuilder app) =>
        app.MapGet(DavPaths.LinuxScript, async (HttpContext ctx) =>
        {
            Base.Service.SecurityHeaders.Apply(ctx);
            ctx.Response.ContentType = "text/plain; charset=utf-8";
            ctx.Response.Headers.CacheControl = "no-store";
            var script = Address(ctx.RequestServices.GetRequiredService<PasskeySite>()) is { } address
                ? Linux.Replace(AddressMark, address)
                : "#!/bin/sh\necho 'This app has no https address yet. Ask the person who runs it.' >&2\nexit 1\n";
            await ctx.Response.WriteAsync(script, ctx.RequestAborted);
        }).ExcludeFromDescription();
}
