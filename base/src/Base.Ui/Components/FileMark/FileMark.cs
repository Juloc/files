namespace Base.Ui;

/// <summary>The words of a name, written by the page into the line of a <see cref="FileMark"/> (escaped by what it writes with).</summary>
public delegate void FileNameWriter(ref Html h);

/// <summary>
/// The small picture of a file or a folder in a list: a folder, the thumbnail of a picture, the ending of the name on the colour of its kind (<see cref="Kind"/>: <c>pdf</c>, <c>arc</c>, <c>txt</c>, <c>md</c>, <c>doc</c>, <c>xls</c>, <c>vid</c>,
/// <c>aud</c>), or a plain sheet. <see cref="Entry"/> puts it beside the name, which may be very long and breaks. Larger in a tile (<see cref="EntryTiles"/>).
/// </summary>
public sealed class FileMark : IComponent
{
    private static readonly string[] Kinds = ["pdf", "arc", "txt", "md", "doc", "xls", "vid", "aud"];
    private static readonly Attr DataDir = Attr.Data("dir"), Loading = Attr.Of("loading");

    public bool Folder { get; init; }

    /// <summary>The address of the thumbnail (an image of this server); null for none.</summary>
    public string? Thumb { get; init; }

    /// <summary>The kind of a file without a thumbnail; anything else draws the plain sheet.</summary>
    public string Kind { get; init; } = "";

    /// <summary>The ending of the name, written on the colour of its kind (at most four letters).</summary>
    public string Ending { get; init; } = "";

    public void Write(ref Html h)
    {
        h.Use("c/FileMark.css");
        h.Open(Tag.Span); h.Class("fmark"u8);
        if (Folder) Icon.Write(ref h, "folder");
        else if (Thumb is not null) { h.Class("fmark-thumb"u8); h.Open(Tag.Img); h.Set(Attr.Src, Thumb); h.Set(Attr.Alt, ""); h.Set(Loading, "lazy"); h.Set(Attr.Width, "20"); h.Set(Attr.Height, "20"); h.Close(Tag.Img); }
        else if (Array.IndexOf(Kinds, Kind) >= 0) { h.Class("fmark-badge"u8); h.Class("fmark-b-" + Kind); h.Text(Ending.Length > 4 ? Ending[..4] : Ending); }
        else Icon.Write(ref h, "file");
        h.Close(Tag.Span);
    }

    /// <summary>The picture and the name in one line: <paramref name="after"/> writes marks behind the name. <paramref name="dir"/> names the folder the line stands for (<c>data-dir</c>, for a script that drops things on it); <paramref name="dim"/> pales a hidden file.</summary>
    public void Entry(ref Html h, FileNameWriter name, FileNameWriter? after = null, string? dir = null, bool dim = false)
    {
        h.Use("c/FileMark.css");
        h.Open(Tag.Span); h.Class("fname"u8); if (dim) h.Class("dim"u8);
        if (dir is not null) h.Set(DataDir, dir);
        Write(ref h);
        h.Open(Tag.Span); h.Class("fname-text"u8); name(ref h); h.Close(Tag.Span);
        after?.Invoke(ref h);
        h.Close(Tag.Span);
    }
}
