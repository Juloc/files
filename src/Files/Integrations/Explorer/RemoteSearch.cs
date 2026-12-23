namespace Files.Explorer;

/// <summary>
/// A search by name below a folder of a machine or the NAS (decision 117). There is no index there, so the folders are read from the start downwards, a few at a time over the one connection, until everything is read, there are enough hits or the time is up:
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
        // the time ends a folder that is being read, too: one with many thousands of entries on a slow line would take longer than the whole search may
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (budget > TimeSpan.Zero) limit.CancelAfter(budget); else limit.Cancel();
        var results = new List<RemoteEntry>();
        // the folders nearest to the start first, a few at a time; a huge one holds up its own place only, not the small ones beside it
        var waiting = new Queue<(string Path, int Depth)>([(directory, 0)]);
        var reading = new Dictionary<Task<RemoteListing?>, int>();
        // missed: something was left out on the way (a folder too large to read whole, one too deep); the search goes on
        var (visited, missed) = (0, false);
        while (waiting.Count + reading.Count > 0 && results.Count < MaxResults && visited < MaxVisited && !limit.IsCancellationRequested)
        {
            while (reading.Count < AtOnce && waiting.TryDequeue(out var next)) reading[ReadAsync(session, next.Path, first: next.Depth == 0, limit.Token, ct)] = next.Depth;
            var done = await Task.WhenAny(reading.Keys);
            reading.Remove(done, out var depth);
            if (await done is not { } list) continue;
            missed |= list.Truncated;
            foreach (var e in list.Entries)
            {
                if (e.Name.StartsWith('.') || e.Kind is not (RemoteKind.File or RemoteKind.Directory)) continue;
                if (++visited > MaxVisited || results.Count >= MaxResults) break;
                if (e.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) results.Add(e);
                if (!e.IsDirectory) continue;
                if (depth < MaxDepth) waiting.Enqueue((e.Path, depth + 1)); else missed = true;
            }
        }
        var cut = missed || waiting.Count + reading.Count > 0 || visited > MaxVisited || limit.IsCancellationRequested;
        // what is still being read is given up, and waited for: the connection is closed right after
        limit.Cancel();
        try { await Task.WhenAll(reading.Keys); } catch (Exception e) when (e is OperationCanceledException or RemoteFileException) { /* given up */ }
        ct.ThrowIfCancellationRequested();
        return ([.. results.OrderBy(r => r.Path, StringComparer.OrdinalIgnoreCase)], cut);
    }

    /// <summary>One folder; null when it cannot be read. The folder the search starts in must be readable: its failure is the answer.</summary>
    private static async Task<RemoteListing?> ReadAsync(IFileSession session, string directory, bool first, CancellationToken limit, CancellationToken ct)
    {
        try { return await session.ListForOperationAsync(directory, FileLimits.Default.MaxItems, limit); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }          // the time is up; the loop ends with what it has
        catch (RemoteFileException e) when (!first && e.Error is (RemoteFileError.Denied or RemoteFileError.NotFound or RemoteFileError.NotADirectory)) { return null; }
    }
}
