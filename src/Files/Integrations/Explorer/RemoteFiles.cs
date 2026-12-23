using System.Text;

namespace Files.Explorer;

// The vocabulary of the file operations of a place, moved from the old JulOS (JulOS.Integrations/Files). The names keep "Remote" (a place is usually another machine); the shared folder is a place too.

public enum RemoteKind { File, Directory, Link, Other }

/// <summary>
/// An entry of a place as "lstat" shows it (a symlink is a link, not its target). Resolved: where a link points (file, directory, other), null for a broken or unchecked link and for anything that is no link.
/// Mode: the rights as "rwxr-xr-x". The path a link points to is not carried (SSH.NET has no readlink).
/// </summary>
public sealed record RemoteEntry(string Name, string Path, RemoteKind Kind, long Size, DateTimeOffset Modified, string Mode, RemoteKind? Resolved = null, DateTimeOffset? Made = null, Guid? MadeBy = null, Guid? ChangedBy = null)
{
    public bool IsDirectory => Kind == RemoteKind.Directory;

    /// <summary>A folder or a link to a folder: something that can be opened.</summary>
    public bool IsOpenable => Kind == RemoteKind.Directory || (Kind == RemoteKind.Link && Resolved == RemoteKind.Directory);
}

/// <summary>The content of a folder: at most the limit, Truncated says there was more; Hidden counts entries that are never shown (names with control characters).</summary>
public sealed record RemoteListing(IReadOnlyList<RemoteEntry> Entries, bool Truncated, int Hidden);

public enum RemoteFileError { NotFound, Denied, Exists, NotEmpty, NotADirectory, Closed, Failed, OtherDevice }

/// <summary>A failure of a file operation at the place. The message is never a content and never a password.</summary>
public sealed class RemoteFileException(RemoteFileError error, string message, Exception? inner = null) : Exception(message, inner)
{
    public RemoteFileError Error { get; } = error;
}

/// <summary>
/// A rule or limit refused the operation (not a failure of the place): too many entries, too deep, too large, into itself, file and folder mixed up.
/// Code: too_many_items, too_deep, too_large, into_itself, same_place, type_mismatch, target_is_link, root_forbidden, invalid_name.
/// </summary>
public sealed class FileRuleException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// The file operations of one place. The logic above (<see cref="FileTransfer"/>) works on this and is tested without a network. Paths are absolute and already checked (<see cref="RemotePath"/>); only what the user of the place may do has an effect.
/// This is the old <c>ISftpFileSession</c> without the connect and the host key: opening a session (SSH logon, the agent) belongs to whoever implements <see cref="IHostFiles"/> (step 6 and 7); what is left here is what JulOS itself needs.
/// </summary>
public interface IFileSession : IAsyncDisposable
{
    /// <summary>The home folder of the user (absolute); null when the place has none (the shared folder: its start is "/").</summary>
    string HomeDirectory { get; }

    /// <summary>At most <paramref name="limit"/> entries (without "." and ".."), unsorted, without entries that have control characters in the name.</summary>
    Task<RemoteListing> ListAsync(string directory, int limit, CancellationToken ct);

    /// <summary>
    /// The listing for an operation (copy, move, delete, count): up to <paramref name="limit"/> entries, the limit of the operation. A place whose page list is shorter than that (the own places show 2000) answers the full limit here; the default is <see cref="ListAsync"/>.
    /// </summary>
    Task<RemoteListing> ListForOperationAsync(string directory, int limit, CancellationToken ct) => ListAsync(directory, limit, ct);

    /// <summary>
    /// The first <paramref name="count"/> entries, quickly, to show while the whole folder is still being read (decision 118); truncated when there are more. An own place answers those that stand first by name; a machine lists in its own order and answers what it says first.
    /// </summary>
    Task<RemoteListing> ListHeadAsync(string directory, int count, CancellationToken ct) => ListAsync(directory, count, ct);

    /// <summary>Like "lstat" (<paramref name="follow"/> false) or "stat" (true); null when there is nothing.</summary>
    Task<RemoteEntry?> StatAsync(string path, bool follow, CancellationToken ct);

    Task<Stream> OpenReadAsync(string path, CancellationToken ct);

    /// <summary>Makes a NEW file and opens it for writing; when the path exists it is <see cref="RemoteFileError.Exists"/>.</summary>
    Task<Stream> CreateAsync(string path, CancellationToken ct);

    /// <summary>
    /// Renames or moves inside the place. Without <paramref name="overwrite"/> an existing target is <see cref="RemoteFileError.Exists"/>; with it a file is replaced. <paramref name="fromIsLink"/>: the source is a link, the link itself is renamed
    /// (a library would follow it and rename its target). A link as a target is never replaced by the caller (<see cref="FileTransfer"/> refuses it).
    /// </summary>
    Task RenameAsync(string from, string to, bool overwrite, bool fromIsLink, CancellationToken ct);

    /// <summary>Deletes a file or a link. <paramref name="isLink"/>: the link itself goes, never its target.</summary>
    Task DeleteFileAsync(string path, bool isLink, CancellationToken ct);

    /// <summary>Deletes an empty folder; else <see cref="RemoteFileError.NotEmpty"/>.</summary>
    Task DeleteDirectoryAsync(string path, CancellationToken ct);

    /// <summary>Makes a folder; when the path exists it is <see cref="RemoteFileError.Exists"/>.</summary>
    Task CreateDirectoryAsync(string path, CancellationToken ct);
}

/// <summary>A place whose files have ids of their own, which tell one file from another that stands behind the same path later (Google Drive).</summary>
public interface IStableIds
{
    /// <summary>The id of the file that was last looked at under this path in this session; null when none was.</summary>
    string? IdOf(string path);
}

/// <summary>A place that can read a file from a byte on without sending what stands before it (Google Drive, for a player that asks for a part of a video).</summary>
public interface IRangedRead
{
    /// <summary>
    /// The bytes <paramref name="start"/> to <paramref name="end"/> (both included) of the file looked at under this path: the stream and how many of its bytes still stand before <paramref name="start"/> (0 when the place sent just the part, <paramref name="start"/>
    /// when it sent the whole file). Null when this file has no parts (it is made whole when it is read).
    /// </summary>
    Task<(Stream Stream, long Before)?> OpenRangeAsync(string path, long start, long end, CancellationToken ct);
}

/// <summary>Path rules of a place (always "/"): only absolute paths, no "..", no control characters. The rights of the user of the place stay the real limit; this keeps the input clean.</summary>
public static class RemotePath
{
    public const int MaxLength = 4096, MaxSegments = 128, MaxName = 255;

    /// <summary>
    /// Brings a path into its normal form ("/", "/a/b"): "." and empty parts go, "~" and "~/x" start in the home folder, an empty path is the home.
    /// null = refused (relative, "..", control characters, too long). Without a home (<paramref name="home"/> null) "~" and empty are refused.
    /// </summary>
    public static string? Normalize(string? input, string? home)
    {
        input ??= "";
        if (input.Length > MaxLength || input.Any(char.IsControl)) return null;
        if (input.Length == 0 || input == "~") return home;
        if (input.StartsWith("~/", StringComparison.Ordinal)) { if (home is null) return null; input = home.TrimEnd('/') + "/" + input[2..]; }
        if (input[0] != '/') return null;
        var parts = new List<string>();
        foreach (var s in input.Split('/'))
        {
            if (s.Length == 0 || s == ".") continue;
            if (s == "..") return null;
            parts.Add(s);
        }
        if (parts.Count > MaxSegments) return null;
        return parts.Count == 0 ? "/" : "/" + string.Join('/', parts);
    }

    /// <summary>A new name (make, rename, upload): not empty, at most 255 bytes, no "/", not "." or "..", no control characters, and not the temporary name of a write (<see cref="FileBrowser.IsTempName"/>: nobody makes one by hand).</summary>
    public static bool ValidName(string? name) =>
        !string.IsNullOrEmpty(name) && name != "." && name != ".." && !name.Contains('/') && !name.Any(char.IsControl) && Encoding.UTF8.GetByteCount(name) <= MaxName && name.Trim().Length > 0 && !FileBrowser.IsTempName(name);

    /// <summary>
    /// May a name that the PLACE reports in a folder list be used as one part of a path? A hijacked host can report "../x" or "a/b"; as part of a path (copy to another host, delete) that would leave the folder that was meant (like scp CVE-2019-6111).
    /// Allowed: not empty, no "/", not "." or "..", no control characters.
    /// </summary>
    public static bool SafeSegment(string? name) => !string.IsNullOrEmpty(name) && name != "." && name != ".." && !name.Contains('/') && !name.Any(char.IsControl);

    public static string Join(string directory, string name) => directory == "/" ? "/" + name : directory + "/" + name;

    /// <summary>The folder above ("/" stays "/").</summary>
    public static string Parent(string path)
    {
        var i = path.LastIndexOf('/');
        return i <= 0 ? "/" : path[..i];
    }

    public static string NameOf(string path) => path == "/" ? "/" : path[(path.LastIndexOf('/') + 1)..];

    /// <summary>Is <paramref name="path"/> inside the folder <paramref name="root"/>, or is it that folder?</summary>
    public static bool IsInside(string root, string path) => path == root || (root == "/" ? path.StartsWith('/') : path.StartsWith(root + "/", StringComparison.Ordinal));

    /// <summary>
    /// The order of a list: numbers in a name count by value ("b2" before "b10"), case does not matter. A comparison of our own because the culture sort of the runtime (invariant globalisation in the image) does not order numbers numerically.
    /// </summary>
    public static int NaturalCompare(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
                while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
                var na = a.AsSpan(si, i - si).TrimStart('0'); var nb = b.AsSpan(sj, j - sj).TrimStart('0');
                var c = na.Length != nb.Length ? na.Length.CompareTo(nb.Length) : na.CompareTo(nb, StringComparison.Ordinal);
                if (c != 0) return c;
            }
            else
            {
                var c = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
                if (c != 0) return c;
                i++; j++;
            }
        }
        var rest = (a.Length - i).CompareTo(b.Length - j);
        return rest != 0 ? rest : string.CompareOrdinal(a, b);
    }

    /// <summary>For the history: at most <paramref name="max"/> characters, a cut keeps the end (the name).</summary>
    public static string Shorten(string? path, int max = 300) => string.IsNullOrEmpty(path) ? "" : path.Length <= max ? path : "…" + path[^(max - 1)..];
}
