namespace Files.Explorer;

/// <summary>A connected session that <see cref="SessionPool"/> keeps for reuse: it says whether it still works, and closes when disposed.</summary>
public interface IPooledSession : IAsyncDisposable
{
    bool IsAlive { get; }
}

/// <summary>
/// The pool of sessions per person (decision 7): at most <see cref="MaxPerPerson"/> sessions of one person are open at the same time (idle and in use together), a session that nobody used for <see cref="IdleLimit"/> is closed, and a session that is
/// given back (the lease is disposed) goes idle again for the next caller of the same connection. A session is only ever given to the person it was made for: the person's id is part of every look-up, so a connection id of another person finds nothing.
/// Closing happens off the caller's thread. The pool knows nothing of SSH; <see cref="IPooledSession"/> is all it needs, so the rules are tested without a network.
/// </summary>
public sealed class SessionPool : IDisposable
{
    public const int MaxPerPerson = 4;

    public static readonly TimeSpan IdleLimit = TimeSpan.FromSeconds(60);

    private sealed class Slot(Guid user, string key, IPooledSession session)
    {
        public Guid User { get; } = user;
        public string Key { get; } = key;
        public IPooledSession Session { get; } = session;
        public bool InUse { get; set; } = true;
        public DateTimeOffset IdleSince { get; set; }
    }

    private readonly object _lock = new();
    private readonly List<Slot> _slots = [];
    private readonly Dictionary<Guid, int> _pending = [];
    private readonly TimeProvider _time;
    private readonly ITimer _timer;
    private bool _disposed;

    public SessionPool(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _timer = _time.CreateTimer(_ => Sweep(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
    }

    /// <summary>Sessions of this person that are open now: idle, in use and being made.</summary>
    public int Count(Guid user)
    {
        lock (_lock) return _slots.Count(s => s.User == user) + _pending.GetValueOrDefault(user);
    }

    /// <summary>An idle session of this person for this connection key, now in use; null when there is none (or it died or ran out).</summary>
    public IPooledSession? Take(Guid user, string key)
    {
        List<IPooledSession> close = [];
        IPooledSession? found = null;
        lock (_lock)
        {
            Expire(close);
            var slot = _slots.FirstOrDefault(s => !s.InUse && s.User == user && s.Key == key);
            if (slot is not null) { slot.InUse = true; found = slot.Session; }
        }
        CloseInBackground(close);
        return found;
    }

    /// <summary>
    /// Room for ONE new session of this person, taken before it is made (<see cref="Add"/> when it works, <see cref="Cancel"/> when it fails). At the limit the oldest idle session of the person makes room; when all are in use: <c>too_many_sessions</c>.
    /// </summary>
    public void Reserve(Guid user)
    {
        List<IPooledSession> close = [];
        try
        {
            lock (_lock)
            {
                if (_disposed) throw new PlaceProblem("unreachable", "The place is not available.");
                Expire(close);
                if (_slots.Count(s => s.User == user) + _pending.GetValueOrDefault(user) >= MaxPerPerson)
                {
                    var oldest = _slots.Where(s => s.User == user && !s.InUse).OrderBy(s => s.IdleSince).FirstOrDefault();
                    if (oldest is null) throw new PlaceProblem("too_many_sessions", "Too many places are open at the same time.");
                    _slots.Remove(oldest);
                    close.Add(oldest.Session);
                }
                _pending[user] = _pending.GetValueOrDefault(user) + 1;
            }
        }
        finally { CloseInBackground(close); }
    }

    /// <summary>Gives the reservation up (the session could not be made).</summary>
    public void Cancel(Guid user)
    {
        lock (_lock) Unreserve(user);
    }

    /// <summary>The reserved session is made: it is in use (the caller holds it) until <see cref="Return"/> or <see cref="Discard"/>.</summary>
    public void Add(Guid user, string key, IPooledSession session)
    {
        var closeNow = false;
        lock (_lock)
        {
            Unreserve(user);
            if (_disposed) closeNow = true; else _slots.Add(new Slot(user, key, session));
        }
        if (closeNow) CloseInBackground([session]);
    }

    /// <summary>The caller is done with the session: it goes idle (or is closed when it died).</summary>
    public void Return(IPooledSession session)
    {
        var closeNow = false;
        lock (_lock)
        {
            var slot = _slots.FirstOrDefault(s => ReferenceEquals(s.Session, session));
            if (slot is null) return;
            if (!session.IsAlive || _disposed) { _slots.Remove(slot); closeNow = true; }
            else { slot.InUse = false; slot.IdleSince = _time.GetUtcNow(); }
        }
        if (closeNow) CloseInBackground([session]);
    }

    /// <summary>The session is broken: it leaves the pool and is closed.</summary>
    public void Discard(IPooledSession session)
    {
        lock (_lock) _slots.RemoveAll(s => ReferenceEquals(s.Session, session));
        CloseInBackground([session]);
    }

    /// <summary>Closes the idle sessions that were not used for <see cref="IdleLimit"/> (and dead ones). Runs by itself every 15 seconds and before every look-up.</summary>
    public void Sweep()
    {
        List<IPooledSession> close = [];
        lock (_lock) Expire(close);
        CloseInBackground(close);
    }

    private void Unreserve(Guid user)
    {
        var n = _pending.GetValueOrDefault(user) - 1;
        if (n > 0) _pending[user] = n; else _pending.Remove(user);
    }

    private void Expire(List<IPooledSession> close)
    {
        var now = _time.GetUtcNow();
        foreach (var s in _slots.Where(s => !s.InUse && (now - s.IdleSince >= IdleLimit || !s.Session.IsAlive)).ToList())
        {
            _slots.Remove(s);
            close.Add(s.Session);
        }
    }

    private static void CloseInBackground(IEnumerable<IPooledSession> sessions)
    {
        var list = sessions.ToList();
        if (list.Count == 0) return;
        _ = Task.Run(async () =>
        {
            foreach (var s in list)
            {
                try { await s.DisposeAsync(); } catch { /* a session that cannot be closed is gone anyway */ }
            }
        });
    }

    public void Dispose()
    {
        List<IPooledSession> close;
        lock (_lock)
        {
            _disposed = true;
            close = _slots.Where(s => !s.InUse).Select(s => s.Session).ToList();
            _slots.RemoveAll(s => !s.InUse);
        }
        _timer.Dispose();
        CloseInBackground(close);
    }
}
