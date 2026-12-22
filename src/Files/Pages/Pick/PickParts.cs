using Base.Core;
using Base.Service;
using Base.Ui;
using Files.Explorer;
using Microsoft.AspNetCore.Http;

namespace Files.Pick;

/// <summary>
/// What the pick and save windows say about who may frame them (decision 74, SEC-01): only the origin of the connected app the page is for, else nobody. The base's middleware allows the hub; here that is replaced for this answer, the platform's list too, so the policy
/// names exactly one origin or <c>'none'</c>. The opener is kept (<c>Cross-Origin-Opener-Policy: unsafe-none</c>), so the popup the person gets when the cookie does not reach the frame can still send its message to the window that opened it. No cache: a page holds tickets.
/// </summary>
internal static class PickFraming
{
    public static void Set(HttpContext ctx, string? origin)
    {
        ctx.Items.Remove(SecurityHeaders.PlatformFrameKey);
        if (origin is null) ctx.Items.Remove(SecurityHeaders.FrameKey); else ctx.Items[SecurityHeaders.FrameKey] = origin;
        ctx.Response.Headers.Remove("X-Frame-Options");
        SecurityHeaders.Apply(ctx);
        SecurityHeaders.KeepOpener(ctx);
        ctx.Response.Headers.CacheControl = "no-store";
    }
}

/// <summary>The addresses of the two windows: every link and form of a page keeps what the consumer asked for (<c>app</c>, and for the pick page <c>multiple</c> and <c>accept</c>, for the save page <c>name</c>, <c>size</c> and <c>from</c>).</summary>
internal static class PickLinks
{
    public const string PickRoute = "/pick", SaveRoute = "/save";

    public static string Of(string route, IEnumerable<(string Name, string? Value)> pairs) =>
        route + "?" + string.Join('&', pairs.Where(p => !string.IsNullOrEmpty(p.Value)).Select(p => p.Name + "=" + Uri.EscapeDataString(p.Value!)));
}

internal static class PickAttrs
{
    public static readonly Attr Kind = Attr.Data("pick"), Origin = Attr.Data("origin"), Result = Attr.Data("result");
}

/// <summary>
/// The frame of both windows: the part the base dialog shows, with nothing around it. Its attributes tell the script where messages go (<c>data-origin</c>, the one origin of the connected app, written by the server from the connection and never from the request) and,
/// after the person pressed the main button, what to send (<c>data-result</c>, the JSON of the tickets or the slot). The script is <c>PickPage.js</c> for both windows.
/// </summary>
internal sealed class PickFrame(string kind, string? origin, string? result, params IComponent[] inside) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("p/PickPage.js"); h.Use("p/PickPage.css");
        h.Open(Tag.Div); h.Class("pick-frame"u8); h.Set(PickAttrs.Kind, kind);
        if (origin is not null) h.Set(PickAttrs.Origin, origin);
        if (result is not null) h.Set(PickAttrs.Result, result);
        foreach (var part in inside) part.Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>"Sign in in a new window": the cookie of the session is <c>SameSite=Strict</c>, so a frame on another site has none. The link opens this same address as a window of its own (the opener stays, the script then sends its message to it).</summary>
internal sealed class PickPopupLink(string href) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.A); h.Class("btn"u8); h.Class("go"u8); h.Set(Attr.Href, href); h.Set(Attr.Target, "_blank"); h.Set(Attr.Rel, "opener"); h.Set(PickAttrs.Kind, "popup");
        Icon.Write(ref h, Ic.External);
        h.T("files.pick.popup_go");
        h.Close(Tag.A);
    }
}

/// <summary>
/// The rows of a folder, as the explorer's own list does it: a folder opens (a link), a file has a check box that belongs to the form of the window. Only regular files can be chosen (a link, a socket and the like are not shown); a name whose extension says it does not
/// match <c>accept</c> is not shown either. A name is data and is written as text (SEC-05).
/// </summary>
internal sealed class PickRows(IReadOnlyList<RemoteEntry> entries, Func<string, string> folderHref, IReadOnlyList<string> accept, string emptyKey) : IComponent
{
    public const int MaxRows = 300;

    public void Write(ref Html h)
    {
        var shown = entries.Where(e => e.IsOpenable || (e.Kind == RemoteKind.File && PickAccept.Offers(accept, e.Name))).Take(MaxRows).ToList();
        if (shown.Count == 0) { h.Open(Tag.P); h.Class("muted"u8); h.T(emptyKey); h.Close(Tag.P); return; }
        h.Open(Tag.Ul); h.Class("list"u8);
        foreach (var e in shown)
        {
            h.Open(Tag.Li);
            if (e.IsOpenable)
            {
                h.Open(Tag.A); h.Class("row"u8); h.Class("wrap"u8); h.Set(Attr.Href, folderHref(e.Path));
                h.Open(Tag.Span); h.Class("dot"u8); Icon.Write(ref h, Ic.Folder); h.Close(Tag.Span);
                h.Open(Tag.Div); h.Class("g"u8); h.Open(Tag.Span); h.Class("rn"u8); h.Text(e.Name); h.Close(Tag.Span); h.Close(Tag.Div);
                Icon.Write(ref h, Ic.Right);
                h.Close(Tag.A);
            }
            else
            {
                h.Open(Tag.Label); h.Class("row"u8); h.Class("wrap"u8);
                h.Open(Tag.Span); h.Class("dot"u8); Icon.Write(ref h, "file"); h.Close(Tag.Span);
                h.Open(Tag.Div); h.Class("g"u8);
                h.Open(Tag.Span); h.Class("rn"u8); h.Text(e.Name); h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("rm"u8); h.Bytes(e.Size); h.Text(" · "); h.At(e.Modified); h.Close(Tag.Span);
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
