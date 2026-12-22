using Base.Ui;
using Files.Explorer;

namespace Files.Pick;

/// <summary>
/// The file the app wants to save: its name, where it comes from and its size, as a line. The server knows no name (it never stands in an address): the line keeps its height with a no-break space until the script writes the name the app says, as text
/// (<c>data-save-name</c>, SEC-05).
/// </summary>
internal static class SaveFileRow
{
    public static IComponent Of(string from, long size) => new FileLines(
        new FileLine(PickPicture.File("", null, null), new El(Tag.Span, new Text("\u00a0")).Set(PickAttrs.SaveName, "1"))
        {
            Sub = from.Length > 0 ? new Say("files.save.from_app", ("name", from)) : null,
            Size = size,
        });
}

/// <summary>
/// "Ordner" of the save window: where the file goes, as the lines of one list: the suggested folder "Aus {from}" (at the top of My files only; it is made when the file is saved), this folder, the folders in it to open, and "Neuer Ordner" as the last line with a field for its name.
/// The lines that choose are radio buttons of one group <c>dest</c>; a folder to open is a link. The suggestion's text is also posted (<c>suggest</c>), because only the page knows it in the person's language.
/// </summary>
internal static class SaveFolders
{
    public static IReadOnlyList<IComponent> Of(FolderView folder, string from, Func<string, string> folderHref, string chosen, string newDir)
    {
        var top = folder.Place.Id == FilePlaces.MineId && folder.Path == "/" && from.Length > 0;
        var pick = chosen is "here" or "new" || (chosen == "suggest" && top) ? chosen : top ? "suggest" : "here";
        var lines = new List<FileLine>();
        if (top) lines.Add(new FileLine(LinePicture.Of(Ic.Inbox), new Say("files.save.folder_from", ("from", from)), LineEnd.Radio("dest", "suggest", pick == "suggest")) { Sub = new T("files.save.suggested") });
        var here = folder.Path == "/" ? FilePlaces.NameKey(folder.Place.Id) : null;
        lines.Add(new FileLine(LinePicture.Of(Ic.Folder), new T("files.save.here"), LineEnd.Radio("dest", "here", pick == "here"))
        {
            Sub = here is not null ? new T(here) : new Text(folder.Path == "/" ? folder.Place.Name : folder.Path),
        });
        lines.AddRange(folder.Entries.Where(e => e.IsOpenable).Take(PickLines.MaxRows).Select(e => PickLines.Folder(e, folderHref)));
        lines.Add(new FileLine(LinePicture.Of(Ic.Plus), new T("files.save.new_folder"), LineEnd.Radio("dest", "new", pick == "new", new LineField("newdir", "files.save.new_folder_name", newDir))));
        var list = new FileLines(lines) { LabelKey = "files.save.folder" };
        return top ? [new SuggestField(from), list] : [list];
    }

    private sealed class SuggestField(string from) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Input); h.Set(Attr.Type, "hidden"); h.Set(Attr.NameOf, "suggest"); h.AttrT(Attr.Value, "files.save.folder_from", ("from", from));
        }
    }
}
