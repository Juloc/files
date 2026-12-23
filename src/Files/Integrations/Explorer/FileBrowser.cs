using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Files.Explorer;

public sealed record FileItem(string Name, string Path, bool IsDirectory, long? Size, DateTimeOffset Modified, int? Items, bool IsLink = false, DateTimeOffset? Born = null, FileSign? Sign = null);
public sealed record FileListing(string Path, FileItem[] Entries, bool Truncated);
public sealed record FileSearchResult(FileItem[] Results, bool Truncated);

/// <summary>
/// Access to exactly ONE folder (the root) and everything below it: a local place of the app (the shared folder or a person's own folder, decision 15; moved from the old JulOS, <c>docs/ARCHITECTURE.md</c> there). Promises:
/// <list type="bullet">
/// <item>Paths are always relative to the root ("a/b"); ".." is refused, a leading "/" means the root, not the file system.</item>
/// <item>Every path is resolved step by step, symlinks included (chains and relative targets too). When the result lies outside the real root the entry is neither listed nor opened. A symlink to a target inside the root is allowed.</item>
/// <item>Names with a dot at the start (.agent, .env, ...) are invisible and unreachable.</item>
/// <item>After opening, a second check looks where the file descriptor really points (closes the window between check and open).</item>
/// <item>A write resolves the PARENT through the same steps and never follows a link in the final component (a new file is made with O_CREAT|O_EXCL|O_NOFOLLOW, a delete removes the link and not its target, a rename moves the link). The one hidden name a write may
/// touch is the temporary name of <see cref="FileTransfer"/> (<see cref="IsTempName"/>); it is never listed.</item>
/// </list>
/// Meant for Linux only (path separator "/"). Not detected: hard links (a second directory entry of the same file).
/// </summary>
public sealed partial class FileBrowser
{
    public const int MaxEntries = 50_000, MaxResults = 200, MaxVisited = 50_000, MaxDepth = 16, MaxSegments = 64, MaxPathLength = 4096, MaxLinkHops = 40;

    private readonly string? _root;

    /// <param name="root">The folder; empty or "off" switches the place off.</param>
    public FileBrowser(string? root)
    {
        root = root?.Trim();
        if (string.IsNullOrEmpty(root) || root.Equals("off", StringComparison.OrdinalIgnoreCase)) return;
        _root = Path.GetFullPath(root);
    }

    private FileBrowser(FileBrowser from, Func<string, bool> allowed) => (_root, _allowed) = (from._root, allowed);

    private readonly Func<string, bool>? _allowed;

    /// <summary>
    /// The same folder for a caller that may only reach parts of it (the AI's releases, decision 101). <paramref name="allowed"/> is asked with where the OPENED handle really lies ("/a/b"), right before the step on it, so nothing that is swapped after a
    /// check leads anywhere else; a refusal is <c>not_released</c>.
    /// </summary>
    public FileBrowser Guarded(Func<string, bool> allowed) => new(this, allowed);

    private static string Within(string actual, string root) => actual == root ? "/" : actual[root.TrimEnd('/').Length..];

    private bool Allows(string actual, string root) => _allowed is null || _allowed(Within(actual, root));

    private static PlaceProblem NotAllowed() => new("not_released", "Not released for the AI.");

    /// <summary>A folder held open: <see cref="Real"/> is where that handle really is, and every step on a name in it goes through the handle.</summary>
    private readonly record struct Held(SafeFileHandle Handle, string Real) : IDisposable
    {
        public int Fd => (int)Handle.DangerousGetHandle();

        /// <summary>The path of a name in the held folder, whatever has happened to the folder's own path meanwhile.</summary>
        public string Under(string name) => $"/proc/self/fd/{Fd}/{name}";

        public void Dispose() => Handle.Dispose();
    }

    private static Held Hold(string directory)
    {
        var fd = OpenNonBlocking(directory, PathOnly | CloseOnExec);
        if (fd < 0) throw Errno("The folder could not be opened.");
        var handle = new SafeFileHandle(fd, ownsHandle: true);
        if (new FileInfo("/proc/self/fd/" + fd).LinkTarget is { } real) return new Held(handle, real);
        handle.Dispose();
        throw new RemoteFileException(RemoteFileError.Denied, "This place is not allowed.");
    }

    /// <summary>The parent folder of an entry held open, checked: inside the root, and the entry in it within what the caller may reach.</summary>
    private Held HoldParent(string full, string name)
    {
        var root = RealRoot() ?? throw new RemoteFileException(RemoteFileError.NotFound, "Path not found.");
        var held = Hold(Path.GetDirectoryName(full)!);
        try
        {
            if (!Inside(held.Real, root)) throw new RemoteFileException(RemoteFileError.Denied, "This place is not allowed.");
            return Allows(Join(held.Real, name), root) ? held : throw NotAllowed();
        }
        catch { held.Dispose(); throw; }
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

    /// <summary>
    /// Where "a/b" really lies once every link is followed, as a path of this folder ("/x/y"): the deepest part that exists is resolved, what does not exist yet stays as written. Null when it leads outside the folder (or a link leads nowhere).
    /// The releases for the AI are compared with this (decision 93).
    /// </summary>
    public string? RealRelative(string? relative)
    {
        var root = RealRoot();
        var parts = Segments(relative);
        if (root is null || parts is null) return null;
        for (var n = parts.Length; ; n--)
        {
            var full = parts.Take(n).Aggregate(root, Join);
            var isLink = n > 0 && new FileInfo(full).LinkTarget is not null;
            if (n > 0 && !isLink && !File.Exists(full) && !Directory.Exists(full)) continue;
            var real = RealPath(full);
            if (real is null || !Inside(real, root) || (isLink && !File.Exists(real) && !Directory.Exists(real))) return null;
            var inside = real == root ? "" : real[root.TrimEnd('/').Length..].TrimStart('/');
            return "/" + string.Join('/', parts.Skip(n).Prepend(inside).Where(s => s.Length > 0));
        }
    }

    private static string Normalize(string[] parts) => string.Join('/', parts);

    private static string? Safe(FileSystemInfo entry, string folder, string root)
    {
        var full = Join(folder, entry.Name);
        var real = entry.LinkTarget is null ? full : RealPath(full);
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

    private static FileItem? Describe(string name, string relPath, string real, bool isLink = false)
    {
        try
        {
            if (Directory.Exists(real)) { var d = new DirectoryInfo(real); return new FileItem(name, relPath, true, null, d.LastWriteTimeUtc, CountItems(real), isLink, d.CreationTimeUtc, FileSign.Read(real)); }
            if (File.Exists(real)) { var f = new FileInfo(real); return new FileItem(name, relPath, false, f.Length, f.LastWriteTimeUtc, null, isLink, f.CreationTimeUtc, FileSign.Read(real)); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* unreadable: not shown */ }
        return null;
    }

    /// <summary>The content of a folder: folders first, then by name. null when it does not exist or is not allowed.</summary>
    public FileListing? List(string? relative, int max = MaxEntries, bool head = false)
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
            using Held? held = _allowed is null ? null : Hold(dir);
            if (held is { } h && !(Inside(h.Real, root) && Allows(h.Real, root))) throw NotAllowed();
            var parent = held?.Real ?? dir;
            var all = new DirectoryInfo(held is { } open ? $"/proc/self/fd/{open.Fd}/" : dir).EnumerateFileSystemInfos();
            // the first ones by name (decision 118): the names alone are read and put in order, and only the asked ones are looked at, so a folder of many thousands answers at once
            if (head) all = all.OrderBy(e => e is DirectoryInfo ? 0 : 1).ThenBy(e => e.Name, Comparer<string>.Create(RemotePath.NaturalCompare));
            foreach (var entry in all)
            {
                if (entry.Name.StartsWith('.')) continue;
                if (Safe(entry, parent, root) is not { } real) continue;     // a symlink to the outside, a loop or to nothing: invisible
                if (Describe(entry.Name, JoinRel(rel, entry.Name), real, entry.LinkTarget is not null) is not { } item) continue;
                if (items.Count >= max) { truncated = true; break; }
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
                if (!Allows(actual, root)) { stream.Dispose(); throw NotAllowed(); }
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

    // ---------- marks (decision 96) ----------

    /// <summary>Which entry on disk this is, whatever its name: the inode number with the time of its making where the file system keeps one (a number is used again, the pair is not). Null when there is nothing.</summary>
    public string? Identity(string? relative, bool follow)
    {
        var full = follow || Segments(relative) is { Length: 0 } ? Resolve(relative) : Entry(relative, allowTemp: false)?.Full;
        if (full is null || Statx(-100, full, follow ? 0 : 0x100 /* AT_SYMLINK_NOFOLLOW */, 0x900 /* STATX_INO | STATX_BTIME */, out var found) != 0) return null;
        return (found.Mask & 0x800) != 0 ? $"{found.Inode}-{found.BornSeconds}.{found.BornNanos}" : $"{found.Inode}";
    }

    /// <summary>One line per entry below a folder, in the order of the names, hidden names included, links not followed; the temporary files of a write are left out. Throws when there is more than the limits allow.</summary>
    public IReadOnlyList<string> Tree(string? relative, int maxItems, int maxDepth, CancellationToken ct)
    {
        if (Resolve(relative) is not { } start || !Directory.Exists(start)) throw new RemoteFileException(RemoteFileError.NotFound, "Path not found.");
        var lines = new List<string>();
        void Walk(string dir, string below, int depth)
        {
            ct.ThrowIfCancellationRequested();
            if (depth >= maxDepth) throw new FileRuleException("too_deep", "The folder is nested too deep.");
            foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                if (IsTempName(e.Name)) continue;
                if (lines.Count >= maxItems) throw new FileRuleException("too_many_items", "Too many entries.");
                var name = below + "/" + e.Name;
                var link = e.LinkTarget is not null;
                lines.Add(link ? $"{name}|Link|{e.LinkTarget}" : e is FileInfo f ? $"{name}|File|{f.Length}|{f.LastWriteTimeUtc.Ticks}" : $"{name}|Directory");
                if (!link && e is DirectoryInfo) Walk(e.FullName, name, depth + 1);
            }
        }
        Walk(start, "", 0);
        return lines;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct StatxBuffer
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(80)] public long BornSeconds;
        [FieldOffset(88)] public uint BornNanos;
    }

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Statx(int directory, string path, int flags, uint mask, out StatxBuffer buffer);

    /// <summary>Who made and changed an entry (decision 120); without a name for a file nobody signed, null when there is none.</summary>
    public FileSign? SignOf(string? relative) =>
        Entry(relative, allowTemp: true) is not { } e || !(File.Exists(e.Full) || Directory.Exists(e.Full)) ? null : FileSign.Read(e.Full) ?? new FileSign(File.GetCreationTimeUtc(e.Full), null, 0, null);

    /// <summary>Signs an entry with its person: <paramref name="former"/> is what the file it replaces said, so its maker stays. The time it was changed at is the entry's own.</summary>
    public void Sign(string? relative, Guid person, FileSign? former, DateTimeOffset now)
    {
        if (Entry(relative, allowTemp: true) is not { } e) return;
        try { new FileSign(former?.Made ?? now, former is null ? person : former.MadeBy, File.GetLastWriteTimeUtc(e.Full).Ticks, person).Write(e.Full); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { /* a name is an addition: the file is there without it */ }
    }

    // ---------- writing (decision 15) ----------

    /// <summary>The temporary name of a write (<c>.files-&lt;12 hex&gt;.part</c>): the one hidden name a write may touch; a listing never shows it.</summary>
    public static bool IsTempName(string? name) =>
        name is { Length: 24 } && name.StartsWith(".files-", StringComparison.Ordinal) && name.EndsWith(".part", StringComparison.Ordinal) && name.AsSpan(7, 12).IndexOfAnyExcept("0123456789abcdef") < 0;

    /// <summary>Where an entry lies: its real parent folder (inside the root, a folder) and its name. The final component is NOT resolved. null when refused (".." , NUL, a hidden name other than the temporary one, no parent, the root itself).</summary>
    private (string Full, string Rel, string Name)? Entry(string? relative, bool allowTemp)
    {
        relative ??= "";
        if (relative.Length > MaxPathLength || relative.Contains('\0')) return null;
        var parts = relative.Split('/').Where(s => s.Length > 0 && s != ".").ToList();
        if (parts.Count == 0 || parts.Count > MaxSegments || parts.Contains("..")) return null;
        var name = parts[^1];
        if (name.StartsWith('.') && !(allowTemp && IsTempName(name))) return null;
        var parentRel = string.Join('/', parts.Take(parts.Count - 1));
        if (Resolve(parentRel) is not { } parent || !Directory.Exists(parent)) return null;
        return (Join(parent, name), string.Join('/', parts), name);
    }

    /// <summary>What the entry is itself (a link is a link): null when there is nothing or it is refused or a link leads outside. The size is the target's for a link to a file.</summary>
    public FileItem? Lstat(string? relative, bool allowTemp = false)
    {
        if (Entry(relative, allowTemp) is not { } e) return null;
        var root = RealRoot();
        if (root is null) return null;
        try
        {
            var info = new FileInfo(e.Full);
            if (info.LinkTarget is not null)
            {
                var real = RealPath(e.Full);
                return real is not null && Inside(real, root) ? Describe(e.Name, e.Rel, real, isLink: true) : null;
            }
            return Describe(e.Name, e.Rel, e.Full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Makes a NEW file (never replaces, never follows a link) and opens it for writing. <see cref="RemoteFileError.Exists"/> when there is something with that name.</summary>
    public FileStream CreateNew(string? relative)
    {
        var e = Entry(relative, allowTemp: true) ?? throw Refused(relative);
        var root = RealRoot() ?? throw new RemoteFileException(RemoteFileError.NotFound, "Path not found.");
        using var parent = HoldParent(e.Full, e.Name);
        var fd = OpenCreate(parent.Fd, e.Name, WriteOnly | Create | Exclusive | NoFollow | CloseOnExec, 420 /* 0644 */);
        if (fd < 0) throw Errno("The file could not be made.");
        var handle = new SafeFileHandle(fd, ownsHandle: true);
        FileStream? stream = null;
        try
        {
            stream = new FileStream(handle, FileAccess.Write, bufferSize: 1, isAsync: false);
            // where did the descriptor land? The file is ours (O_EXCL), so when that is not where it may be, it goes again.
            var actual = new FileInfo("/proc/self/fd/" + stream.SafeFileHandle.DangerousGetHandle()).LinkTarget;
            if (actual is null || !Inside(actual, root) || !Allows(actual, root))
            {
                stream.Dispose();
                Unlink(parent.Fd, e.Name, 0);
                if (actual is not null && Inside(actual, root)) throw NotAllowed();
                throw new RemoteFileException(RemoteFileError.Denied, "This place is not allowed.");
            }
            return stream;
        }
        catch { (stream as IDisposable ?? handle).Dispose(); throw; }
    }

    /// <summary>
    /// Renames or moves inside the root; both parents are resolved and held open, neither final component is followed (a link is moved as a link). Without <paramref name="overwrite"/> a target is <see cref="RemoteFileError.Exists"/> (and the kernel refuses
    /// to replace it even when somebody was faster); with it only a file replaces a file: a folder or a link is never replaced and a folder never replaces anything.
    /// </summary>
    public void Rename(string? from, string? to, bool overwrite)
    {
        var f = Entry(from, allowTemp: true) ?? throw Refused(from);
        var t = Entry(to, allowTemp: false) ?? throw Refused(to);
        using var a = HoldParent(f.Full, f.Name);
        using var b = HoldParent(t.Full, t.Name);
        var source = Kind(a.Under(f.Name)) ?? throw new RemoteFileException(RemoteFileError.NotFound, "Path not found.");
        var target = Kind(b.Under(t.Name));
        if (target is not null)
        {
            if (!overwrite) throw new RemoteFileException(RemoteFileError.Exists, "This path exists.");
            if (source != 'f' || target != 'f') throw new RemoteFileException(RemoteFileError.Denied, "Only a file replaces a file.");
        }
        var rc = target is null ? RenameNoReplace(a.Fd, f.Name, b.Fd, t.Name, b.Under(t.Name)) : RenameAt2(a.Fd, f.Name, b.Fd, t.Name, 0);
        if (rc != 0) throw Errno("The entry could not be moved.");
    }

    /// <summary>Removes a file or a link (a link goes, its target stays); a folder is refused.</summary>
    public void DeleteFile(string? relative)
    {
        var e = Entry(relative, allowTemp: true) ?? throw Refused(relative);
        using var parent = HoldParent(e.Full, e.Name);
        if (Unlink(parent.Fd, e.Name, 0) != 0) throw Errno("The file could not be deleted.");
    }

    /// <summary>Removes an empty folder (<see cref="RemoteFileError.NotEmpty"/> otherwise); a link to a folder is not a folder here.</summary>
    public void DeleteDirectory(string? relative)
    {
        var e = Entry(relative, allowTemp: false) ?? throw Refused(relative);
        using var parent = HoldParent(e.Full, e.Name);
        if (Kind(parent.Under(e.Name)) == 'd') RemoveTempFiles(parent.Under(e.Name), DateTime.MaxValue);       // a leftover of an upload is invisible and must not make a folder "not empty" (decision 15)
        if (Unlink(parent.Fd, e.Name, 0x200 /* AT_REMOVEDIR */) != 0) throw Errno("The folder could not be deleted.");
    }

    /// <summary>Unlinks the temporary files (<see cref="IsTempName"/>, real files only) directly in <paramref name="folder"/> whose last change is before <paramref name="cutoff"/>; the number removed. Nothing else is touched.</summary>
    private static int RemoveTempFiles(string folder, DateTime cutoff)
    {
        var n = 0;
        try
        {
            foreach (var f in new DirectoryInfo(folder).EnumerateFiles(".files-*.part"))
                if (IsTempName(f.Name) && f.LinkTarget is null && f.LastWriteTimeUtc < cutoff && Unlink(-100, f.FullName, 0) == 0) n++;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the folder is gone or unreadable: nothing to sweep */ }
        return n;
    }

    /// <summary>The sweep of leftovers: walks the whole place (links are not followed) and removes the temporary files older than <paramref name="cutoff"/>; the number removed. Hidden folders are not entered.</summary>
    public int SweepTemp(DateTime cutoff)
    {
        if (RealRoot() is not { } root) return 0;
        var n = 0;
        var pending = new Stack<(string Dir, int Depth)>();
        pending.Push((root, 0));
        while (pending.Count > 0)
        {
            var (dir, depth) = pending.Pop();
            n += RemoveTempFiles(dir, cutoff);
            if (depth >= 64) continue;
            try
            {
                foreach (var d in new DirectoryInfo(dir).EnumerateDirectories())
                    if (!d.Name.StartsWith('.') && d.LinkTarget is null) pending.Push((d.FullName, depth + 1));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* skip it */ }
        }
        return n;
    }

    /// <summary>
    /// Moves an entry (a link as a link, never followed) OUT of the root to <paramref name="destination"/>, a path the app itself made outside every place (the recycle bin, decision 47). The source is resolved like every write; nothing is replaced
    /// (<see cref="RemoteFileError.Exists"/>). A rename, so both must lie on one file system; another one is <see cref="RemoteFileError.Failed"/> and nothing moves.
    /// </summary>
    public void MoveOut(string? relative, string destination)
    {
        var e = Entry(relative, allowTemp: false) ?? throw Refused(relative);
        using var parent = HoldParent(e.Full, e.Name);
        if (Kind(parent.Under(e.Name)) is null) throw new RemoteFileException(RemoteFileError.NotFound, "Path not found.");
        if (RenameNoReplace(parent.Fd, e.Name, -100 /* AT_FDCWD */, destination, destination) != 0) throw Errno("The entry could not be moved.");
    }

    /// <summary>The other way: moves <paramref name="source"/> (a path the app made outside every place) to a free name INSIDE the root; the target's parent is resolved like every write, so nothing lands outside the root. Nothing is replaced.</summary>
    public void MoveIn(string source, string? relative)
    {
        var t = Entry(relative, allowTemp: false) ?? throw Refused(relative);
        using var parent = HoldParent(t.Full, t.Name);
        if (Kind(source) is null) throw new RemoteFileException(RemoteFileError.NotFound, "Path not found.");
        if (RenameNoReplace(-100 /* AT_FDCWD */, source, parent.Fd, t.Name, parent.Under(t.Name)) != 0) throw Errno("The entry could not be moved.");
    }

    /// <summary>Makes the folder and every missing one above it (each step resolved like <see cref="MakeDirectory"/>); a folder that is there is fine, a file in the way is <see cref="RemoteFileError.Exists"/>.</summary>
    public void MakeDirectories(string? relative)
    {
        var parts = Segments(relative);
        if (parts is null) throw Refused(relative);
        var current = "";
        foreach (var part in parts)
        {
            current = JoinRel(current, part);
            if (Resolve(current) is { } real) { if (Directory.Exists(real)) continue; throw new RemoteFileException(RemoteFileError.Exists, "This path exists."); }
            MakeDirectory(current);
        }
    }

    /// <summary>Makes a folder; <see cref="RemoteFileError.Exists"/> when the name is taken.</summary>
    public void MakeDirectory(string? relative)
    {
        var e = Entry(relative, allowTemp: false) ?? throw Refused(relative);
        using var parent = HoldParent(e.Full, e.Name);
        if (MakeDir(parent.Fd, e.Name, 493 /* 0755 */) != 0) throw Errno("The folder could not be made.");
    }

    private static RemoteFileException Refused(string? relative) =>
        Segments(relative) is null || string.IsNullOrWhiteSpace(relative?.Trim('/'))
            ? new RemoteFileException(RemoteFileError.Denied, "This name is not allowed.")
            : new RemoteFileException(RemoteFileError.NotFound, "Path not found.");

    /// <summary>'f' a file, 'd' a folder, 'l' a link (to anything); null when there is nothing (a link is looked at, not followed).</summary>
    private static char? Kind(string full)
    {
        var info = new FileInfo(full);
        if (info.LinkTarget is not null) return 'l';
        if (Directory.Exists(full)) return 'd';
        return info.Exists ? 'f' : null;
    }

    private static RemoteFileException Errno(string message) => Marshal.GetLastPInvokeError() switch
    {
        2 => new(RemoteFileError.NotFound, "Path not found."),
        17 => new(RemoteFileError.Exists, "This path exists."),
        39 or 66 => new(RemoteFileError.NotEmpty, "The folder is not empty."),
        20 => new(RemoteFileError.NotADirectory, "This is not a folder."),
        18 => new(RemoteFileError.OtherDevice, "The target is on another file system."),
        1 or 13 or 21 or 30 or 40 => new(RemoteFileError.Denied, "Not allowed."),
        _ => new(RemoteFileError.Failed, message),
    };

    private static int RenameNoReplace(int fromDir, string from, int toDir, string to, string toPath)
    {
        var rc = RenameAt2(fromDir, from, toDir, to, 1 /* RENAME_NOREPLACE */);
        if (rc == 0 || Marshal.GetLastPInvokeError() is not (22 or 38)) return rc;
        return Kind(toPath) is null ? RenameAt2(fromDir, from, toDir, to, 0) : SetExists();     // a file system without the flag: the check before it has to do
    }

    private static int SetExists() { Marshal.SetLastPInvokeError(17); return -1; }

    private const int WriteOnly = 1, Create = 0x40, Exclusive = 0x80, PathOnly = 0x200000;
    private static int NoFollow => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 0x8000 : 0x20000;      // the one flag that differs between x86-64 and arm64

    [LibraryImport("libc", EntryPoint = "openat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int OpenCreate(int directory, string name, int flags, int mode);

    [LibraryImport("libc", EntryPoint = "renameat2", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int RenameAt2(int fromDir, string from, int toDir, string to, uint flags);

    [LibraryImport("libc", EntryPoint = "unlinkat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Unlink(int directory, string name, int flags);

    [LibraryImport("libc", EntryPoint = "mkdirat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int MakeDir(int directory, string name, int mode);

    private const int ReadOnly = 0, NonBlocking = 0x800, CloseOnExec = 0x80000;     // Linux (x86-64 and arm64)

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int OpenNonBlocking(string path, int flags);
}
