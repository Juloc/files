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

    /// <summary>Each entry as the place says it now (through the caller's own session); <c>Size</c> -1 where there is nothing.</summary>
    public static async Task<List<UndoItem>> LookAsync(PlaceAccess access, Caller caller, string? placeId, IReadOnlyList<string> paths, CancellationToken ct)
    {
        var opened = await access.OpenForAsync(caller, placeId, null, null, ct);
        await using var session = opened.Session;
        var items = new List<UndoItem>(paths.Count);
        foreach (var path in paths)
            items.Add(await session.StatAsync(path, follow: false, ct) is { } e
                ? new UndoItem(path, IsDir: e.Kind == RemoteKind.Directory, Size: e.Kind == RemoteKind.Directory ? 0 : e.Size, Modified: e.Modified)
                : new UndoItem(path, Size: -1));
        return items;
    }
}
