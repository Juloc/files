namespace Base.Ui;

/// <summary>
/// The pointer's menu outside of a table: a right click, a long press or the menu key on a tile (<see cref="EntryTiles"/>, <see cref="FileGrid"/>), a row of a list (<see cref="FileRow"/>) or a line of a <see cref="SideTree"/> opens its own menu at the
/// pointer, on one of several chosen ones the menu of the chosen (the page's bulk buttons). <see cref="SurfaceMenu"/> is the menu of the empty room. The browser's own menu stays in fields to type in and on marked words. Those parts
/// bring it with them; nothing is to be done.
/// </summary>
internal static class PointerMenu
{
    private static readonly Attr Mark = Attr.Data("menu-host"), Menu = Attr.Data("menu"), Surface = Attr.Data("menu-surface"), Value = Attr.Data("menu-value"), Name = Attr.Data("menu-name");

    /// <summary>Marks the element that is open in the tag being written as one with a menu of its own.</summary>
    public static void Host(ref Html h, string? menu = null, string value = "", string name = "")
    {
        h.Use("c/PointerMenu.js");
        h.Set(Mark, menu ?? "");
        if (menu is null) return;
        if (value.Length > 0) h.Set(Value, value);
        if (name.Length > 0) h.Set(Name, name);
    }

    /// <summary>A menu that waits (nothing of it shows or is read) until the pointer asks for it; a host names it.</summary>
    public static void Template(ref Html h, IReadOnlyList<MenuItem> items, string menu = "", bool surface = false)
    {
        h.Use("c/Menu.js");
        h.Open(Tag.Template); h.Set(Menu, menu); if (surface) h.Set(Surface, "");
        h.Open(Tag.BMenu); Ui.Menu.Begin(ref h, false);
        h.Open(Tag.Summary); h.Flag(Attr.Hidden); h.Close(Tag.Summary);
        Ui.Menu.Items(ref h, [.. items]);
        h.Close(Tag.Details); h.Close(Tag.BMenu);
        h.Close(Tag.Template);
    }
}

/// <summary>
/// The menu of the empty room of a page: a right click or a long press on it, not on a link, a key, a field or an entry with a menu of its own, opens these lines at the pointer; the menu key does so where nothing else has the focus. Put it once on the
/// page (the same acts as its bar). Without script the bar is the way.
/// </summary>
public sealed class SurfaceMenu(params MenuItem[] items) : IComponent
{
    public void Write(ref Html h)
    {
        if (items.Length == 0) return;
        h.Use("c/PointerMenu.js");
        PointerMenu.Template(ref h, items, surface: true);
    }
}
