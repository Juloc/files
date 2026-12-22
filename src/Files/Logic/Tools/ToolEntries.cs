using Base.Core;
using Base.Service;
using Files.Explorer;

namespace Files.Tools;

/// <summary>What the tools that take several entries share: the paths they accept and how the entries look right now, for the undo and the preview.</summary>
public static class ToolEntries
{
    /// <summary>The most entries one call of a tool takes, so a preview names every one of them.</summary>
    public const int Max = 50;

    /// <summary>The cleaned paths, each once; null for none, too many, "/" or a path that is refused.</summary>
    public static string[]? Paths(string[]? paths) =>
        paths is { Length: > 0 and <= Max } && PlaceAccess.NormalizeAll(paths) is { } clean && !clean.Contains("/") ? clean : null;

    /// <summary>
    /// The version the caller approved for each cleaned path, from two lists in the same order; null when they do not fit together (another length, one path with two versions).
    /// </summary>
    public static Dictionary<string, string>? Expected(string[] paths, string[] versions)
    {
        if (paths.Length != versions.Length) return null;
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < paths.Length; i++)
        {
            var clean = RemotePath.Normalize(paths[i], null)!;
            if (!expected.TryAdd(clean, versions[i]) && expected[clean] != versions[i]) return null;
        }
        return expected;
    }

    /// <summary>Nothing was done, because the call named no version: it says which versions stand now, in the order of the entries asked for.</summary>
    public static Error VersionNeeded(IEnumerable<string> now) => FileErrors.Of("version_needed") with { Fields = new Dictionary<string, string> { ["versions"] = string.Join(',', now) } };

    /// <summary>The version of each entry as it stands now, in this order (<see cref="AiVersion.LookAsync"/>); null when one is not there.</summary>
    public static async Task<List<string>?> VersionsAsync(PlaceAccess access, Caller caller, string? placeId, IReadOnlyList<string> paths, bool sent, CancellationToken ct)
    {
        var opened = await access.OpenForAsync(caller, placeId, null, null, ct);
        await using var session = opened.Session;
        var now = new List<string>(paths.Count);
        foreach (var path in paths)
        {
            if (await session.StatAsync(path, follow: false, ct) is not { } entry) return null;
            now.Add((await AiVersion.LookAsync(session, path, entry, follow: false, sent, ct)).Version);
        }
        return now;
    }

    /// <summary>A link is copied or moved only when what it leads to is released too (decision 101): the guarded look that follows it refuses the others, so the call says so instead of a job that leaves them out.</summary>
    public static async Task LinksLeadInsideAsync(PlaceAccess access, Caller caller, string? placeId, IReadOnlyList<string> paths, CancellationToken ct)
    {
        var opened = await access.OpenForAsync(caller, placeId, null, null, ct);
        await using var session = opened.Session;
        foreach (var path in paths)
            if (await session.StatAsync(path, follow: false, ct) is { Kind: RemoteKind.Link }) await session.StatAsync(path, follow: true, ct);
    }

    /// <summary>The fingerprint of each entry right after a step, for its undo (decision 98); null where it cannot be told.</summary>
    public static async Task<List<string?>> MarksAsync(PlaceAccess access, Caller caller, string? placeId, IReadOnlyList<string> paths, CancellationToken ct)
    {
        var opened = await access.OpenForAsync(caller, placeId, null, null, ct);
        await using var session = opened.Session;
        var marks = new List<string?>(paths.Count);
        foreach (var path in paths) marks.Add(await AiVersion.MarkAsync(session, path, ct));
        return marks;
    }

    /// <summary>Each entry as the place says it now (through the caller's own session); <c>Size</c> -1 where there is nothing (a Google document says no size and counts as 0).</summary>
    public static async Task<List<UndoItem>> LookAsync(PlaceAccess access, Caller caller, string? placeId, IReadOnlyList<string> paths, CancellationToken ct)
    {
        var opened = await access.OpenForAsync(caller, placeId, null, null, ct);
        await using var session = opened.Session;
        var items = new List<UndoItem>(paths.Count);
        foreach (var path in paths)
            items.Add(await session.StatAsync(path, follow: false, ct) is { } e
                ? new UndoItem(path, IsDir: e.Kind == RemoteKind.Directory, Size: e.Kind == RemoteKind.Directory ? 0 : Math.Max(0, e.Size), Modified: e.Modified)
                : new UndoItem(path, Size: -1));
        return items;
    }
}
