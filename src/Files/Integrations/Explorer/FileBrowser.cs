using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Files.Explorer;

public sealed record FileItem(string Name, string Path, bool IsDirectory, long? Size, DateTimeOffset Modified, int? Items);
public sealed record FileListing(string Path, FileItem[] Entries, bool Truncated);
public sealed record FileSearchResult(FileItem[] Results, bool Truncated);

/// <summary>
/// Read access to exactly ONE folder (the root) and everything below it: the shared folder (moved from the old JulOS, <c>docs/ARCHITECTURE.md</c> there). Promises:
/// <list type="bullet">
/// <item>Paths are always relative to the root ("a/b"); ".." is refused, a leading "/" means the root, not the file system.</item>
/// <item>Every path is resolved step by step, symlinks included (chains and relative targets too). When the result lies outside the real root the entry is neither listed nor opened. A symlink to a target inside the root is allowed.</item>
/// <item>Names with a dot at the start (.agent, .env, ...) are invisible and unreachable.</item>
/// <item>After opening, a second check looks where the file descriptor really points (closes the window between check and open).</item>
/// </list>
/// Meant for Linux only (path separator "/"). Not detected: hard links (a second directory entry of the same file).
/// </summary>
public sealed partial class FileBrowser
{
    public const int MaxEntries = 2000, MaxResults = 200, MaxVisited = 50_000, MaxDepth = 16, MaxSegments = 64, MaxPathLength = 4096, MaxLinkHops = 40;

    private readonly string? _root;

    /// <param name="root">The folder; empty or "off" switches the place off.</param>
    public FileBrowser(string? root)
    {
        root = root?.Trim();
        if (string.IsNullOrEmpty(root) || root.Equals("off", StringComparison.OrdinalIgnoreCase)) return;
        _root = Path.GetFullPath(root);
    }

    public bool Enabled => _root is not null;

    /// <summary>Splits a user path. null = refused (".." , NUL, hidden name, too long).</summary>
    public static string[]? Segments(string? relative)
    {
        relative ??= "";
        if (relative.Length > MaxPathLength || relative.Contains('\0')) return null;
        var list = new List<string>();
        foreach (var s in relative.Split('/'))
        {
            if (s.Length == 0 || s == ".") continue;
            if (s[0] == '.') return null;   // ".." and every hidden name
            list.Add(s);
        }
        return list.Count > MaxSegments ? null : [.. list];
    }

    private static string Join(string parent, string name) => parent == "/" ? "/" + name : parent + "/" + name;
    private static string JoinRel(string parent, string name) => parent.Length == 0 ? name : parent + "/" + name;

    /// <summary>The real path without symlinks, or null after too many hops. The path need not exist.</summary>
    public static string? RealPath(string absolute)
    {
        var pending = new Stack<string>();
        foreach (var s in absolute.Split('/').Reverse()) pending.Push(s);
        var current = "/";
        var hops = 0;
        while (pending.Count > 0)
        {
            var seg = pending.Pop();
            if (seg.Length == 0 || seg == ".") continue;
            if (seg == "..") { current = Path.GetDirectoryName(current) ?? "/"; continue; }
            var next = Join(current, seg);
            string? link;
            try { link = new FileInfo(next).LinkTarget; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
            if (link is null) { current = next; continue; }
            if (++hops > MaxLinkHops) return null;
            if (link.StartsWith('/')) current = "/";
            foreach (var s in link.Split('/').Reverse()) pending.Push(s);
        }
        return current;
    }

    private static bool Inside(string real, string root) =>
        real == root || (root == "/" ? real.StartsWith('/') : real.StartsWith(root + "/", StringComparison.Ordinal));

    /// <summary>The real root, when there is one.</summary>
    private string? RealRoot()
    {
        if (_root is null) return null;
        var real = RealPath(_root);
        return real is not null && Directory.Exists(real) ? real : null;
    }

    /// <summary>Resolves a user path. null when refused, outside the root or there is nothing.</summary>
    public string? Resolve(string? relative)
    {
        var root = RealRoot();
        var parts = Segments(relative);
        if (root is null || parts is null) return null;
        var real = RealPath(parts.Aggregate(root, Join));
        if (real is null || !Inside(real, root) || !(File.Exists(real) || Directory.Exists(real))) return null;
        return real;
    }

    private static string Normalize(string[] parts) => string.Join('/', parts);

    private static string? Safe(FileSystemInfo entry, string root)
    {
        var real = entry.LinkTarget is null ? entry.FullName : RealPath(entry.FullName);
        return real is not null && Inside(real, root) ? real : null;
    }

    private static int CountItems(string real)
    {
        var n = 0;
        try
        {
            foreach (var e in Directory.EnumerateFileSystemEntries(real))
            {
                if (Path.GetFileName(e).StartsWith('.')) continue;
                if (++n >= 999) break;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
        return n;
    }

    private static FileItem? Describe(string name, string relPath, string real)
    {
        try
        {
            if (Directory.Exists(real)) { var d = new DirectoryInfo(real); return new FileItem(name, relPath, true, null, d.LastWriteTimeUtc, CountItems(real)); }
            if (File.Exists(real)) { var f = new FileInfo(real); return new FileItem(name, relPath, false, f.Length, f.LastWriteTimeUtc, null); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* unreadable: not shown */ }
        return null;
    }

    /// <summary>The content of a folder: folders first, then by name. null when it does not exist or is not allowed.</summary>
    public FileListing? List(string? relative)
    {
        var root = RealRoot();
        var parts = Segments(relative);
        if (root is null || parts is null) return null;
        var dir = Resolve(relative);
        if (dir is null || !Directory.Exists(dir)) return null;
        var rel = Normalize(parts);
        var items = new List<FileItem>();
        var truncated = false;
        try
        {
            foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                if (entry.Name.StartsWith('.')) continue;
                if (Safe(entry, root) is not { } real) continue;     // a symlink to the outside, a loop or to nothing: invisible
                if (Describe(entry.Name, JoinRel(rel, entry.Name), real) is not { } item) continue;
                if (items.Count >= MaxEntries) { truncated = true; break; }
                items.Add(item);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        items.Sort((a, b) => a.IsDirectory != b.IsDirectory ? (a.IsDirectory ? -1 : 1) : string.Compare(a.Name, b.Name, CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering));
        return new FileListing(rel, [.. items], truncated);
    }

    /// <summary>Searches names (a piece, case does not matter) in a folder and all its subfolders. Symlinks are not followed.</summary>
    public FileSearchResult? Search(string? relative, string? query, CancellationToken ct = default)
    {
        query = query?.Trim();
        if (string.IsNullOrEmpty(query) || query.Length > 100) return null;
        var parts = Segments(relative);
        var start = Resolve(relative);
        if (parts is null || start is null || !Directory.Exists(start)) return null;
        var results = new List<FileItem>();
        var truncated = false;
        var visited = 0;
        var queue = new Queue<(string Real, string Rel, int Depth)>();
        queue.Enqueue((start, Normalize(parts), 0));
        while (queue.Count > 0 && !truncated)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, rel, depth) = queue.Dequeue();
            IEnumerable<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos().ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var entry in entries)
            {
                if (entry.Name.StartsWith('.') || entry.LinkTarget is not null) continue;
                if (++visited > MaxVisited || results.Count >= MaxResults) { truncated = true; break; }
                var relPath = JoinRel(rel, entry.Name);
                if (entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase) && Describe(entry.Name, relPath, entry.FullName) is { } item) results.Add(item);
                if (entry is DirectoryInfo && depth < MaxDepth) queue.Enqueue((entry.FullName, relPath, depth + 1));
            }
        }
        results.Sort((a, b) => string.Compare(a.Path, b.Path, CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering));
        return new FileSearchResult([.. results], truncated);
    }

    /// <summary>Opens a file for reading. null when it is no allowed file. The caller closes the stream.</summary>
    public FileStream? OpenRead(string? relative)
    {
        var root = RealRoot();
        var real = Resolve(relative);
        if (root is null || real is null || !File.Exists(real)) return null;
        FileStream? stream = null;
        try
        {
            if (OperatingSystem.IsLinux())
            {
                // Open with O_NONBLOCK: a named pipe (FIFO) in the folder would otherwise make open(2) wait forever and block a thread.
                var fd = OpenNonBlocking(real, ReadOnly | NonBlocking | CloseOnExec);
                if (fd < 0) return null;
                var handle = new SafeFileHandle(fd, ownsHandle: true);
                try { stream = new FileStream(handle, FileAccess.Read, bufferSize: 1, isAsync: false); }
                catch { handle.Dispose(); throw; }
                // Only ordinary files: pipes cannot be positioned
                if (!stream.CanSeek) { stream.Dispose(); return null; }
                // Where does the opened descriptor really point? Catches a folder replaced by a symlink between the check and the open.
                var actual = new FileInfo("/proc/self/fd/" + stream.SafeFileHandle.DangerousGetHandle()).LinkTarget;
                if (actual is null || !Inside(actual, root)) { stream.Dispose(); return null; }
                return stream;
            }

            stream = new FileStream(real, new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.ReadWrite, Options = FileOptions.Asynchronous | FileOptions.SequentialScan, BufferSize = 1 });
            return stream;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            stream?.Dispose();
            return null;
        }
    }

    private const int ReadOnly = 0, NonBlocking = 0x800, CloseOnExec = 0x80000;     // Linux (x86-64 and arm64)

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int OpenNonBlocking(string path, int flags);
}
