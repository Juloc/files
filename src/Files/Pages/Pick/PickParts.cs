using Base.Core;
using Base.Service;
using Base.Ui;
using Files.Explorer;
using Microsoft.AspNetCore.Http;

namespace Files.Pick;

/// <summary>
/// What the pick and save windows say about who may frame them (decision 74, SEC-01): the origin of the connected app the page is for, and besides it what base allows for this Files app anyway, because the browser checks EVERY ancestor (an app shown inside a window of JulOS):
/// the connected hub and the origins of the hosting platform. For a page of no connected app nobody (<c>'none'</c>). The opener is kept (<c>Cross-Origin-Opener-Policy: unsafe-none</c>), so the popup the person gets when the cookie does not reach the frame can still send its message to the window that opened it. No cache: a page holds tickets.
/// </summary>
internal static class PickFraming
{
    public static void Set(HttpContext ctx, string? origin)
    {
        if (origin is null)
        {
            ctx.Items.Remove(SecurityHeaders.FrameKey);
            ctx.Items.Remove(SecurityHeaders.PlatformFrameKey);
        }
        else
        {
            // what the middleware keeps there is the connected hub's origin (only while it is connected and the app embeddable): it stays, the app's origin goes before it; the platform's list is left as it is
            var hub = ctx.Items.TryGetValue(SecurityHeaders.FrameKey, out var kept) && kept is string value ? value.Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
            ctx.Items[SecurityHeaders.FrameKey] = string.Join(' ', hub.Prepend(origin).Distinct(StringComparer.Ordinal));
        }
        ctx.Response.Headers.Remove("X-Frame-Options");
        SecurityHeaders.Apply(ctx);
        SecurityHeaders.KeepOpener(ctx);
        ctx.Response.Headers.CacheControl = "no-store";
    }
}

/// <summary>The addresses of the two windows: every link and form of a page keeps what the consumer asked for (<c>app</c>, and for the pick page <c>multiple</c> and <c>accept</c>, for the save page <c>size</c> and <c>from</c>, never a file name).</summary>
internal static class PickLinks
{
    public const string PickRoute = "/pick", SaveRoute = "/save";

    public static string Of(string route, IEnumerable<(string Name, string? Value)> pairs) =>
        route + "?" + string.Join('&', pairs.Where(p => !string.IsNullOrEmpty(p.Value)).Select(p => p.Name + "=" + Uri.EscapeDataString(p.Value!)));
}

/// <summary>A window of its own without a session goes to the sign-in and comes back; a frame stays and asks (the browser says which it is, <c>Sec-Fetch-Dest</c>).</summary>
internal static class PickSignIn
{
    public static bool Needed(PageContext c) => c.Caller is null && c.Request.Headers["Sec-Fetch-Dest"].ToString() == "document";
    public static string Address(string here) => "/sign-in?next=" + Uri.EscapeDataString(here);
}

internal static class PickAttrs
{
    public static readonly Attr Kind = Attr.Data("pick"), SaveName = Attr.Data("save-name");
    public static readonly (string Name, string Value)[] Cancel = [("data-cancel", "1")];
}

/// <summary>
/// The frame of both windows (base's <see cref="EmbeddedPage"/>): what the base dialog shows, with nothing around it. Its data attributes tell the script where messages go (<c>data-origin</c>, the one origin of the connected app, written by the server from the connection
/// and never from the request) and, after the person pressed the main button, what to send (<c>data-result</c>, the JSON of the tickets or the slot). <c>data-signed</c> is "0" on the page that asks to sign in (the script then waits for the window of the sign-in and loads
/// the frame again), <c>data-drive</c> is set on the page that offers "Google verbinden" (decision 79). The script is <c>PickPage.js</c> for both windows.
/// </summary>
internal static class PickFrame
{
    public static EmbeddedPage Of(string kind, string? origin, string? result, IReadOnlyList<IComponent> body, IComponent[]? foot = null, string? post = null, bool signedIn = true, bool awaitsDrive = false)
    {
        var data = new Dictionary<string, string> { ["pick"] = kind, ["signed"] = signedIn ? "1" : "0" };
        if (origin is not null) data["origin"] = origin;
        if (result is not null) data["result"] = result;
        if (awaitsDrive) data["drive"] = "connect";
        return new EmbeddedPage([new El(Tag.Div, [.. body]).Class("stack")], foot ?? []) { Post = post, Data = data, Script = "p/PickPage.js" };
    }
}

/// <summary>
/// "Anmelden": the sign-in never runs in a frame, so the link opens this same address as a window of its own; there it leads to the sign-in and back (<see cref="PickSignIn"/>), tells the frame that it may go on, and closes itself. On another site the frame gets no
/// cookie (<c>SameSite=Strict</c>) and does not go on; the window then stays, the person chooses in it, and the script hands the answer to this frame (the opener is kept, <c>OpenerPaths</c>).
/// </summary>
internal sealed class PickPopupLink(string href, string textKey = "files.pick.popup_go") : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.A); h.Class("btn"u8); h.Class("go"u8); h.Set(Attr.Href, href); h.Set(Attr.Target, "_blank"); h.Set(Attr.Rel, "opener"); h.Set(PickAttrs.Kind, "popup");
        Icon.Write(ref h, Ic.External);
        h.T(textKey);
        h.Close(Tag.A);
    }
}

/// <summary>"Abbrechen" in the foot of a window: a link that works without script; the script sends the app the message instead.</summary>
internal static class PickCancel
{
    public static LinkButton To(string href) => new(href, "files.pick.cancel", ButtonKind.Quiet) { IconName = Ic.X, Data = PickAttrs.Cancel };
}

/// <summary>What a person without a hub subject sees in either window: that the account must be connected with JulOS first, and "Abbrechen".</summary>
internal static class PickNoSubject
{
    public static EmbeddedPage Frame(string kind, string origin, string cancelHref) =>
        PickFrame.Of(kind, origin, null, [Notice.Info("err.files.pick_no_subject")], [PickCancel.To(cancelHref)]);
}

/// <summary>
/// The lines of a folder, as the explorer's own list does it: a folder opens (a link), a file has a check box that belongs to the form of the window. Only regular files can be chosen (a link, a socket and the like are not shown); a name whose extension says it does not
/// match <c>accept</c> is not shown either. A name is data and is written as text (SEC-05).
/// </summary>
internal static class PickLines
{
    public const int MaxRows = 300;

    public static IReadOnlyList<IComponent> Of(string place, IReadOnlyList<RemoteEntry> entries, Func<string, string> folderHref, IReadOnlyList<string> accept, string emptyKey)
    {
        var shown = entries.Where(e => e.IsOpenable || (e.Kind == RemoteKind.File && PickAccept.Offers(accept, e.Name))).Take(MaxRows).ToList();
        if (shown.Count == 0) return [new Muted(emptyKey)];
        var list = new FileLines([.. shown.Select(e => e.IsOpenable
            ? Folder(e, folderHref, place)
            : new FileLine(PickPicture.File(e.Name, place == FilePlaces.DriveId ? null : place, e.Path), new Text(e.Name), LineEnd.Check("p", e.Path)) { Size = e.Size >= 0 ? e.Size : null, At = e.Modified })]);          // no thumbnails of Drive
        return entries.Count > shown.Count && shown.Count == MaxRows ? [list, new Muted("files.pick.more")] : [list];
    }

    public static FileLine Folder(RemoteEntry e, Func<string, string> folderHref, string place = "") =>
        new(LinePicture.Folder, Files.Drive.DriveShared.NameKey(place, e.Path) is { } key ? new T(key) : new Text(e.Name), LineEnd.Link(folderHref(e.Path)));
}

/// <summary>The picture of a file's line: the thumbnail of a picture (<c>GET /api/files/thumb</c>), else base draws the ending of the name.</summary>
internal static class PickPicture
{
    private static readonly HashSet<string> Thumbs = new(["JPG", "JPEG", "PNG", "GIF", "WEBP"], StringComparer.Ordinal);

    /// <summary>With no place there is no thumbnail (the file is not in Files yet).</summary>
    public static LinePicture File(string name, string? place, string? path) =>
        LinePicture.File(name, place is not null && path is not null && Thumbs.Contains(FileTile.EndingOf(name))
            ? ExplorerPaths.Thumb + "?place=" + Uri.EscapeDataString(place) + "&path=" + Uri.EscapeDataString(path)
            : null);
}
