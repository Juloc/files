using System.Text;
using Files.Explorer;

namespace Files.Dav;

/// <summary>
/// What an address below <c>/dav</c> names: the root of the drive (<see cref="Place"/> null), or a path in My files or Shared ("/" is the place itself). <see cref="Hidden"/>: a name in it starts with a dot; <see cref="SideFile"/>: it is one of macOS' own side files
/// (<c>._name</c>, <c>.DS_Store</c>) in folders that are not hidden. <see cref="Folder"/> is the name of the place as the client wrote it: the two folders have a name in each language, and every one of them is an address.
/// </summary>
public sealed record DavTarget(string? Place, string Path, bool Hidden = false, bool SideFile = false)
{
    public const string MineFolder = PlaceAccess.MineName, SharedFolder = PlaceAccess.SharedName;
    public const string MineFolderDe = "Eigene Dateien", SharedFolderDe = "Gemeinsam";

    public string? Folder { get; init; }

    /// <summary>The names of the two folders in a language: German, or else English.</summary>
    public static (string Mine, string Shared) FoldersIn(string language) => language == "de" ? (MineFolderDe, SharedFolderDe) : (MineFolder, SharedFolder);

    public bool IsRoot => Place is null;

    /// <summary>The root or one of the two places: nothing there is made, moved or removed.</summary>
    public bool IsFixed => Place is null || Path == "/";

    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

    /// <summary>
    /// Reads the path as it was SENT (still encoded, no client's or server's tidying in between), one segment after the other. Returns 0 and the target, or the status of the refusal: 400 for anything that is no plain name
    /// (".." or "." however written, an encoded slash, a control character, broken encoding), 404 for a place the drive does not have.
    /// </summary>
    public static (int Status, DavTarget? Target) Parse(string raw)
    {
        if (raw.Length is 0 or > RemotePath.MaxLength * 3 || raw[0] != '/') return (400, null);
        var names = new List<string>();
        foreach (var part in raw.Split('/'))
        {
            if (part.Length == 0) continue;
            if (Decode(part) is not { } name || name is "." or ".." || name.Contains('/') || name.Any(char.IsControl)) return (400, null);
            names.Add(name);
        }
        if (names.Count == 0 || !names[0].Equals("dav", StringComparison.OrdinalIgnoreCase)) return (403, null);
        if (names.Count == 1) return (0, new DavTarget(null, "/"));
        var place = names[1] is MineFolder or MineFolderDe ? FilePlaces.MineId : names[1] is SharedFolder or SharedFolderDe ? FilePlaces.SharedId : null;
        if (place is null) return (404, null);
        var rest = names.Skip(2).ToList();
        if (RemotePath.Normalize("/" + string.Join('/', rest), null) is not { } path) return (400, null);
        var hidden = rest.Any(n => n.StartsWith('.'));
        var side = hidden && rest.Take(rest.Count - 1).All(n => !n.StartsWith('.')) && (rest[^1].StartsWith("._", StringComparison.Ordinal) || rest[^1] == ".DS_Store");
        return (0, new DavTarget(place, path, hidden, side) { Folder = names[1] });
    }

    /// <summary>
    /// The name of a file sent to <c>/dav/inbox/&lt;name&gt;</c>, read like any segment of the drive; null for what is no plain name of one file.
    /// </summary>
    public static string? InboxName(string raw)
    {
        var parts = raw.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3 || raw.Length > RemotePath.MaxLength * 3 || Decode(parts[2]) is not { } name) return null;
        return name is "." or ".." || name.Contains('/') || name.Any(char.IsControl) || !RemotePath.ValidName(name) ? null : name;
    }

    private static string? Decode(string part)
    {
        if (!part.Contains('%')) return part;
        var bytes = new List<byte>(part.Length);
        for (var i = 0; i < part.Length; i++)
        {
            if (part[i] != '%')
            {
                var length = char.IsHighSurrogate(part[i]) && i + 1 < part.Length ? 2 : 1;
                bytes.AddRange(Encoding.UTF8.GetBytes(part.Substring(i, length)));
                i += length - 1;
                continue;
            }
            if (i + 2 >= part.Length || !char.IsAsciiHexDigit(part[i + 1]) || !char.IsAsciiHexDigit(part[i + 2])) return null;
            bytes.Add(Convert.ToByte(part.Substring(i + 1, 2), 16));
            i += 2;
        }
        try { return Strict.GetString([.. bytes]); }
        catch (DecoderFallbackException) { return null; }
    }
}
