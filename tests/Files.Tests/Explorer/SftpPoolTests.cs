using Files.Explorer;

namespace Files.Tests.Explorer;

/// <summary>The pool of sessions (decision 7): at most four per person, 60 seconds idle, a returned session is reused by the same person for the same connection only. No network: the sessions are stand-ins.</summary>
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

    private static Session Open(SessionPool pool, Guid user, string key)
    {
        pool.Reserve(user);
        var s = new Session();
        pool.Add(user, key, s);
        return s;
    }

    private static async Task Eventually(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }

    [Fact]
    public void A_fifth_session_of_one_person_is_refused_and_another_person_is_not_affected()
    {
        using var pool = new SessionPool(new Clock());
        var alice = Guid.NewGuid();
        for (var i = 0; i < SessionPool.MaxPerPerson; i++) Open(pool, alice, "c" + i);
        var e = Assert.Throws<PlaceProblem>(() => pool.Reserve(alice));
        Assert.Equal("too_many_sessions", e.Code);
        Assert.Equal(4, pool.Count(alice));
        pool.Reserve(Guid.NewGuid());   // a second person has their own four
    }

    [Fact]
    public void A_reservation_that_is_given_up_makes_room_again()
    {
        using var pool = new SessionPool(new Clock());
        var u = Guid.NewGuid();
        for (var i = 0; i < 3; i++) Open(pool, u, "c" + i);
        pool.Reserve(u);
        Assert.Throws<PlaceProblem>(() => pool.Reserve(u));
        pool.Cancel(u);
        pool.Reserve(u);
        Assert.Equal(4, pool.Count(u));
    }

    [Fact]
    public void A_returned_session_goes_back_to_the_same_person_and_connection_only()
    {
        using var pool = new SessionPool(new Clock());
        var alice = Guid.NewGuid();
        var s = Open(pool, alice, "c1");
        Assert.Null(pool.Take(alice, "c1"));            // in use: not given twice
        pool.Return(s);
        Assert.Null(pool.Take(Guid.NewGuid(), "c1"));    // another person never gets it
        Assert.Null(pool.Take(alice, "c2"));             // another connection neither
        Assert.Same(s, pool.Take(alice, "c1"));
        Assert.Null(pool.Take(alice, "c1"));
    }

    [Fact]
    public async Task At_the_limit_the_oldest_idle_session_makes_room()
    {
        var clock = new Clock();
        using var pool = new SessionPool(clock);
        var u = Guid.NewGuid();
        var sessions = Enumerable.Range(0, 4).Select(i => Open(pool, u, "c" + i)).ToList();
        foreach (var s in sessions) { pool.Return(s); clock.Now += TimeSpan.FromSeconds(1); }
        pool.Reserve(u);
        await Eventually(() => sessions[0].Disposed == 1);
        Assert.All(sessions.Skip(1), s => Assert.Equal(0, s.Disposed));
        Assert.Equal(4, pool.Count(u));
    }

    [Fact]
    public async Task An_idle_session_is_closed_after_60_seconds()
    {
        var clock = new Clock();
        using var pool = new SessionPool(clock);
        var u = Guid.NewGuid();
        var s = Open(pool, u, "c1");
        pool.Return(s);
        clock.Now += SessionPool.IdleLimit - TimeSpan.FromSeconds(1);
        pool.Sweep();
        Assert.Equal(0, s.Disposed);
        clock.Now += TimeSpan.FromSeconds(1);
        Assert.Null(pool.Take(u, "c1"));                 // the look-up itself sweeps too
        await Eventually(() => s.Disposed == 1);
        Assert.Equal(0, pool.Count(u));
    }

    [Fact]
    public async Task A_session_in_use_is_never_closed_for_idleness()
    {
        var clock = new Clock();
        using var pool = new SessionPool(clock);
        var u = Guid.NewGuid();
        var s = Open(pool, u, "c1");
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
        var s = Open(pool, u, "c1");
        s.IsAlive = false;
        pool.Return(s);
        Assert.Null(pool.Take(u, "c1"));
        await Eventually(() => s.Disposed == 1);
        Assert.Equal(0, pool.Count(u));
    }

    [Fact]
    public async Task A_broken_session_that_is_discarded_is_closed_and_makes_room()
    {
        using var pool = new SessionPool(new Clock());
        var u = Guid.NewGuid();
        var sessions = Enumerable.Range(0, 4).Select(i => Open(pool, u, "c" + i)).ToList();
        pool.Discard(sessions[2]);
        await Eventually(() => sessions[2].Disposed == 1);
        pool.Reserve(u);
    }

    [Fact]
    public async Task Disposing_the_pool_closes_the_idle_sessions()
    {
        var pool = new SessionPool(new Clock());
        var u = Guid.NewGuid();
        var idle = Open(pool, u, "c1");
        pool.Return(idle);
        var busy = Open(pool, u, "c2");
        pool.Dispose();
        await Eventually(() => idle.Disposed == 1);
        pool.Return(busy);                                // the one that was in use closes when it comes back
        await Eventually(() => busy.Disposed == 1);
        Assert.Throws<PlaceProblem>(() => pool.Reserve(u));
    }
}
