namespace Files.Drive;

/// <summary>An entry of a Drive folder under the name it has in a path. <see cref="Size"/> is -1 for a Google document (nothing is shown for it); <see cref="Export"/>: it is read as a PDF export.</summary>
public sealed record DriveNode(string Name, DriveItem Item)
{
    public bool IsFolder => Item.Type == DriveApi.FolderType;

    public bool Export => DriveNames.Exported.Contains(Item.Type);

    public long Size => Export ? -1 : Item.Size;
}

/// <summary>
/// The names of a Drive folder as path parts (decision 78). Drive allows what a path cannot: a "/" becomes "∕" (U+2215); a Google document, sheet or slide is <c>name.pdf</c>; entries with the same name in one folder all get " ~" and the first six
/// characters of their id (before the extension of a file, so its type stays visible). Not shown (counted): a name with a control character or none at all, and what has no bytes and no export (forms, maps and other Google kinds). A <c>reserved</c> name (at the root: <see cref="DriveShared.Name"/>) is taken already: an entry of that name is marked like a second one.
/// </summary>
public static class DriveNames
{
    private const string GoogleApps = "application/vnd.google-apps.";

    public const int MaxName = 200, IdPart = 6;

    public static readonly IReadOnlySet<string> Exported = new HashSet<string>(StringComparer.Ordinal)
        { GoogleApps + "document", GoogleApps + "spreadsheet", GoogleApps + "presentation" };

    public static (IReadOnlyList<DriveNode> Nodes, int Hidden) Name(IReadOnlyList<DriveItem> items, string? reserved = null)
    {
        var shown = new List<(DriveItem Item, string Name)>(items.Count);
        var hidden = 0;
        foreach (var item in items)
        {
            if (Shown(item) is { } name) shown.Add((item, name));
            else hidden++;
        }
        // the ids tell apart what the names do not; a name that is still taken after six characters takes the whole id
        var names = shown.Select(s => s.Name).ToArray();
        foreach (var length in new[] { IdPart, int.MaxValue })
        {
            var twice = names.GroupBy(n => n, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
            if (reserved is not null && names.Contains(reserved)) twice.Add(reserved);
            if (twice.Count == 0) break;
            for (var i = 0; i < names.Length; i++)
                if (twice.Contains(names[i])) names[i] = Marked(shown[i].Name, shown[i].Item, length);
        }
        var taken = new HashSet<string>(StringComparer.Ordinal);
        var nodes = new List<DriveNode>(shown.Count);
        for (var i = 0; i < names.Length; i++)
            if (taken.Add(names[i])) nodes.Add(new DriveNode(names[i], shown[i].Item));
            else hidden++;
        return (nodes, hidden);
    }

    private static string? Shown(DriveItem item)
    {
        var export = Exported.Contains(item.Type);
        if (item.Type != DriveApi.FolderType && !export && (item.Type.StartsWith(GoogleApps, StringComparison.Ordinal) || item.Size < 0)) return null;
        var name = item.Name.Replace('/', '∕');
        if (name.Any(char.IsControl)) return null;
        if (export && !name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) name += ".pdf";
        name = Cut(name, item.Type == DriveApi.FolderType);
        return name.Trim().Length == 0 || name is "." or ".." ? null : name;
    }

    /// <summary>Where the extension of a file name starts (the dot), else the length.</summary>
    private static int Ending(string name, bool folder)
    {
        var dot = folder ? -1 : name.LastIndexOf('.');
        return dot > 0 && name.Length - dot <= 16 ? dot : name.Length;
    }

    private static string Cut(string name, bool folder)
    {
        if (name.Length <= MaxName) return name;
        var end = name[Ending(name, folder)..];
        var keep = MaxName - end.Length;
        if (char.IsHighSurrogate(name[keep - 1])) keep--;
        return name[..keep] + end;
    }

    private static string Marked(string name, DriveItem item, int length)
    {
        var at = Ending(name, item.Type == DriveApi.FolderType);
        return name[..at] + " ~" + item.Id[..Math.Min(length, item.Id.Length)] + name[at..];
    }
}
