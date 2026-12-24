using Files.Explorer;

namespace Files.Tests.Explorer;

/// <summary>
/// The stand-in for the machine engine behind the seam <see cref="IHostFiles"/> : every place is a folder of a throwaway directory of the test, "/" being that folder. It has what the engine will have to give: places per person,
/// one that asks for a password, one whose host key must be confirmed, one that works as root. Nothing is real: the password and the key id are made up (SEC-06).
/// </summary>
internal sealed class FakeHostFiles(string baseDir) : IHostFiles
{
    public const string Password = "pw-made-up-1", KeyId = "key-made-up-1";
    public static readonly string[] Names = ["host1", "host2", "locked", "keyed", "rootbox"];

    /// <summary>The machines whose person chose "read only" (decision 139).</summary>
    public HashSet<string> ReadOnly { get; } = [];

    private FilePlace Place(string id) => new(id, "Machine " + id, id == "rootbox", Access: ReadOnly.Contains(id) ? FilePlace.Reads : FilePlace.Writes);

    public string Dir(string id) { var d = Path.Combine(baseDir, id); Directory.CreateDirectory(d); return d; }

    public Task<IReadOnlyList<FilePlace>> PlacesAsync(Guid userId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<FilePlace>>(Names.Select(n => Place(n)).ToList());

    /// <summary>What a machine part may tell about a drive (the start page): made-up numbers for one place, nothing for the others.</summary>
    public Task<PlaceUsage?> UsageAsync(Guid userId, string placeId, CancellationToken ct)
    {
        Interlocked.Increment(ref _usageCalls);
        if (UsageFault is { } fault) throw fault;
        return Task.FromResult<PlaceUsage?>(placeId == "host1" ? new PlaceUsage(600_000_000_000, 8_000_000_000_000, "2 drives, made up") : null);
    }

    private int _usageCalls;

    /// <summary>How many times the usage of a place was really asked (a cached answer asks nothing).</summary>
    public int UsageCalls => _usageCalls;

    /// <summary>When set, asking for the usage throws this (a place that fails in a way nobody planned).</summary>
    public Exception? UsageFault { get; set; }

    /// <summary>Runs before a file is read: a test holds a job in the middle here.</summary>
    public Func<Task>? Reading { get; set; }

    /// <summary>Runs before a folder of a machine is listed, with the request's own end: a slow machine.</summary>
    public Func<CancellationToken, Task>? Listing { get; set; }

    /// <summary>Runs before each change on a machine ("create", "rename", "delete", "rmdir") with the path: a test changes something in the middle of a step here.</summary>
    public Action<string, string>? Changing { get; set; }

    /// <summary>Runs before each opening of a place: a test changes something between two steps here.</summary>
    public Action? Opening { get; set; }

    public Task<OpenedPlace> OpenAsync(Guid userId, string placeId, PlaceLogon? logon, string? acceptHostKey, CancellationToken ct)
    {
        Opening?.Invoke();
        if (!Names.Contains(placeId)) throw new PlaceProblem("connection_not_found", "No such place.");
        if (placeId == "locked" && logon?.Password != Password) throw new PlaceProblem(logon?.Password is null ? "password_required" : "logon_failed", "Password.");
        if (placeId == "keyed" && acceptHostKey != KeyId)
            throw new PlaceProblem("host_key_changed", "Key.", new Dictionary<string, string> { ["key"] = KeyId, ["fingerprint"] = "SHA256:made-up-fingerprint", ["algorithm"] = "ssh-ed25519" });
        return Task.FromResult(new OpenedPlace(Place(placeId), new LocalSession(Dir(placeId), () => Reading?.Invoke() ?? Task.CompletedTask, (step, path) => Changing?.Invoke(step, path), ct => Listing?.Invoke(ct) ?? Task.CompletedTask)));
    }
}

/// <summary>A place on the local disk below <c>root</c> (the fake of <see cref="IFileSession"/>): what a real session answers for a plain folder, errors included.</summary>
internal sealed class LocalSession(string root, Func<Task>? reading = null, Action<string, string>? changing = null, Func<CancellationToken, Task>? listing = null) : IFileSession
{
    public string HomeDirectory => "/";

    private string Real(string path) => Path.GetFullPath(root + path);

    private static RemoteEntry Entry(FileSystemInfo info, string path)
    {
        var link = info.LinkTarget is not null;
        var kind = link ? RemoteKind.Link : info is DirectoryInfo ? RemoteKind.Directory : RemoteKind.File;
        RemoteKind? resolved = link ? (Directory.Exists(info.FullName) ? RemoteKind.Directory : File.Exists(info.FullName) ? RemoteKind.File : null) : null;
        return new RemoteEntry(info.Name, path, kind, info is FileInfo f ? f.Length : 0, info.LastWriteTimeUtc, "rwxr-xr-x", resolved);
    }

    private static string Join(string dir, string name) => dir == "/" ? "/" + name : dir + "/" + name;

    public async Task<RemoteListing> ListAsync(string directory, int limit, CancellationToken ct)
    {
        if (listing is not null) await listing(ct);
        var real = Real(directory);
        if (!Directory.Exists(real)) throw new RemoteFileException(File.Exists(real) ? RemoteFileError.NotADirectory : RemoteFileError.NotFound, "no folder");
        var all = new DirectoryInfo(real).EnumerateFileSystemInfos().Select(i => Entry(i, Join(directory, i.Name))).ToList();
        return new RemoteListing(all.Take(limit).ToList(), all.Count > limit, 0);
    }

    public Task<RemoteEntry?> StatAsync(string path, bool follow, CancellationToken ct)
    {
        var real = Real(path);
        FileSystemInfo info = Directory.Exists(real) ? new DirectoryInfo(real) : new FileInfo(real);
        if (!info.Exists) return Task.FromResult<RemoteEntry?>(null);
        if (follow && info.LinkTarget is not null)
        {
            var target = info.ResolveLinkTarget(true);
            if (target is null || !target.Exists) return Task.FromResult<RemoteEntry?>(null);
            info = target;
        }
        return Task.FromResult<RemoteEntry?>(Entry(info, path));
    }

    public async Task<Stream> OpenReadAsync(string path, CancellationToken ct)
    {
        var real = Real(path);
        if (!File.Exists(real)) throw new RemoteFileException(RemoteFileError.NotFound, "no file");
        if (reading is not null) await reading();
        return new FileStream(real, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    public Task<Stream> CreateAsync(string path, CancellationToken ct)
    {
        changing?.Invoke("create", path);
        var real = Real(path);
        if (File.Exists(real) || Directory.Exists(real)) throw new RemoteFileException(RemoteFileError.Exists, "exists");
        return Task.FromResult<Stream>(new FileStream(real, FileMode.CreateNew, FileAccess.Write));
    }

    public Task RenameAsync(string from, string to, bool overwrite, bool fromIsLink, CancellationToken ct)
    {
        changing?.Invoke("rename", from);
        var (a, b) = (Real(from), Real(to));
        if (!overwrite && (File.Exists(b) || Directory.Exists(b))) throw new RemoteFileException(RemoteFileError.Exists, "exists");
        if (Directory.Exists(a) && !new FileInfo(a).Attributes.HasFlag(FileAttributes.ReparsePoint)) Directory.Move(a, b); else File.Move(a, b, overwrite);
        return Task.CompletedTask;
    }

    public Task DeleteFileAsync(string path, bool isLink, CancellationToken ct)
    {
        changing?.Invoke("delete", path);
        var real = Real(path);
        if (!File.Exists(real) && new FileInfo(real).LinkTarget is null) throw new RemoteFileException(RemoteFileError.NotFound, "no file");
        File.Delete(real);
        return Task.CompletedTask;
    }

    public Task DeleteDirectoryAsync(string path, CancellationToken ct)
    {
        changing?.Invoke("rmdir", path);
        var real = Real(path);
        if (Directory.EnumerateFileSystemEntries(real).Any()) throw new RemoteFileException(RemoteFileError.NotEmpty, "not empty");
        Directory.Delete(real);
        return Task.CompletedTask;
    }

    public Task CreateDirectoryAsync(string path, CancellationToken ct)
    {
        var real = Real(path);
        if (File.Exists(real) || Directory.Exists(real)) throw new RemoteFileException(RemoteFileError.Exists, "exists");
        Directory.CreateDirectory(real);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
