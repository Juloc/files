namespace Files.Explorer;

/// <summary>A connected session that <see cref="SessionPool"/> keeps for reuse: it says whether it still works, and closes when disposed.</summary>
public interface IPooledSession : IAsyncDisposable
{
    bool IsAlive { get; }
}

/// <summary>
/// The pool of connections per person (decision 7, changed by 68 g). ONE connection serves one person, one place and one logon (the key): requests that overlap QUEUE for it (<see cref="AcquireAsync"/>), one at a time, because SSH.NET states no
/// thread safety for <c>SftpClient</c>; so there is never a second logon while a connection of that key lives, and an overlapping request never needs the typed password again. A request that waits longer than <see cref="WaitLimit"/> answers
/// <c>too_many_sessions</c> (two copies in opposite directions between two places would otherwise wait for each other for ever). At most <see cref="MaxPerPerson"/> connections of one person to ONE machine (place) are open at the same time
/// (other logons of the same place count); the oldest idle one makes room. A connection that nobody holds or waits for goes idle when the last lease is given back and is closed after <see cref="IdleLimit"/>. A connection is only ever given to the
/// person it was made for: the person's id is part of every look-up. Closing happens off the caller's thread. The pool knows nothing of SSH; <see cref="IPooledSession"/> is all it needs, so the rules are tested without a network.
/// </summary>
public sealed class SessionPool : IDisposable
{
    public const int MaxPerPerson = 4;

    public static readonly TimeSpan IdleLimit = TimeSpan.FromSeconds(60);

    /// <summary>How long a request waits for the connection that another request holds.</summary>
    public static readonly TimeSpan DefaultWaitLimit = TimeSpan.FromSeconds(30);

    private sealed class Slot(Guid user, string machine, string key)
    {
        public Guid User { get; } = user;
        public string Machine { get; } = machine;
        public string Key { get; } = key;

        /// <summary>One request at a time holds the connection of this slot (and makes it, when there is none).</summary>
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public IPooledSession? Session { get; set; }

        /// <summary>The holder and everybody who waits for it: the slot is idle (and may expire) only at 0.</summary>
        public int Users { get; set; }

        public bool Removed { get; set; }
        public DateTimeOffset IdleSince { get; set; }
    }

    /// <summary>The right to use one slot: <see cref="Session"/> is its live connection (to use, or to replace when a fresh logon is wanted) or null (the holder makes it: <see cref="Add"/>, or <see cref="Cancel"/> when it fails).</summary>
    public sealed class Ticket
    {
        internal Ticket(object slot, IPooledSession? session) { Slot = slot; Session = session; }
        internal object Slot { get; }
        public IPooledSession? Session { get; }
    }

    private readonly object _lock = new();
    private readonly List<Slot> _slots = [];
    private readonly TimeProvider _time;
    private readonly TimeSpan _waitLimit;
    private readonly ITimer _timer;
    private bool _disposed;

    public SessionPool(TimeProvider? time = null, TimeSpan? waitLimit = null)
    {
        _time = time ?? TimeProvider.System;
        _waitLimit = waitLimit ?? DefaultWaitLimit;
        _timer = _time.CreateTimer(_ => Sweep(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
    }

    /// <summary>Connections of this person that are open now: idle, in use and being made.</summary>
    public int Count(Guid user)
    {
        lock (_lock) return _slots.Count(s => s.User == user);
    }

    /// <summary>Connections of this person to one machine (place).</summary>
    public int Count(Guid user, string machine)
    {
        lock (_lock) return _slots.Count(s => s.User == user && s.Machine == machine);
    }

    /// <summary>
    /// The turn at the connection of this person for this key. Waits while another request holds it. The ticket says whether a live connection is there (use it) or none (make it). A new key of a machine at its limit makes the oldest idle connection of that
    /// machine close; when all are in use: <c>too_many_sessions</c>, as after <see cref="WaitLimit"/> of waiting.
    /// </summary>
    public async Task<Ticket> AcquireAsync(Guid user, string machine, string key, CancellationToken ct, TimeSpan? wait = null)
    {
        while (true)
        {
            List<IPooledSession> close = [];
            Slot slot;
            try
            {
                lock (_lock)
                {
                    if (_disposed) throw new PlaceProblem("unreachable", "The place is not available.");
                    Expire(close);
                    var found = _slots.FirstOrDefault(s => s.User == user && s.Key == key);
                    if (found is null)
                    {
                        if (_slots.Count(s => s.User == user && s.Machine == machine) >= MaxPerPerson)
                        {
                            var oldest = _slots.Where(s => s.User == user && s.Machine == machine && s.Users == 0).OrderBy(s => s.IdleSince).FirstOrDefault();
                            if (oldest is null) throw new PlaceProblem("too_many_sessions", "Too many places are open at the same time.");
                            Remove(oldest, close);
                        }
                        found = new Slot(user, machine, key);
                        _slots.Add(found);
                    }
                    found.Users++;
                    slot = found;
                }
            }
            finally { CloseInBackground(close); }

            bool got;
            try { got = await slot.Gate.WaitAsync(wait ?? _waitLimit, ct); }
            catch { Leave(slot, holder: false); throw; }
            if (!got)
            {
                Leave(slot, holder: false);
                throw new PlaceProblem("too_many_sessions", "The connection to the place is busy.");
            }

            lock (_lock)
            {
                if (!slot.Removed)
                {
                    List<IPooledSession> dead = [];
                    if (slot.Session is { IsAlive: false } d) { slot.Session = null; dead.Add(d); }
                    var ticket = new Ticket(slot, slot.Session);
                    CloseInBackground(dead);
                    return ticket;
                }
                // the connection broke while this request waited: its slot is gone, start again with a new one
                slot.Users--;
            }
            slot.Gate.Release();
        }
    }

    /// <summary>The turn at a live connection of one of these keys that nobody uses at this moment, the first in this order; null when there is none (nothing is made and nobody waits).</summary>
    public Ticket? TryFree(Guid user, IReadOnlyList<string> keys)
    {
        List<IPooledSession> close = [];
        try
        {
            lock (_lock)
            {
                Expire(close);          // a connection that was idle too long is closed, never handed out again
                foreach (var key in keys)
                    if (_slots.FirstOrDefault(s => s.User == user && s.Key == key) is { Users: 0, Session.IsAlive: true } slot && slot.Gate.Wait(0)) { slot.Users++; return new Ticket(slot, slot.Session); }
            }
            return null;
        }
        finally { CloseInBackground(close); }
    }

    /// <summary>Whether a connection of this key is open or being made.</summary>
    public bool Has(Guid user, string key)
    {
        lock (_lock) return _slots.Any(s => s.User == user && s.Key == key);
    }

    /// <summary>The connection is made (or made fresh): it is held by the caller until <see cref="Return"/> or <see cref="Discard"/>. A connection that was there is closed.</summary>
    public void Add(Ticket ticket, IPooledSession session)
    {
        var slot = (Slot)ticket.Slot;
        IPooledSession? old = null;
        var closeNow = false;
        lock (_lock)
        {
            if (_disposed || slot.Removed) closeNow = true;
            else { old = slot.Session; slot.Session = session; }
        }
        if (closeNow) CloseInBackground([session]);
        else if (old is not null && !ReferenceEquals(old, session)) CloseInBackground([old]);
    }

    /// <summary>The caller made no connection (it failed): the turn goes to the next request; a connection that was there stays.</summary>
    public void Cancel(Ticket ticket) => Leave((Slot)ticket.Slot, holder: true);

    /// <summary>The caller is done with the connection: it goes idle when nobody waits for it, or to the next request (closed when it died).</summary>
    public void Return(IPooledSession session)
    {
        Slot? slot;
        var close = new List<IPooledSession>();
        lock (_lock)
        {
            slot = _slots.FirstOrDefault(s => ReferenceEquals(s.Session, session));
            if (slot is null) return;
            if (!session.IsAlive || _disposed) { slot.Users--; Remove(slot, close); }
            else { slot.Users--; slot.IdleSince = _time.GetUtcNow(); }
        }
        CloseInBackground(close);
        slot.Gate.Release();
    }

    /// <summary>The connection is broken: it leaves the pool and is closed; requests that wait for it start again.</summary>
    public void Discard(IPooledSession session)
    {
        Slot? slot;
        var close = new List<IPooledSession>();
        lock (_lock)
        {
            slot = _slots.FirstOrDefault(s => ReferenceEquals(s.Session, session));
            if (slot is null) { close.Add(session); }
            else { slot.Users--; Remove(slot, close); }
        }
        CloseInBackground(close);
        slot?.Gate.Release();
    }

    /// <summary>Closes the idle connections that were not used for <see cref="IdleLimit"/> (and dead ones). Runs by itself every 15 seconds and before every look-up.</summary>
    public void Sweep()
    {
        List<IPooledSession> close = [];
        lock (_lock) Expire(close);
        CloseInBackground(close);
    }

    /// <summary>A request leaves its slot without a connection to give back (it failed or gave up waiting).</summary>
    private void Leave(Slot slot, bool holder)
    {
        lock (_lock)
        {
            slot.Users--;
            if (slot.Users == 0 && !slot.Removed)
            {
                if (slot.Session is null) { slot.Removed = true; _slots.Remove(slot); }
                else slot.IdleSince = _time.GetUtcNow();
            }
        }
        if (holder) slot.Gate.Release();
    }

    private void Remove(Slot slot, List<IPooledSession> close)
    {
        slot.Removed = true;
        _slots.Remove(slot);
        if (slot.Session is not null) close.Add(slot.Session);
    }

    private void Expire(List<IPooledSession> close)
    {
        var now = _time.GetUtcNow();
        foreach (var s in _slots.Where(s => s.Users == 0 && (s.Session is null || now - s.IdleSince >= IdleLimit || !s.Session.IsAlive)).ToList()) Remove(s, close);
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
        List<IPooledSession> close = [];
        lock (_lock)
        {
            _disposed = true;
            foreach (var s in _slots.Where(s => s.Users == 0).ToList()) Remove(s, close);
        }
        _timer.Dispose();
        CloseInBackground(close);
    }
}
