using Base.Ui;

namespace Files.Explorer;

/// <summary>The pages of a long list: the first, the neighbours and the last as plain links.</summary>
internal sealed class PageLinks(Func<int, string> href, int at, int pages) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Nav); h.Class("fx-pages"u8); h.AttrT(Attr.AriaLabel, "files.pages");
        if (at > 1) { Link(ref h, href(1), Ic.Left, "files.page_first", "1"); Link(ref h, href(at - 1), null, "files.page_back", null); }
        h.Open(Tag.Span); h.Class("muted"u8); h.T("files.page_of", [("page", at), ("pages", pages)]); h.Close(Tag.Span);
        if (at < pages) { Link(ref h, href(at + 1), null, "files.page_next", null); Link(ref h, href(pages), null, "files.page_last", pages.ToString()); }
        h.Close(Tag.Nav);
    }

    private static void Link(ref Html h, string address, string? icon, string labelKey, string? number)
    {
        h.Open(Tag.A); h.Class("btn"u8); h.Class("ghost"u8); h.Set(Attr.Href, address); h.AttrT(Attr.AriaLabel, labelKey); h.AttrT(Attr.Title, labelKey);
        if (number is not null) h.Text(number); else h.T(labelKey);
        h.Close(Tag.A);
    }
}

/// <summary>A folder as tiles or as a compact list of names (decision 60): the box that chooses, the picture and name as one link, and the entry's menu.</summary>
internal sealed class Tiles(IReadOnlyList<Tile> tiles, bool names) : IComponent
{
    public void Write(ref Html h)
    {
        if (tiles.Count == 0) { new EmptyState("folder", "files.empty_folder", "files.empty_folder_text").Write(ref h); return; }
        h.Open(Tag.Ul); h.Class(names ? "fx-names"u8 : "fgrid"u8); h.AttrT(Attr.AriaLabel, "files.title");
        foreach (var t in tiles) t.Write(ref h);
        h.Close(Tag.Ul);
    }
}

internal delegate void EntryPicture(ref Html h, FilePlace place, RemoteEntry e);

internal sealed class Tile(string href, RemoteEntry entry, FilePlace place, string form, Menu menu, EntryPicture picture) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Li); h.Class("fx-tile"u8);
        h.Open(Tag.Input); h.Class("t-check"u8); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, "p"); h.Set(Attr.Value, entry.Path); h.Set(Attr.FormId, form); h.Set(Attr.AriaLabel, entry.Name); h.Close(Tag.Input);
        h.Open(Tag.A); h.Set(Attr.Href, href);
        picture(ref h, place, entry);
        h.Open(Tag.Span); h.Class("fx-nm"u8); if (entry.IsOpenable) h.Set(Attr.Data("dir"), entry.Path); Files.Drive.DriveShared.WriteName(ref h, place.Id, entry.Path, entry.Name); h.Close(Tag.Span);
        h.Close(Tag.A);
        h.Open(Tag.Span); h.Class("fx-tile-menu"u8); menu.Write(ref h); h.Close(Tag.Span);
        h.Close(Tag.Li);
    }
}

/// <summary>A picture of the chosen file.</summary>
internal sealed class Figure(string src) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Img); h.Class("fx-figure"u8); h.Set(Attr.Src, src); h.Set(Attr.Alt, ""); h.Close(Tag.Img);
    }
}

internal sealed class Stamped(DateTimeOffset at, string? by) : IComponent
{
    public void Write(ref Html h)
    {
        h.At(at);
        if (by is not null) { h.Text(" · "); h.Text(by); }
    }
}

/// <summary>Parts side by side, wrapping.</summary>
internal sealed class Row(params IComponent[] parts) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("cluster"u8);
        foreach (var p in parts) p.Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>A text with a number of the page in it (<c>{0}</c>), written in the person's format.</summary>
internal sealed class Counted(string key, long count) : IComponent
{
    public void Write(ref Html h) => h.T(key, [("0", Fmt.Number(ref h, count, 0))]);
}

/// <summary>What <c>FilesPage.js</c> needs to know of the folder: where it is, whether it may be written, and the words it says (I18N-01).</summary>
internal sealed class ScriptFacts(FilePlace place, string path, bool writable, Guid session) : IComponent
{
    private static readonly string[] Words = ["files.fx.uploading", "files.fx.replace_text", "files.fx.replace_gone", "files.fx.trashed_n", "files.fx.undo", "files.fx.path_copied",
        "files.fx.paste_n", "files.fx.took_copy_one", "files.fx.took_copy_n", "files.fx.took_copy_folder", "files.fx.took_copy_items", "files.fx.took_cut_one", "files.fx.took_cut_n", "files.fx.took_cut_folder", "files.fx.took_cut_items", "files.fx.cut_no"];
    private static readonly Attr DataPlace = Attr.Data("place"), DataDir = Attr.Data("dir"), DataWrite = Attr.Data("write"), DataOwn = Attr.Data("own"), DataNas = Attr.Data("nas"), DataWho = Attr.Data("who"), DataWhy = Attr.Data("why");

    public void Write(ref Html h)
    {
        h.Use("c/Toast.css");
        h.Open(Tag.Div); h.Set(Attr.Id, "fx-at"); h.Flag(Attr.Hidden);
        h.Set(DataPlace, place.Id); h.Set(DataDir, path); h.Set(DataWrite, writable ? "1" : "0");
        if (FilePlaces.IsLocal(place.Id)) h.Set(DataOwn, "1");
        if (place.Nas) h.Set(DataNas, "1");
        h.Set(DataWho, session.ToString("N"));          // what was copied or cut is this sign-in's only
        // why nothing can be pasted here, said on Ctrl+V
        if (!writable) h.AttrT(DataWhy, PlaceAccess.Refusal(place) is { } refusal ? "err.files." + refusal : "files.fx.paste_no_write");
        FxTexts.Write(ref h, Words);
        FxTexts.Write(ref h, FxTexts.ErrorCodes.Select(c => "err.files." + c));
        h.Close(Tag.Div);
    }
}
