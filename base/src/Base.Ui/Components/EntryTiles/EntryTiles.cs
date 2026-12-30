namespace Base.Ui;

/// <summary>
/// One entry of <see cref="EntryTiles"/>: where it leads, the value its check box posts, its plain name, its picture, the writer of its name and its menu (the "⋯" at its corner; a right click and a long press open it at the pointer).
/// <see cref="Dir"/> names the folder the entry stands for (<c>data-dir</c>).
/// </summary>
public sealed record EntryTile(string Href, string Value, string Label, FileMark Mark, FileNameWriter Name, Menu Menu)
{
    public string? Dir { get; init; }
}

/// <summary>
/// A folder as tiles (a large picture, the name under it) or as a compact list of names in columns: a box that chooses, the picture and name as one link, and the entry's menu. The boxes belong to the form <paramref name="form"/> and are named
/// <paramref name="field"/>. An empty one shows <paramref name="empty"/>. Without script the boxes and the "⋯" work as they are.
/// </summary>
public sealed class EntryTiles(IReadOnlyList<EntryTile> tiles, string labelKey, string form, string field, IComponent empty) : IComponent
{
    /// <summary>A compact list of names instead of tiles.</summary>
    public bool Names { get; init; }

    public void Write(ref Html h)
    {
        h.Use("c/EntryTiles.css");
        h.Use("c/FileMark.css");
        if (tiles.Count == 0) { empty.Write(ref h); return; }
        h.Open(Tag.Ul); h.Class(Names ? "enames"u8 : "fgrid"u8); h.AttrT(Attr.AriaLabel, labelKey);
        foreach (var t in tiles)
        {
            h.Open(Tag.Li); h.Class("etile"u8); PointerMenu.Host(ref h);
            h.Open(Tag.Input); h.Class("t-check"u8); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, field); h.Set(Attr.Value, t.Value); h.Set(Attr.FormId, form); h.Set(Attr.AriaLabel, t.Label); h.Close(Tag.Input);
            h.Open(Tag.A); h.Set(Attr.Href, t.Href);
            t.Mark.Write(ref h);
            h.Open(Tag.Span); h.Class("fname-text"u8); if (t.Dir is not null) h.Set(Attr.Data("dir"), t.Dir); t.Name(ref h); h.Close(Tag.Span);
            h.Close(Tag.A);
            h.Open(Tag.Span); h.Class("etile-menu"u8); t.Menu.Write(ref h); h.Close(Tag.Span);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }
}

/// <summary>
/// The tray of a list that is no table (<see cref="EntryTiles"/>): the one bar (search, order, view) with the count at its end in one line, the entries under it, the look of a table's tray. Below 900 px the count, the order and "Choose" stand in one
/// line; the search takes its own line only when it was opened or words are in it.
/// </summary>
public sealed class ListTray(IComponent bar, IComponent count, params IComponent[] content) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("c/EntryTiles.css");
        h.Use("c/LeanBar.css");
        h.Open(Tag.Div); h.Class("list-tray"u8);
        h.Open(Tag.Div); h.Class("list-tray-bar"u8); h.Class("lean-bar"u8);
        bar.Write(ref h);
        h.Open(Tag.Div); h.Class("list-tray-count"u8); count.Write(ref h); h.Close(Tag.Div);
        h.Close(Tag.Div);
        foreach (var part in content) part.Write(ref h);
        h.Close(Tag.Div);
    }
}
