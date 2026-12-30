namespace Base.Ui;

/// <summary>
/// The pages of a long list as plain links in the middle: the first, the one before, "page 2 of 7", the next and the last. <paramref name="href"/> gives the address of a page. For a list the script fills as one scrolls, <c>Pager</c> is the part.
/// </summary>
public sealed class PageLinks(Func<int, string> href, int at, int pages) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("c/PageLinks.css");
        h.Open(Tag.Nav); h.Class("page-links"u8); h.AttrT(Attr.AriaLabel, "pagelinks.label");
        if (at > 1) { Link(ref h, href(1), "pagelinks.first", "1"); Link(ref h, href(at - 1), "pagelinks.back", null); }
        h.Open(Tag.Span); h.Class("muted"u8); h.T("pagelinks.of", [("page", at), ("pages", pages)]); h.Close(Tag.Span);
        if (at < pages) { Link(ref h, href(at + 1), "pagelinks.next", null); Link(ref h, href(pages), "pagelinks.last", pages.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        h.Close(Tag.Nav);
    }

    private static void Link(ref Html h, string address, string labelKey, string? number)
    {
        h.Open(Tag.A); h.Class("btn"u8); h.Class("ghost"u8); h.Set(Attr.Href, address); h.AttrT(Attr.AriaLabel, labelKey); h.AttrT(Attr.Title, labelKey);
        if (number is not null) h.Text(number); else h.T(labelKey);
        h.Close(Tag.A);
    }
}
