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

    /// <summary>The name of its menu in <see cref="SideTree.Menus"/>: a right click, a long press or the menu key on the line opens it at the pointer. Null: none.</summary>
    public string? Menu { get; init; }

    /// <summary>What stands for <c>{v}</c> in the lines of that menu for this line (a path): as it is in values, encoded in addresses.</summary>
    public string Value { get; init; } = "";

    /// <summary>What stands for <c>{n}</c> (a name).</summary>
    public string Name { get; init; } = "";
}

/// <summary>
/// The places of a side menu as a tree: lines of the menu's own look (<c>nav-item</c>), each level a step in with a line at its side, a long name cut with dots. A line may carry a menu that a right click opens: the menus are written ONCE (<see cref="Menus"/>), each line fills in its own value. It stands in the side menu of the shell
/// (<see cref="SideSlot"/>). Without script the lines are plain links.
/// </summary>
public sealed class SideTree(IReadOnlyList<SideRow> rows) : IComponent
{
    private static readonly Attr DataBar = Attr.Data("bar"), DataOn = Attr.Data("on");

    /// <summary>The id of the box, for a script that reads its lines.</summary>
    public string? Id { get; init; }

    /// <summary>The menus of the lines by name, each written once; <c>{v}</c> and <c>{n}</c> in an address or a value are the line's <see cref="SideRow.Value"/> and <see cref="SideRow.Name"/>.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<MenuItem>> Menus { get; init; } = new Dictionary<string, IReadOnlyList<MenuItem>>();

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
            if (row.Menu is not null) PointerMenu.Host(ref h, row.Menu, row.Value, row.Name);
            Icon.Write(ref h, row.Icon);
            h.Open(Tag.Span); h.Class("grow"u8); if (row.TextKey is not null) h.T(row.TextKey); else h.Text(row.Text); h.Close(Tag.Span);
            h.Close(Tag.A);
        }
        while (open-- > 0) h.Close(Tag.Div);
        foreach (var (name, lines) in Menus) PointerMenu.Template(ref h, lines, name);
        h.Close(Tag.Div);
    }
}
