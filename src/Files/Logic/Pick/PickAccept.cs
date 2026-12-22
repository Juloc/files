namespace Files.Pick;

/// <summary>
/// The <c>accept</c> of the pick page: a comma list of exact types or <c>image/*</c>. A file is allowed when the type its first bytes say (FILE-02) or the type of its extension matches; with no list everything is allowed. A name whose extension names a type that does not match
/// is not offered in the list, and a ticket is refused for what does not match either way, so the list is a help and the ticket the rule.
/// </summary>
public static class PickAccept
{
    private static readonly Dictionary<string, string> ByExtension = new(StringComparer.Ordinal)
    {
        ["png"] = "image/png", ["jpg"] = "image/jpeg", ["jpeg"] = "image/jpeg", ["gif"] = "image/gif", ["webp"] = "image/webp", ["avif"] = "image/avif", ["heic"] = "image/heic",
        ["pdf"] = "application/pdf", ["txt"] = "text/plain", ["md"] = "text/markdown", ["csv"] = "text/csv", ["json"] = "application/json", ["zip"] = "application/zip",
        ["doc"] = "application/msword", ["docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ["xls"] = "application/vnd.ms-excel", ["xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ["mp3"] = "audio/mpeg", ["wav"] = "audio/wav", ["ogg"] = "audio/ogg", ["mp4"] = "video/mp4", ["webm"] = "video/webm",
    };

    /// <summary>The list of the query value: lower case, each of the shape <c>type/subtype</c> or <c>type/*</c>, at most 20; anything else is left out.</summary>
    public static IReadOnlyList<string> Parse(string? accept)
    {
        if (string.IsNullOrWhiteSpace(accept) || accept.Length > 1000) return [];
        var list = new List<string>();
        foreach (var raw in accept.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var t = raw.ToLowerInvariant();
            var slash = t.IndexOf('/');
            if (t.Length > 100 || slash < 1 || slash == t.Length - 1 || t.IndexOf('/', slash + 1) >= 0 || !t.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '.' or '+' or '-' or '*')) continue;
            if (t.Contains('*') && !t.EndsWith("/*", StringComparison.Ordinal)) continue;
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

    /// <summary>Whether the list offers this name: no list, an unknown extension or an extension of a matching type.</summary>
    public static bool Offers(IReadOnlyList<string> accept, string name) => accept.Count == 0 || TypeOfName(name) is not { } t || Matches(accept, t);

    /// <summary>Whether a file with this name and sniffed type is allowed.</summary>
    public static bool Allows(IReadOnlyList<string> accept, string name, string sniffed) =>
        accept.Count == 0 || Matches(accept, sniffed) || (TypeOfName(name) is { } t && Matches(accept, t));
}
