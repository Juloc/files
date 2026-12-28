using Base.Ui;

namespace Files.Explorer;

/// <summary>
/// The look of a folder as the address and the account say it (decisions 116 and 144): the sort, the way, how it is shown and whether hidden entries show; and what the server does with a list of entries for it. Pure.
/// </summary>
internal sealed record FolderLook(string Sort, bool Descending, string As, bool Hidden)
{
    public static readonly string[] Sorts = ["name", "mod", "made", "type", "size"];
    public static readonly string[] Shapes = ["details", "list", "tiles"];

    /// <summary>The words of the address first, else what the account kept.</summary>
    public static FolderLook Of(Func<string, string?> query, Func<string, string?> kept)
    {
        var (sort, desc) = TableSort.Parse(query("sort") ?? kept("sort"), query("dir") ?? (kept("dir") == "-1" ? "desc" : "asc"), Sorts, "name", false);
        var shape = query("as") ?? kept("view");
        return new FolderLook(sort, desc, Shapes.Contains(shape) ? shape! : "details", (query("hidden") ?? kept("hidden")) == "1");
    }

    /// <summary>The entries in this order: "Shared with me" of Drive first, then folders, then files.</summary>
    public List<RemoteEntry> Order(IEnumerable<RemoteEntry> entries, string place)
    {
        var name = Comparer<string>.Create(RemotePath.NaturalCompare);
        var by = Comparer<RemoteEntry>.Create((a, b) =>
        {
            var c = Sort switch
            {
                "mod" => a.Modified.CompareTo(b.Modified),
                "made" => Nullable.Compare(a.Made, b.Made),
                "type" => string.CompareOrdinal(EntryKinds.Extension(a.Name), EntryKinds.Extension(b.Name)),
                "size" => a.Size.CompareTo(b.Size),
                _ => 0,
            };
            if (c == 0) c = name.Compare(a.Name, b.Name);
            return Descending ? -c : c;
        });
        return [.. entries.Where(e => Hidden || !e.Name.StartsWith('.')).OrderBy(e => Files.Drive.DriveShared.NameKey(place, e.Path) is null ? 1 : 0).ThenBy(e => e.IsOpenable ? 0 : 1).ThenBy(e => e, by)];
    }
}

/// <summary>What a file is by its name, and where a press on it goes.</summary>
internal static class EntryKinds
{
    private static readonly HashSet<string> Image = ["png", "jpg", "jpeg", "gif", "webp", "avif"];
    private static readonly HashSet<string> Media = ["mp4", "webm", "mp3", "ogg", "wav", "flac", "m4a", "pdf", "docx", "xlsx"];
    private static readonly HashSet<string> Texty = ["txt", "md", "markdown", "json", "yaml", "yml", "xml", "csv", "log", "ini", "conf", "cfg", "toml", "sh", "js", "mjs", "ts", "css", "html", "htm", "py", "cs", "java", "c", "h", "cpp", "go", "rs", "sql", "env", "properties", "gitignore", "svg", "tsv", "rst", "tex"];
    private static readonly HashSet<string> Thumbed = ["jpg", "jpeg", "png", "gif", "webp"];

    /// <summary>The colour badge of a type (the colours are in FilesPage.css); empty for none.</summary>
    private static readonly Dictionary<string, string> Badges = new()
    {
        ["pdf"] = "pdf", ["zip"] = "arc", ["7z"] = "arc", ["rar"] = "arc", ["tar"] = "arc", ["gz"] = "arc", ["txt"] = "txt", ["md"] = "md", ["doc"] = "doc", ["docx"] = "doc",
        ["xls"] = "xls", ["xlsx"] = "xls", ["csv"] = "xls", ["mp4"] = "vid", ["mov"] = "vid", ["mkv"] = "vid", ["mp3"] = "aud", ["wav"] = "aud", ["flac"] = "aud",
    };

    public static string Extension(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot > 0 && dot < name.Length - 1 ? name[(dot + 1)..].ToLowerInvariant() : "";
    }

    public static string Badge(string name) => Badges.GetValueOrDefault(Extension(name), "");

    public static bool HasThumb(RemoteEntry e) => !e.IsOpenable && Thumbed.Contains(Extension(e.Name));

    public static string Thumb(string place, string path) => ExplorerPaths.Thumb + "?place=" + Uri.EscapeDataString(place) + "&path=" + Uri.EscapeDataString(path);

    /// <summary>Where a press on an entry leads: a folder opens; a file is looked at, edited or downloaded; on a root place its own page asks first (decision 3).</summary>
    public static string Target(FilePlace place, RemoteEntry e)
    {
        if (e.IsOpenable) return FileLinks.Folder(place.Id, e.Path);
        var x = Extension(e.Name);
        if (Image.Contains(x) || Media.Contains(x)) return FileLinks.At("view", place.Id, e.Path);
        if (Texty.Contains(x) && e.Size <= 1024 * 1024) return FileLinks.At("edit", place.Id, e.Path);
        return place.Root ? FileLinks.Entry(place.Id, e.Path) : FileLinks.Download(place.Id, e.Path);
    }
}
