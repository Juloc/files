using System.Collections.Concurrent;

namespace Files.Explorer;

/// <summary>
/// The bytes one own folder uses (decision 65): the start page shows it next to each own place. The folder is walked, links are neither followed nor counted, and a walk that meets more than <see cref="MaxEntries"/> entries gives up and answers null
/// ("not known"), so a huge tree cannot hold the start page. The answer of a folder is kept in memory for <see cref="Keep"/> so a reload does not walk again. Never a name or a path leaves this class, only a number.
/// </summary>
public sealed class FolderSize(TimeProvider clock)
{
    public const int MaxEntries = 200_000;
    public static readonly TimeSpan Keep = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<string, (DateTimeOffset At, long? Bytes)> _cache = new();

    private static readonly EnumerationOptions Walk = new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = true, ReturnSpecialDirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint,      // a link is skipped whole, a linked folder is not entered (hidden names count: they use space too)
    };

    /// <summary>The bytes of the files below <paramref name="folder"/>; 0 for a folder that is not there; null when there are too many entries or it cannot be read.</summary>
    public Task<long?> OfAsync(string folder, CancellationToken ct)
    {
        var key = Path.GetFullPath(folder);
        var now = clock.GetUtcNow();
        if (_cache.TryGetValue(key, out var hit) && now - hit.At < Keep) return Task.FromResult(hit.Bytes);
        return Task.Run(() =>
        {
            var bytes = Measure(key, ct);
            _cache[key] = (clock.GetUtcNow(), bytes);
            return bytes;
        }, ct);
    }

    /// <summary>The walk itself (public for the tests).</summary>
    public static long? Measure(string folder, CancellationToken ct = default) => MeasureWithFiles(folder, ct).Bytes;

    /// <summary>The same walk, also counting the files (for the folders of former people).</summary>
    public static (long? Bytes, int Files) MeasureWithFiles(string folder, CancellationToken ct = default)
    {
        if (!Directory.Exists(folder)) return (0, 0);
        if (new DirectoryInfo(folder).Attributes.HasFlag(FileAttributes.ReparsePoint)) return (null, 0);
        long sum = 0;
        var n = 0;
        var files = 0;
        try
        {
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Walk))
            {
                if (++n > MaxEntries) return (null, files);
                if ((n & 1023) == 0) ct.ThrowIfCancellationRequested();
                if (entry is FileInfo f) { sum += f.Length; files++; }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (null, files); }
        return (sum, files);
    }
}
