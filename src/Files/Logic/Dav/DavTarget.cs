using System.Text;
using Files.Explorer;

namespace Files.Dav;

/// <summary>
/// What an address below <c>/dav</c> names: the root of the drive (<see cref="Place"/> null), or a path in My files or Shared ("/" is the place itself). <see cref="Hidden"/>: a name in it starts with a dot; <see cref="SideFile"/>: it is one of macOS' own side files
/// (<c>._name</c>, <c>.DS_Store</c>) in folders that are not hidden.
/// </summary>
public sealed record DavTarget(string? Place, string Path, bool Hidden = false, bool SideFile = false)
{
    public const string MineFolder = PlaceAccess.MineName, SharedFolder = PlaceAccess.SharedName;

    public bool IsRoot => Place is null;

    /// <summary>The root or one of the two places: nothing there is made, moved or removed.</summary>
    public bool IsFixed => Place is null || Path == "/";

    public static string? FolderOf(string? place) => place switch { FilePlaces.MineId => MineFolder, FilePlaces.SharedId => SharedFolder, _ => null };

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
        var place = names[1] == MineFolder ? FilePlaces.MineId : names[1] == SharedFolder ? FilePlaces.SharedId : null;
        if (place is null) return (404, null);
        var rest = names.Skip(2).ToList();
        if (RemotePath.Normalize("/" + string.Join('/', rest), null) is not { } path) return (400, null);
        var hidden = rest.Any(n => n.StartsWith('.'));
        var side = hidden && rest.Take(rest.Count - 1).All(n => !n.StartsWith('.')) && (rest[^1].StartsWith("._", StringComparison.Ordinal) || rest[^1] == ".DS_Store");
        return (0, new DavTarget(place, path, hidden, side));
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
