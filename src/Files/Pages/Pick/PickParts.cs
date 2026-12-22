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
    public static readonly Attr Kind = Attr.Data("pick"), Drive = Attr.Data("drive"), SaveName = Attr.Data("save-name"), Origin = Attr.Data("origin"), Result = Attr.Data("result"), Signed = Attr.Data("signed"), Loading = Attr.Of("loading");
}

/// <summary>
/// The frame of both windows: the part the base dialog shows, with nothing around it. Its attributes tell the script where messages go (<c>data-origin</c>, the one origin of the connected app, written by the server from the connection and never from the request) and,
/// after the person pressed the main button, what to send (<c>data-result</c>, the JSON of the tickets or the slot). The script is <c>PickPage.js</c> for both windows.
/// </summary>
internal sealed class PickFrame(string kind, string? origin, string? result, params IComponent[] inside) : IComponent
{
    /// <summary>False for the page that asks to sign in: the script then waits for the window of the sign-in and loads the frame again.</summary>
    public bool SignedIn { get; init; } = true;

    /// <summary>True for the page that offers "Google verbinden": the script then loads it again once the window of the connect says it is done (decision 79).</summary>
    public bool AwaitsDrive { get; init; }

    public void Write(ref Html h)
    {
        h.Use("p/PickPage.js"); h.Use("p/PickPage.css");
        h.Open(Tag.Div); h.Class("pick-frame"u8); h.Set(PickAttrs.Kind, kind);
        if (origin is not null) h.Set(PickAttrs.Origin, origin);
        if (result is not null) h.Set(PickAttrs.Result, result);
        h.Set(PickAttrs.Signed, SignedIn ? "1" : "0");
        if (AwaitsDrive) h.Set(PickAttrs.Drive, "connect");
        foreach (var part in inside) part.Write(ref h);
        h.Close(Tag.Div);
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

/// <summary>What a person without a hub subject sees in either window: that the account must be connected with JulOS first, and "Abbrechen".</summary>
internal static class PickNoSubject
{
    public static IComponent[] Parts(string cancelHref) =>
    [
        new El(Tag.Div, Notice.Info("err.files.pick_no_subject")).Class("pick-body").Class("stack"),
        new El(Tag.Div, new LinkButton(cancelHref, "files.pick.cancel", ButtonKind.Quiet) { IconName = Ic.X }).Class("pick-foot"),
    ];
}

/// <summary>
/// The rows of a folder, as the explorer's own list does it: a folder opens (a link), a file has a check box that belongs to the form of the window. Only regular files can be chosen (a link, a socket and the like are not shown); a name whose extension says it does not
/// match <c>accept</c> is not shown either. A name is data and is written as text (SEC-05).
/// </summary>
internal sealed class PickRows(string place, IReadOnlyList<RemoteEntry> entries, Func<string, string> folderHref, IReadOnlyList<string> accept, string emptyKey) : IComponent
{
    public const int MaxRows = 300;

    public void Write(ref Html h)
    {
        var shown = entries.Where(e => e.IsOpenable || (e.Kind == RemoteKind.File && PickAccept.Offers(accept, e.Name))).Take(MaxRows).ToList();
        if (shown.Count == 0) { h.Open(Tag.P); h.Class("muted"u8); h.T(emptyKey); h.Close(Tag.P); return; }
        h.Open(Tag.Ul); h.Class("list"u8); h.Class("v-rows"u8);
        foreach (var e in shown)
        {
            h.Open(Tag.Li);
            if (e.IsOpenable)
            {
                h.Open(Tag.A); h.Class("row"u8); h.Class("wrap"u8); h.Set(Attr.Href, folderHref(e.Path));
                PickPicture.Folder(ref h);
                h.Open(Tag.Div); h.Class("g"u8); h.Open(Tag.Span); h.Class("rn"u8); Files.Drive.DriveShared.WriteName(ref h, place, e.Path, e.Name); h.Close(Tag.Span); h.Close(Tag.Div);
                Icon.Write(ref h, Ic.Right);
                h.Close(Tag.A);
            }
            else
            {
                h.Open(Tag.Label); h.Class("row"u8); h.Class("wrap"u8);
                PickPicture.File(ref h, e.Name, place == FilePlaces.DriveId ? null : place, e.Path);          // no thumbnails of Drive
                h.Open(Tag.Div); h.Class("g"u8);
                h.Open(Tag.Span); h.Class("rn"u8); h.Text(e.Name); h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("rm"u8); if (e.Size >= 0) { h.Bytes(e.Size); h.Text(" · "); } h.At(e.Modified); h.Close(Tag.Span);
                h.Close(Tag.Div);
                h.Open(Tag.Input); h.Class("t-check"u8); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, "p"); h.Set(Attr.Value, e.Path);
                h.Close(Tag.Label);
            }
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        if (entries.Count > shown.Count && shown.Count == MaxRows) { h.Open(Tag.P); h.Class("muted"u8); h.T("files.pick.more"); h.Close(Tag.P); }
    }
}

/// <summary>The small picture at the start of a row, in the look of the base's file tile (<c>ft-pic</c>): a folder, the thumbnail of a picture (<c>GET /api/files/thumb</c>), or the ending of the name on the colour of its kind.</summary>
internal static class PickPicture
{
    private static readonly HashSet<string> Thumbs = new(["JPG", "JPEG", "PNG", "GIF", "WEBP"], StringComparer.Ordinal);

    public static void Folder(ref Html h) { h.Open(Tag.Span); h.Class("ft-pic"u8); h.Class("folder"u8); Icon.Write(ref h, Ic.Folder); h.Close(Tag.Span); }

    /// <summary>With no place there is no thumbnail (the file is not in Files yet).</summary>
    public static void File(ref Html h, string name, string? place, string? path)
    {
        var ending = FileTile.EndingOf(name);
        h.Open(Tag.Span); h.Class("ft-pic"u8); h.Class("file"u8);
        if (place is not null && path is not null && Thumbs.Contains(ending))
        {
            h.Open(Tag.Img); h.Set(Attr.Src, ExplorerPaths.Thumb + "?place=" + Uri.EscapeDataString(place) + "&path=" + Uri.EscapeDataString(path)); h.Set(Attr.Alt, ""); h.Set(PickAttrs.Loading, "lazy"); h.Close(Tag.Img);
        }
        else
        {
            h.Class(ending switch { "PDF" => "cat-8", "DOC" or "DOCX" or "ODT" => "cat-5", "XLS" or "XLSX" or "CSV" => "cat-2", "MP4" or "MOV" or "MKV" or "MP3" => "cat-1", _ => "cat-4" });
            if (ending.Length > 0) { h.Open(Tag.B); h.Text(ending); h.Close(Tag.B); } else Icon.Write(ref h, "file");
        }
        h.Close(Tag.Span);
    }
}
