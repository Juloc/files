using System.Diagnostics;

namespace Files.Explorer;

/// <summary>
/// A search by name below a folder of a machine or the NAS (decision 117). There is no index there, so the folders are read one level after the other, a few at a time over the one connection, until everything is read, there are enough hits or the time is up:
/// what is found by then is the answer, and it says that there may be more. Links are not followed, hidden names and folders that cannot be read are passed over, as in the search of an own place.
/// </summary>
public static class RemoteSearch
{
    public const int MaxResults = 200, MaxVisited = 100_000, MaxDepth = 20, AtOnce = 4;
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);

    /// <summary>The hits by path; null when the text is empty or too long.</summary>
    public static async Task<(IReadOnlyList<RemoteEntry> Results, bool Truncated)?> FindAsync(IFileSession session, string directory, string? query, TimeSpan budget, CancellationToken ct)
    {
        query = query?.Trim();
        if (string.IsNullOrEmpty(query) || query.Length > 100) return null;
        var clock = Stopwatch.StartNew();
        var results = new List<RemoteEntry>();
        var level = new List<string> { directory };
        // done: enough was found or read, or the time is up; missed: something was left out on the way (a folder too large to read whole, one too deep) and the search goes on
        var (visited, done, missed) = (0, false, false);
        for (var depth = 0; level.Count > 0 && !done; depth++)
        {
            var next = new List<string>();
            foreach (var some in level.Chunk(AtOnce))
            {
                if (clock.Elapsed >= budget) { done = true; break; }
                foreach (var list in await Task.WhenAll(some.Select(d => ReadAsync(session, d, first: d == directory, ct))))
                {
                    if (list is null) continue;
                    missed |= list.Truncated;
                    foreach (var e in list.Entries)
                    {
                        if (e.Name.StartsWith('.') || e.Kind is not (RemoteKind.File or RemoteKind.Directory)) continue;
                        if (++visited > MaxVisited || results.Count >= MaxResults) { done = true; break; }
                        if (e.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) results.Add(e);
                        if (!e.IsDirectory) continue;
                        if (depth < MaxDepth) next.Add(e.Path); else missed = true;
                    }
                }
                if (results.Count >= MaxResults || visited > MaxVisited) { done = true; break; }
            }
            level = next;
        }
        return ([.. results.OrderBy(r => r.Path, StringComparer.OrdinalIgnoreCase)], done || missed);
    }

    /// <summary>One folder; null when it cannot be read. The folder the search starts in must be readable: its failure is the answer.</summary>
    private static async Task<RemoteListing?> ReadAsync(IFileSession session, string directory, bool first, CancellationToken ct)
    {
        try { return await session.ListForOperationAsync(directory, FileLimits.Default.MaxItems, ct); }
        catch (RemoteFileException e) when (!first && e.Error is (RemoteFileError.Denied or RemoteFileError.NotFound or RemoteFileError.NotADirectory)) { return null; }
    }
}
