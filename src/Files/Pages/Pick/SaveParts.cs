using Base.Ui;
using Files.Explorer;

namespace Files.Pick;

/// <summary>
/// The file the app wants to save: its name, where it comes from and its size, as a row. The server knows no name (it never stands in an address): the line keeps its height with a no-break space until the script writes the name the app says, as text
/// (<c>data-save-name</c>, SEC-05).
/// </summary>
internal sealed class SaveFileRow(string from, long size) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("row"u8); h.Class("wrap"u8);
        PickPicture.File(ref h, "", null, null);
        h.Open(Tag.Div); h.Class("g"u8);
        h.Open(Tag.Span); h.Class("rn"u8); h.Set(PickAttrs.SaveName, "1"); h.Text("\u00a0"); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("rm"u8);
        if (from.Length > 0) { h.T("files.save.from_app", ("name", from)); h.Text(" · "); }
        h.Bytes(size);
        h.Close(Tag.Span);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}

/// <summary>
/// "Ordner" of the save window: where the file goes, as the rows of one list: the suggested folder "Aus {from}" (at the top of My files only; it is made when the file is saved), this folder, the folders in it to open, and "Neuer Ordner" as the last row with a field for its name.
/// The rows that choose are radio buttons of one group <c>dest</c>; a folder to open is a link. The suggestion's text is also posted (<c>suggest</c>), because only the page knows it in the person's language.
/// </summary>
internal sealed class SaveFolders(FolderView folder, string from, Func<string, string> folderHref, string chosen, string newDir) : IComponent
{
    private static readonly Attr Dest = Attr.NameOf;

    public void Write(ref Html h)
    {
        var top = folder.Place.Id == FilePlaces.MineId && folder.Path == "/" && from.Length > 0;
        var pick = chosen is "here" or "new" || (chosen == "suggest" && top) ? chosen : top ? "suggest" : "here";
        h.Open(Tag.Div); h.Class("field"u8);
        h.Open(Tag.Span); h.Class("field-label"u8); h.T("files.save.folder"); h.Close(Tag.Span);
        if (top) { h.Open(Tag.Input); h.Set(Attr.Type, "hidden"); h.Set(Attr.NameOf, "suggest"); h.AttrT(Attr.Value, "files.save.folder_from", ("from", from)); }
        h.Open(Tag.Ul); h.Class("list"u8); h.Class("v-rows"u8);
        if (top) { h.Open(Tag.Li); Row(ref h, "suggest", pick == "suggest", Ic.Inbox, "files.save.folder_from", from, "files.save.suggested", null); h.Close(Tag.Li); }
        h.Open(Tag.Li); Row(ref h, "here", pick == "here", Ic.Folder, "files.save.here", null, folder.Path == "/" ? FilePlaces.NameKey(folder.Place.Id) : null, folder.Path == "/" ? folder.Place.Name : folder.Path); h.Close(Tag.Li);
        foreach (var e in folder.Entries.Where(e => e.IsOpenable).Take(PickRows.MaxRows))
        {
            h.Open(Tag.Li);
            h.Open(Tag.A); h.Class("row"u8); h.Class("wrap"u8); h.Set(Attr.Href, folderHref(e.Path));
            PickPicture.Folder(ref h);
            h.Open(Tag.Div); h.Class("g"u8); h.Open(Tag.Span); h.Class("rn"u8); h.Text(e.Name); h.Close(Tag.Span); h.Close(Tag.Div);
            Icon.Write(ref h, Ic.Right);
            h.Close(Tag.A);
            h.Close(Tag.Li);
        }
        h.Open(Tag.Li);
        h.Open(Tag.Label); h.Class("row"u8); h.Class("wrap"u8);
        h.Open(Tag.Span); h.Class("dot"u8); Icon.Write(ref h, Ic.Plus); h.Close(Tag.Span);
        h.Open(Tag.Div); h.Class("g"u8);
        h.Open(Tag.Span); h.Class("rn"u8); h.T("files.save.new_folder"); h.Close(Tag.Span);
        h.Open(Tag.Input); h.Class("input"u8); h.Set(Attr.Type, "text"); h.Set(Attr.NameOf, "newdir"); h.Set(Attr.Maxlength, "150"); h.Set(Attr.Autocomplete, "off"); h.AttrT(Attr.Placeholder, "files.save.new_folder_name"); h.AttrT(Attr.AriaLabel, "files.save.new_folder_name"); h.Set(Attr.Value, newDir);
        h.Close(Tag.Div);
        h.Open(Tag.Input); h.Set(Attr.Type, "radio"); h.Set(Dest, "dest"); h.Set(Attr.Value, "new"); if (pick == "new") h.Flag(Attr.Checked); h.AttrT(Attr.AriaLabel, "files.save.new_folder");
        h.Close(Tag.Label);
        h.Close(Tag.Li);
        h.Close(Tag.Ul);
        h.Close(Tag.Div);
    }

    /// <summary>One choosing row: the name is a text key (with <paramref name="from"/> filling {from} when given), the line under it a key or a text of the data.</summary>
    private static void Row(ref Html h, string value, bool on, string icon, string nameKey, string? from, string? metaKey, string? metaText)
    {
        h.Open(Tag.Label); h.Class("row"u8); h.Class("wrap"u8);
        h.Open(Tag.Span); h.Class("dot"u8); Icon.Write(ref h, icon); h.Close(Tag.Span);
        h.Open(Tag.Div); h.Class("g"u8); h.Open(Tag.Span); h.Class("rn"u8); if (from is null) h.T(nameKey); else h.T(nameKey, ("from", from)); h.Close(Tag.Span); h.Open(Tag.Span); h.Class("rm"u8); if (metaKey is not null) h.T(metaKey); else h.Text(metaText ?? ""); h.Close(Tag.Span); h.Close(Tag.Div);
        h.Open(Tag.Input); h.Set(Attr.Type, "radio"); h.Set(Dest, "dest"); h.Set(Attr.Value, value); if (on) h.Flag(Attr.Checked);
        h.Close(Tag.Label);
    }
}
