using System.Text;
using Files.Explorer;

namespace Files.Tools;

/// <summary>
/// What an approval of the person holds for (decision 96): the short mark of an entry as it stands, so that a step approved for one file never runs on another that took its name. A file or a link: kind, size and time, in an own place the identity on
/// disk too. A folder: its tree as the preview counts it (names, kinds, and size and time of the files), bounded as every operation on a folder is (<see cref="FileLimits"/>).
/// </summary>
public static class AiVersion
{
    public static async Task<string> OfAsync(IFileSession session, string path, RemoteEntry entry, bool follow, CancellationToken ct)
    {
        var text = new StringBuilder().Append(entry.Kind).Append('|').Append((session as ILocalFiles)?.IdentityOf(path, follow)).Append('\n');
        if (entry.Kind != RemoteKind.Directory) text.Append(entry.Size).Append('|').Append(entry.Modified.UtcTicks);
        else foreach (var line in await TreeAsync(session, path, ct)) text.Append(line).Append('\n');
        return AiAnswer.VersionOf(Encoding.UTF8.GetBytes(text.ToString()));
    }

    /// <summary>The mark of what stands at a path now (<see cref="OfAsync"/>, a link as a link), null when there is nothing or it cannot be told.</summary>
    public static async Task<string?> MarkAsync(IFileSession session, string path, CancellationToken ct)
    {
        try { return await session.StatAsync(path, follow: false, ct) is { } entry ? await OfAsync(session, path, entry, follow: false, ct) : null; }
        catch (Exception e) when (e is FileRuleException or RemoteFileException or PlaceProblem) { return null; }
    }

    /// <summary>What a copy keeps of an entry: its kind, the size of a file, and of a folder the names, kinds and sizes of what lies in it. Links and special files are left out, as a copy leaves them.</summary>
    public static async Task<string?> ShapeAsync(IFileSession session, string path, CancellationToken ct)
    {
        if (await session.StatAsync(path, follow: true, ct) is not { } entry) return null;
        var text = new StringBuilder().Append(entry.Kind).Append('\n');
        if (entry.Kind != RemoteKind.Directory) text.Append(entry.Size);
        else foreach (var line in await WalkAsync(session, path, shape: true, ct)) text.Append(line).Append('\n');
        return AiAnswer.VersionOf(Encoding.UTF8.GetBytes(text.ToString()));
    }

    /// <summary>One line per entry below <paramref name="folder"/>, in the order of the names. An own place is read from the disk, hidden names included: they move with the folder.</summary>
    private static async Task<IReadOnlyList<string>> TreeAsync(IFileSession session, string folder, CancellationToken ct)
    {
        var limits = FileLimits.Default;
        if (session is ILocalFiles local) return local.TreeOf(folder, limits.MaxItems, limits.MaxDepth, ct);
        return await WalkAsync(session, folder, shape: false, ct);
    }

    /// <summary>The same through the listings of the session; <paramref name="shape"/>: only what a copy keeps.</summary>
    private static async Task<IReadOnlyList<string>> WalkAsync(IFileSession session, string folder, bool shape, CancellationToken ct)
    {
        var limits = FileLimits.Default;
        var lines = new List<string>();
        var count = 0;
        async Task Walk(string dir, string below, int depth)
        {
            if (depth >= limits.MaxDepth) throw new FileRuleException("too_deep", "The folder is nested too deep.");
            var listing = await session.ListForOperationAsync(dir, limits.MaxItems - count + 1, ct);
            if (listing.Truncated) throw new FileRuleException("too_many_items", "Too many entries.");
            if (listing.Hidden > 0 && !shape) lines.Add($"{below}|hidden|{listing.Hidden}");
            foreach (var e in listing.Entries.OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                if (++count > limits.MaxItems) throw new FileRuleException("too_many_items", "Too many entries.");
                var name = below + "/" + e.Name;
                if (!shape || e.Kind is RemoteKind.File or RemoteKind.Directory)
                    lines.Add(e.Kind != RemoteKind.File ? $"{name}|{e.Kind}" : shape ? $"{name}|{e.Kind}|{e.Size}" : $"{name}|{e.Kind}|{e.Size}|{e.Modified.UtcTicks}");
                if (e.Kind == RemoteKind.Directory && RemotePath.SafeSegment(e.Name)) await Walk(e.Path, name, depth + 1);
            }
        }
        await Walk(folder, "", 0);
        return lines;
    }

    /// <summary>The mark of an item of the recycle bin, which never changes: it names that item and no other.</summary>
    public static string Of(Files.Trash.TrashRow row) => AiAnswer.VersionOf(Encoding.UTF8.GetBytes($"{row.Id}|{row.IsDir}|{row.Size}|{row.DeletedAt.UtcTicks}"));
}
