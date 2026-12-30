namespace Base.Ui;

/// <summary>
/// One line of a <see cref="SideTree"/>: a link with its sign and its words (<paramref name="TextKey"/>, or <see cref="Text"/> from data), <see cref="Depth"/> steps in; or a quiet heading (<see cref="HeadKey"/>), which needs no link.
/// </summary>
public sealed record SideRow(string Href, string Icon, string? TextKey = null)
{
    /// <summary>Words of the data when there is no key; written escaped, and as the title of a line that is cut.</summary>
    public string Text { get; init; } = "";

    /// <summary>A heading above the next lines; a row with it is no link.</summary>
    public string? HeadKey { get; init; }

    /// <summary>How many levels under the line without one: each level steps in and has its line.</summary>
    public int Depth { get; init; }

    public bool Current { get; init; }

    /// <summary>The line holds what is open, without being it (<c>data-on</c>).</summary>
    public bool On { get; init; }

    /// <summary>Marks the line for a phone's bar (<c>data-bar</c>); empty: the mark alone.</summary>
    public string? BarKey { get; init; }

    public bool Bar { get; init; }

    /// <summary>Its own actions: a right click, a long press or the menu key on the line opens them at the pointer (<see cref="PointerMenu"/>).</summary>
    public IReadOnlyList<MenuItem>? Menu { get; init; }
}

/// <summary>
/// The places of a side menu as a tree: lines of the menu's own look (<c>nav-item</c>), each level a step in with a line at its side, a long name cut with dots. A line may carry a menu that a right click opens. It stands in the side menu of the shell
/// (<see cref="SideSlot"/>). Without script the lines are plain links.
/// </summary>
public sealed class SideTree(IReadOnlyList<SideRow> rows) : IComponent
{
    private static readonly Attr DataBar = Attr.Data("bar"), DataOn = Attr.Data("on");

    /// <summary>The id of the box, for a script that reads its lines.</summary>
    public string? Id { get; init; }

    public void Write(ref Html h)
    {
        h.Use("c/SideTree.css");
        h.Open(Tag.Div); if (Id is not null) h.Set(Attr.Id, Id); h.Class("side-tree"u8);
        var open = 0;
        foreach (var row in rows)
        {
            for (; open < row.Depth; open++) { h.Open(Tag.Div); h.Class("side-branch"u8); }
            for (; open > row.Depth; open--) h.Close(Tag.Div);
            if (row.HeadKey is not null) { h.Open(Tag.Div); h.Class("side-head"u8); h.T(row.HeadKey); h.Close(Tag.Div); continue; }
            h.Open(Tag.A); h.Class("nav-item"u8); h.Set(Attr.Href, row.Href); if (row.TextKey is null) h.Set(Attr.Title, row.Text); if (row.Current) h.Set(Attr.AriaCurrent, "page");
            if (row.On) h.Set(DataOn, "1");
            if (row.Bar) { if (row.BarKey is { Length: > 0 }) h.AttrT(DataBar, row.BarKey); else h.Set(DataBar, ""); }
            if (row.Menu is { Count: > 0 }) PointerMenu.Host(ref h);
            Icon.Write(ref h, row.Icon);
            h.Open(Tag.Span); h.Class("grow"u8); if (row.TextKey is not null) h.T(row.TextKey); else h.Text(row.Text); h.Close(Tag.Span);
            h.Close(Tag.A);
            if (row.Menu is { Count: > 0 } menu) PointerMenu.Template(ref h, menu);
        }
        while (open-- > 0) h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}
