namespace Files.Explorer;

/// <summary>
/// What a person approved, as the one look saw it whose version was compared (decision 110): the entry itself and one line for everything below it. A step that was approved touches only what is in here, and only while it still is what it was: a name says
/// nothing about what stands under it later. <paramref name="target"/>: for a link whose file is sent, that file.
/// </summary>
public sealed class Approved(string version, RemoteEntry entry, RemoteEntry? target, IReadOnlySet<string> below)
{
    public string Version => version;

    /// <summary>Whether so many bytes can be the approved file; a file that does not say its size before it is read (a Google document) fits any.</summary>
    public bool Fits(RemoteEntry e, long bytes) => (e.Path == entry.Path && target is not null ? target.Size : e.Size) is var size && (size < 0 || size == bytes);

    /// <summary>The line of an entry below the approved one, as the look writes it: names, kinds, and of a file its size and time.</summary>
    public static string LineOf(string name, RemoteEntry e) => e.Kind == RemoteKind.File ? $"{name}|{e.Kind}|{e.Size}|{e.Modified.UtcTicks}" : $"{name}|{e.Kind}";

    private static bool Alike(RemoteEntry a, RemoteEntry b) => a.Kind == b.Kind && (a.Kind == RemoteKind.Directory || (a.Size == b.Size && a.Modified == b.Modified));

    /// <summary>Whether this entry, as it was just seen, is one that was approved.</summary>
    public bool Holds(RemoteEntry e) => e.Path == entry.Path ? Alike(e, entry) : RemotePath.IsInside(entry.Path, e.Path) && below.Contains(LineOf(e.Path[entry.Path.Length..], e));

    /// <summary>Looks again: the entry still stands there as it was approved. For right before (and after) a file is touched.</summary>
    public async Task<bool> StillAsync(IFileSession session, string path, CancellationToken ct)
    {
        if (await session.StatAsync(path, follow: false, ct) is not { } now || !Holds(now)) return false;
        return path != entry.Path || target is null || (await session.StatAsync(path, follow: true, ct) is { } led && Alike(led, target));
    }

    public static FileRuleException Changed() => new("changed", "It changed.");
}
