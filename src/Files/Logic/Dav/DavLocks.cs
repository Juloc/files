namespace Files.Dav;

/// <summary>A write lock of the drive. <see cref="Space"/> is whose files it stands in (a person's id for My files, empty for Shared), <see cref="Holder"/> the key that made it.</summary>
public sealed record DavLock(string Token, Guid Space, string Path, bool Deep, Guid Holder, Guid Person, string Owner, int Seconds, DateTimeOffset Until);

/// <summary>What became of a LOCK: the lock, or null because another key holds one there; <see cref="Full"/> when the person has too many.</summary>
public readonly record struct DavLockAnswer(DavLock? Lock, bool Full = false);

/// <summary>
/// The locks of the drive (RFC 4918 class 2), in memory only: they end with a restart, after their time (at most an hour) or with UNLOCK. A lock keeps out OTHER keys, of anybody: a change is refused unless the lock's own key makes it, whatever token it sends.
/// The browser, the tools and the doors of other apps never ask here, so a forgotten lock never locks a person out of their files.
/// </summary>
public sealed class DavLocks(TimeProvider clock)
{
    public const int DefaultSeconds = 600, MaxSeconds = 3600, MaxPerPerson = 100;

    private readonly object _gate = new();
    private readonly List<DavLock> _locks = [];

    private static string Key(string path) => DavNames.Compose(path);

    private static bool Under(string folder, string path) => path.StartsWith(folder == "/" ? "/" : folder + "/", StringComparison.Ordinal) && path != folder;

    private void Sweep()
    {
        var now = clock.GetUtcNow();
        _locks.RemoveAll(l => l.Until <= now);
    }

    private static bool Covers(DavLock l, Guid space, string path) => l.Space == space && (l.Path == path || (l.Deep && Under(l.Path, path)));

    /// <summary>
    /// Whether a change of <paramref name="path"/> by <paramref name="holder"/> is kept out. <paramref name="tree"/>: everything below goes with it (delete, move). <paramref name="member"/>: the entry comes into or leaves its folder, so a lock on that folder counts too.
    /// </summary>
    public bool Blocked(Guid space, string path, Guid holder, bool tree = false, bool member = false)
    {
        path = Key(path);
        var parent = path.LastIndexOf('/') is > 0 and var i ? path[..i] : "/";
        lock (_gate)
        {
            Sweep();
            return _locks.Any(l => l.Holder != holder && l.Space == space && (Covers(l, space, path) || (tree && Under(path, l.Path)) || (member && l.Path == parent)));
        }
    }

    public DavLockAnswer Acquire(Guid space, string path, bool deep, Guid holder, Guid person, string owner, int? seconds)
    {
        path = Key(path);
        var time = Math.Clamp(seconds ?? DefaultSeconds, 1, MaxSeconds);
        lock (_gate)
        {
            Sweep();
            if (_locks.Any(l => l.Holder != holder && l.Space == space && (Covers(l, space, path) || (deep && Under(path, l.Path))))) return new DavLockAnswer(null);
            _locks.RemoveAll(l => l.Holder == holder && l.Space == space && l.Path == path);
            if (_locks.Count(l => l.Person == person) >= MaxPerPerson) return new DavLockAnswer(null, Full: true);
            var made = new DavLock("opaquelocktoken:" + Guid.NewGuid(), space, path, deep, holder, person, owner, time, clock.GetUtcNow().AddSeconds(time));
            _locks.Add(made);
            return new DavLockAnswer(made);
        }
    }

    /// <summary>The holder's lock with this token that covers the path, given more time; null when there is none.</summary>
    public DavLock? Refresh(Guid space, string path, Guid holder, string token, int? seconds)
    {
        path = Key(path);
        var time = Math.Clamp(seconds ?? DefaultSeconds, 1, MaxSeconds);
        lock (_gate)
        {
            Sweep();
            var i = _locks.FindIndex(l => l.Holder == holder && l.Token == token && Covers(l, space, path));
            return i < 0 ? null : _locks[i] = _locks[i] with { Seconds = time, Until = clock.GetUtcNow().AddSeconds(time) };
        }
    }

    public bool Release(Guid space, string path, Guid holder, string token)
    {
        path = Key(path);
        lock (_gate)
        {
            Sweep();
            return _locks.RemoveAll(l => l.Holder == holder && l.Token == token && Covers(l, space, path)) > 0;
        }
    }

    /// <summary>What was at the path is gone or moved away: its locks and those below it end.</summary>
    public void Drop(Guid space, string path)
    {
        path = Key(path);
        lock (_gate) _locks.RemoveAll(l => l.Space == space && (l.Path == path || Under(path, l.Path)));
    }

    /// <summary>The locks that cover a path, for <c>lockdiscovery</c>.</summary>
    public IReadOnlyList<DavLock> On(Guid space, string path)
    {
        path = Key(path);
        lock (_gate)
        {
            Sweep();
            return [.. _locks.Where(l => Covers(l, space, path))];
        }
    }
}
