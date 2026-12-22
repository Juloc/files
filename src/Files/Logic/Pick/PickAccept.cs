using Base.Web.Files;

namespace Files.Pick;

/// <summary>
/// The <c>accept</c> of the pick page: a comma list of exact types, <c>type/*</c> and extensions (<c>.pdf</c>, compared through the type it stands for). With no list everything is allowed. THE TYPE COMES FROM THE BYTES (FILE-02): for a picture or a PDF they alone decide, so a
/// picture named <c>.pdf</c> is a picture and a PDF without an ending is a PDF. A ZIP and plain text are containers: inside them the ending names the kind (<c>.docx</c>, <c>.csv</c>), since nothing else could. The ending alone counts only when the bytes say no known type,
/// and never for a type the bytes would have told. The list of a folder hides what an ending says does not fit; that is a help, the ticket is the rule.
/// </summary>
public static class PickAccept
{
    private const string Zip = "application/zip", Office = "application/vnd.openxmlformats-officedocument.", OpenOffice = "application/vnd.oasis.opendocument.";

    private static readonly Dictionary<string, string> ByExtension = new(StringComparer.Ordinal)
    {
        ["png"] = "image/png", ["jpg"] = "image/jpeg", ["jpeg"] = "image/jpeg", ["gif"] = "image/gif", ["webp"] = "image/webp", ["avif"] = "image/avif", ["heic"] = "image/heic",
        ["pdf"] = "application/pdf", ["txt"] = "text/plain", ["md"] = "text/markdown", ["csv"] = "text/csv", ["json"] = "application/json", ["zip"] = Zip,
        ["doc"] = "application/msword", ["docx"] = Office + "wordprocessingml.document",
        ["xls"] = "application/vnd.ms-excel", ["xlsx"] = Office + "spreadsheetml.sheet", ["pptx"] = Office + "presentationml.presentation",
        ["odt"] = OpenOffice + "text", ["ods"] = OpenOffice + "spreadsheet", ["odp"] = OpenOffice + "presentation",
        ["mp3"] = "audio/mpeg", ["wav"] = "audio/wav", ["ogg"] = "audio/ogg", ["mp4"] = "video/mp4", ["webm"] = "video/webm",
    };

    /// <summary>The types the first bytes tell (<see cref="FileKinds.Sniff"/>): an ending never stands in for one of these.</summary>
    private static readonly HashSet<string> Told = new(["image/png", "image/jpeg", "image/gif", "image/webp", "application/pdf", Zip, FileKinds.Text], StringComparer.Ordinal);

    private static bool InZip(string type) => type.StartsWith(Office, StringComparison.Ordinal) || type.StartsWith(OpenOffice, StringComparison.Ordinal);

    private static bool InText(string type) => type.StartsWith("text/", StringComparison.Ordinal) || type == "application/json";

    /// <summary>The list of the query value: lower case, each <c>type/subtype</c>, <c>type/*</c> or an extension (a known one becomes its type, another stays <c>.ext</c>), at most 20; anything else is left out.</summary>
    public static IReadOnlyList<string> Parse(string? accept)
    {
        if (string.IsNullOrWhiteSpace(accept) || accept.Length > 1000) return [];
        var list = new List<string>();
        foreach (var raw in accept.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var t = raw.ToLowerInvariant();
            if (t.Length is > 1 and <= 17 && t[0] == '.' && t.AsSpan(1).ContainsAnyExcept("abcdefghijklmnopqrstuvwxyz0123456789") == false)
                t = ByExtension.GetValueOrDefault(t[1..]) ?? t;
            else
            {
                var slash = t.IndexOf('/');
                if (t.Length > 100 || slash < 1 || slash == t.Length - 1 || t.IndexOf('/', slash + 1) >= 0 || !t.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '.' or '+' or '-' or '*')) continue;
                if (t.Contains('*') && !t.EndsWith("/*", StringComparison.Ordinal)) continue;
            }
            if (!list.Contains(t)) list.Add(t);
            if (list.Count == 20) break;
        }
        return list;
    }

    public static bool Matches(IReadOnlyList<string> accept, string type) =>
        accept.Any(a => a.EndsWith("/*", StringComparison.Ordinal) ? type.StartsWith(a[..^1], StringComparison.Ordinal) : a == type);

    /// <summary>The type of an extension, or null when it names none that is known.</summary>
    public static string? TypeOfName(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot < 0 || dot == name.Length - 1 ? null : ByExtension.GetValueOrDefault(name[(dot + 1)..].ToLowerInvariant());
    }

    private static bool Ends(IReadOnlyList<string> accept, string name) => accept.Any(a => a[0] == '.' && name.EndsWith(a, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether the list offers this name: no list, an unknown extension, or an extension whose type could pass.</summary>
    public static bool Offers(IReadOnlyList<string> accept, string name) => accept.Count == 0 || TypeOfName(name) is not { } t || Matches(accept, t)
        || (InText(t) && Matches(accept, FileKinds.Text)) || (InZip(t) && Matches(accept, Zip)) || Ends(accept, name);

    /// <summary>Whether a file with this name and sniffed type is allowed.</summary>
    public static bool Allows(IReadOnlyList<string> accept, string name, string sniffed)
    {
        if (accept.Count == 0) return true;
        var named = TypeOfName(name);
        if (sniffed == FileKinds.Binary) return Matches(accept, sniffed) || (named is { } only && !Told.Contains(only) && Matches(accept, only)) || Ends(accept, name);
        // the bytes told a type; inside a container the ending may say which kind of it, and an ending of its own kind nobody else knows (.ics, .gpx) counts there too
        if (Matches(accept, sniffed)) return true;
        if (sniffed == Zip) return (named is { } z && InZip(z) && Matches(accept, z)) || Ends(accept, name);
        if (sniffed == FileKinds.Text) return (named is { } x && InText(x) && Matches(accept, x)) || Ends(accept, name);
        return false;
    }
}
