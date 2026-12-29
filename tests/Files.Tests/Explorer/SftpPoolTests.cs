using Files.Explorer;

namespace Files.Tests.Explorer;

/// <summary>The pool of connections (decisions 7 and 68 g): ONE connection per person, place and logon that overlapping requests take in turn, at most four per person and machine, 60 seconds idle after the last lease, a connection is reused by the same person for the same key only. No network: the sessions are stand-ins.</summary>
public class SftpPoolTests
{
    private sealed class Session : IPooledSession
    {
        private int _disposed;
        public bool IsAlive { get; set; } = true;
        public int Disposed => Volatile.Read(ref _disposed);
        public ValueTask DisposeAsync() { Interlocked.Increment(ref _disposed); return ValueTask.CompletedTask; }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private const string M = "machine-1";

    private static async Task<Session> Open(SessionPool pool, Guid user, string key, string machine = M)
    {
        var t = await pool.AcquireAsync(user, machine, key, default);
        Assert.Null(t.Session);
        var s = new Session();
        pool.Add(t, s);
        return s;
    }

    private static async Task Eventually(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }

    [Fact]
    public async Task A_fifth_logon_of_one_machine_is_refused_and_another_machine_and_person_are_not_affected()
    {
        using var pool = new SessionPool(new Clock());
        var alice = Guid.NewGuid();
        for (var i = 0; i < SessionPool.MaxPerPerson; i++) await Open(pool, alice, "c" + i);
        var e = await Assert.ThrowsAsync<PlaceProblem>(() => pool.AcquireAsync(alice, M, "c-new", default));
        Assert.Equal("too_many_sessions", e.Code);
        Assert.Equal(4, pool.Count(alice, M));
        await Open(pool, alice, "other-machine", "machine-2");     // the limit is per machine
        await Open(pool, Guid.NewGuid(), "c-new");                  // a second person has their own four
    }

    [Fact]
    public async Task Overlapping_requests_for_one_key_take_the_one_connection_in_turn_and_none_fails()
    {
        using var pool = new SessionPool(new Clock());
        var u = Guid.NewGuid();
        var first = await Open(pool, u, "k");
        // ten more requests (more than the four of the limit) arrive while the first holds the connection
        var waiting = Enumerable.Range(0, 10).Select(_ => pool.AcquireAsync(u, M, "k", default)).ToList();
        await Task.Delay(50);
        Assert.All(waiting, w => Assert.False(w.IsCompleted));
        Assert.Equal(1, pool.Count(u));                              // still one connection: nobody made a second
        var seen = 0;
        pool.Return(first);
        foreach (var w in waiting)
        {
            var t = await w.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Same(first, t.Session);                           // the same connection, never a new logon
            seen++;
            pool.Return(first);
        }
        Assert.Equal(10, seen);
        Assert.Equal(0, first.Disposed);
    }

    [Fact]
    public async Task A_request_that_waits_too_long_answers_too_many_sessions_and_a_cancelled_one_leaves_the_queue()
    {
        using var pool = new SessionPool(new Clock(), TimeSpan.FromMilliseconds(100));
        var u = Guid.NewGuid();
        var held = await Open(pool, u, "k");
        var e = await Assert.ThrowsAsync<PlaceProblem>(() => pool.AcquireAsync(u, M, "k", default));
        Assert.Equal("too_many_sessions", e.Code);
        using var cts = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pool.AcquireAsync(u, M, "k", cts.Token, TimeSpan.FromMinutes(1)));      // its own wait is far away: only the cancel can end it, however busy the machine is
        pool.Return(held);
        var again = await pool.AcquireAsync(u, M, "k", default);    // neither waiter keeps the connection
        Assert.Same(held, again.Session);
    }

    [Fact]
    public async Task A_free_connection_is_taken_in_the_order_of_the_keys_and_never_one_in_use_or_of_another_person()
    {
        var clock = new Clock();
        using var pool = new SessionPool(clock);
        var u = Guid.NewGuid();
        var first = await Open(pool, u, "k");
        Assert.Null(pool.TryFree(u, ["k", "k|2"]));                 // the first is in use, the second is not there: nobody waits and nothing is made
        Assert.True(pool.Has(u, "k"));
        Assert.False(pool.Has(u, "k|2"));
        var second = await Open(pool, u, "k|2");
        pool.Return(second);
        Assert.Null(pool.TryFree(Guid.NewGuid(), ["k", "k|2"]));
        Assert.Same(second, pool.TryFree(u, ["k", "k|2"])!.Session);
        Assert.Null(pool.TryFree(u, ["k", "k|2"]));
        pool.Return(second);
        pool.Return(first);
        Assert.Same(first, pool.TryFree(u, ["k", "k|2"])!.Session);
        Assert.Equal(2, pool.Count(u, M));
        pool.Return(first);
        clock.Now += SessionPool.IdleLimit + TimeSpan.FromSeconds(1);
        Assert.Null(pool.TryFree(u, ["k", "k|2"]));                 // both were idle too long: closed, never handed out again
        Assert.Equal(0, pool.Count(u, M));
    }

    [Fact]
    public async Task The_connection_goes_idle_when_the_last_lease_is_given_back_and_closes_60_seconds_later()
    {
        var clock = new Clock();
        using var pool = new SessionPool(clock);
        var u = Guid.NewGuid();
        var s = await Open(pool, u, "k");
        var waiter = pool.AcquireAsync(u, M, "k", default);
        clock.Now += TimeSpan.FromMinutes(5);                       // in use and waited for: never idle
        pool.Sweep();
        await Task.Delay(30);
        Assert.Equal(0, s.Disposed);
        pool.Return(s);                                             // the waiter gets it: still not idle
        var turn = await waiter;
        Assert.Same(s, turn.Session);
        clock.Now += TimeSpan.FromMinutes(5);
        pool.Sweep();
        await Task.Delay(30);
        Assert.Equal(0, s.Disposed);
        pool.Return(s);                                             // the last lease: idle from now on
        clock.Now += SessionPool.IdleLimit - TimeSpan.FromSeconds(1);
        pool.Sweep();
        Assert.Equal(0, s.Disposed);
        clock.Now += TimeSpan.FromSeconds(1);
        pool.Sweep();
        await Eventually(() => s.Disposed == 1);
        Assert.Equal(0, pool.Count(u));
    }

    [Fact]
    public async Task A_failed_connect_gives_the_turn_to_the_next_request_and_leaves_no_slot()
    {
        using var pool = new SessionPool(new Clock());
        var u = Guid.NewGuid();
        var first = await pool.AcquireAsync(u, M, "k", default);
        var next = pool.AcquireAsync(u, M, "k", default);
        pool.Cancel(first);
        var second = await next;
        Assert.Null(second.Session);                                // nothing was made: it connects itself
        pool.Cancel(second);
        Assert.Equal(0, pool.Count(u));
    }

    [Fact]
    public async Task A_fresh_connection_replaces_the_idle_one_of_its_key_and_the_old_one_is_closed()
    {
        using var pool = new SessionPool(new Clock());
        var u = Guid.NewGuid();
        var old = await Open(pool, u, "k");
        pool.Return(old);
        var t = await pool.AcquireAsync(u, M, "k", default);
        Assert.Same(old, t.Session);
        var fresh = new Session();
        pool.Add(t, fresh);
        await Eventually(() => old.Disposed == 1);
        pool.Return(fresh);
        Assert.Same(fresh, (await pool.AcquireAsync(u, M, "k", default)).Session);
        Assert.Equal(1, pool.Count(u));
    }

    [Fact]
    public async Task A_failed_fresh_logon_keeps_the_idle_connection()
    {
        using var pool = new SessionPool(new Clock());
        var u = Guid.NewGuid();
        var old = await Open(pool, u, "k");
        pool.Return(old);
        var t = await pool.AcquireAsync(u, M, "k", default);
        pool.Cancel(t);
        Assert.Equal(0, old.Disposed);
        Assert.Same(old, (await pool.AcquireAsync(u, M, "k", default)).Session);
    }

    [Fact]
    public async Task A_returned_session_goes_back_to_the_same_person_and_connection_only()
    {
        using var pool = new SessionPool(new Clock());
        var alice = Guid.NewGuid();
        var s = await Open(pool, alice, "c1");
        pool.Return(s);
        var other = await pool.AcquireAsync(Guid.NewGuid(), M, "c1", default);    // another person never gets it
        Assert.Null(other.Session);
        var otherKey = await pool.AcquireAsync(alice, M, "c2", default);          // another connection neither
        Assert.Null(otherKey.Session);
        Assert.Same(s, (await pool.AcquireAsync(alice, M, "c1", default)).Session);
    }

    [Fact]
    public async Task At_the_limit_the_oldest_idle_connection_of_the_machine_makes_room()
    {
        var clock = new Clock();
        using var pool = new SessionPool(clock);
        var u = Guid.NewGuid();
        var sessions = new List<Session>();
        for (var i = 0; i < 4; i++) sessions.Add(await Open(pool, u, "c" + i));
        foreach (var s in sessions) { pool.Return(s); clock.Now += TimeSpan.FromSeconds(1); }
        await pool.AcquireAsync(u, M, "c-new", default);
        await Eventually(() => sessions[0].Disposed == 1);
        Assert.All(sessions.Skip(1), s => Assert.Equal(0, s.Disposed));
        Assert.Equal(4, pool.Count(u));
    }

    [Fact]
    public async Task A_session_in_use_is_never_closed_for_idleness()
    {
        var clock = new Clock();
        using var pool = new SessionPool(clock);
        var u = Guid.NewGuid();
        var s = await Open(pool, u, "c1");
        clock.Now += TimeSpan.FromMinutes(10);
        pool.Sweep();
        await Task.Delay(50);
        Assert.Equal(0, s.Disposed);
        Assert.Equal(1, pool.Count(u));
    }

    [Fact]
    public async Task A_dead_session_is_closed_instead_of_reused()
    {
        using var pool = new SessionPool(new Clock());
        var u = Guid.NewGuid();
        var s = await Open(pool, u, "c1");
        s.IsAlive = false;
        pool.Return(s);
        await Eventually(() => s.Disposed == 1);
        Assert.Null((await pool.AcquireAsync(u, M, "c1", default)).Session);
    }

    [Fact]
    public async Task A_broken_session_that_is_discarded_is_closed_and_the_waiting_request_connects_anew()
    {
        using var pool = new SessionPool(new Clock());
        var u = Guid.NewGuid();
        var s = await Open(pool, u, "c1");
        var waiting = pool.AcquireAsync(u, M, "c1", default);
        pool.Discard(s);
        await Eventually(() => s.Disposed == 1);
        Assert.Null((await waiting).Session);
        Assert.Equal(1, pool.Count(u));
    }

    [Fact]
    public async Task Disposing_the_pool_closes_the_idle_sessions()
    {
        var pool = new SessionPool(new Clock());
        var u = Guid.NewGuid();
        var idle = await Open(pool, u, "c1");
        pool.Return(idle);
        var busy = await Open(pool, u, "c2");
        pool.Dispose();
        await Eventually(() => idle.Disposed == 1);
        pool.Return(busy);                                // the one that was in use closes when it comes back
        await Eventually(() => busy.Disposed == 1);
        await Assert.ThrowsAsync<PlaceProblem>(() => pool.AcquireAsync(u, M, "c3", default));
    }

    [Theory]
    [InlineData(0, 10_000)]
    [InlineData(50, 10_050)]
    [InlineData(-5, 10_000)]
    [InlineData(int.MaxValue, int.MaxValue)]
    public void A_listing_reads_at_most_the_limit_plus_10000_entries_of_any_kind(int limit, int cap)
    {
        var budget = new ListReadBudget(limit);
        Assert.Equal(cap, budget.Cap);
        if (cap > 100_000) return;                         // the counting itself is walked only for small caps
        for (var i = 0; i < cap; i++) Assert.True(budget.Take());
        Assert.False(budget.Take());
        Assert.False(budget.Take());                       // and stays stopped
    }
}
