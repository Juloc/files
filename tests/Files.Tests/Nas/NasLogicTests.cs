using Base.Accounts;
using Files.Explorer;
using Files.Nas;
using Files.Tests.Explorer;

namespace Files.Tests.Nas;

/// <summary>The rules around the NAS app (decision 71) without a database: which machine is the NAS (cached 60 s, never a call per row, nothing without a connection), the connection and its rights, and what the status door says in each state. Made up (SEC-06).</summary>
public sealed class NasLogicTests
{
    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private static readonly Guid Person = Guid.Parse("00000000-0000-4000-8000-000000000001");

    private static (NasPlaces Places, FakeNas Nas, FakeFileConnections Connections, Clock Time, ConnectionMeta Box) Make()
    {
        var nas = new FakeNas();
        var connections = new FakeFileConnections();
        var time = new Clock();
        var box = connections.Add(Person, FakeNas.Address, 22, "", null, "Family NAS");
        connections.Add(Person, "192.0.2.50", 22, "", null, "Laptop");
        return (new NasPlaces(nas, nas, connections, time), nas, connections, time, box);
    }

    private static IReadOnlyList<FilePlace> Places(FakeFileConnections c) => [new(FilePlaces.MineId, "My files"), .. c.ListAsync(Person, default).Result.Select(m => new FilePlace(m.PlaceId, m.Name))];

    [Fact]
    public async Task The_machine_at_the_NAS_address_is_marked_and_no_other()
    {
        var (places, _, connections, _, box) = Make();
        var marked = await places.MarkAsync(Person, Places(connections), default);
        Assert.Equal([box.PlaceId], marked.Where(p => p.Nas).Select(p => p.Id));
    }

    [Fact]
    public async Task The_status_for_the_flag_is_asked_once_in_sixty_seconds_however_many_lists_and_rows()
    {
        var (places, nas, connections, time, _) = Make();
        for (var i = 0; i < 5; i++) await places.MarkAsync(Person, Places(connections), default);
        Assert.Equal(1, nas.Calls.Count(c => c == "status"));
        time.Advance(TimeSpan.FromSeconds(61));
        await places.MarkAsync(Person, Places(connections), default);
        Assert.Equal(2, nas.Calls.Count(c => c == "status"));
        Assert.Equal(0, nas.LeaseCalls);
    }

    [Fact]
    public async Task Without_a_connection_nothing_is_marked_and_the_answer_is_kept_too()
    {
        var (places, nas, connections, _, _) = Make();
        nas.Connected = false;
        var list = Places(connections);
        for (var i = 0; i < 3; i++) Assert.Equal(list, await places.MarkAsync(Person, list, default));
        Assert.DoesNotContain("status", nas.Calls);
        Assert.Equal(1, nas.Calls.Count(c => c.StartsWith("open")));
    }

    [Fact]
    public async Task Only_the_own_folders_ask_nothing_at_all()
    {
        var (places, nas, _, _, _) = Make();
        await places.MarkAsync(Person, [new(FilePlaces.MineId, "My files"), new(FilePlaces.SharedId, "Shared")], default);
        Assert.Empty(nas.Calls);
    }

    [Fact]
    public async Task Another_persons_machine_at_the_NAS_address_is_not_a_place_of_this_person()
    {
        var (places, _, connections, _, _) = Make();
        var other = connections.Add(Guid.NewGuid(), FakeNas.Address, 22, "", null, "Theirs");
        var fresh = await places.FreshAsync(Person, new FilePlace(other.PlaceId, "Theirs"), default);
        Assert.Equal("files." + NasCodes.NotPlace, fresh.Error!.Code);
    }

    [Fact]
    public async Task The_fresh_status_is_asked_every_time_and_only_for_the_NAS_place()
    {
        var (places, nas, connections, _, box) = Make();
        Assert.True((await places.FreshAsync(Person, new FilePlace(box.PlaceId, box.Name), default)).Ok);
        Assert.True((await places.FreshAsync(Person, new FilePlace(box.PlaceId, box.Name), default)).Ok);
        Assert.Equal(2, nas.Calls.Count(c => c == "status"));
        var laptop = (await connections.ListAsync(Person, default)).First(m => m.Name == "Laptop");
        Assert.Equal("files." + NasCodes.NotPlace, (await places.FreshAsync(Person, new FilePlace(laptop.PlaceId, "Laptop"), default)).Error!.Code);
        Assert.Equal(0, nas.LeaseCalls);
    }

    [Fact]
    public void The_connection_gives_the_key_only_with_the_right_and_the_person_only_when_known()
    {
        var connection = new AppConnection("https://nas-app.example.com", "https://nas-app.example.com", "made-up-key", [NasScopes.Status]);
        Assert.Equal("files.nas_not_connected", NasLink.From("p", null, NasScopes.Status).Error!.Code);
        Assert.Equal("files.nas_no_right", NasLink.From("p", connection, NasScopes.Wake).Error!.Code);
        Assert.Equal(new NasAccess("https://nas-app.example.com", "made-up-key", "p"), NasLink.From("p", connection, NasScopes.Status).Value);
        Assert.Null(NasLink.From(" ", connection, NasScopes.Status).Value!.Person);
    }

    [Theory]
    [InlineData(NasState.Awake, false, 0, "ready", null, "ready")]
    [InlineData(NasState.SleepingSoon, true, 10, "ready", null, "ready")]
    [InlineData(NasState.Waking, true, 30, "waking", null, "starting")]
    [InlineData(NasState.Asleep, true, 5, "waking", null, "sent")]
    [InlineData(NasState.Unknown, true, 5, "waking", null, "sent")]
    [InlineData(NasState.Asleep, true, 481, "error", "nas_not_ready", "sent")]
    [InlineData(NasState.Asleep, false, 0, "error", "nas_lease_lost", "sent")]
    public void The_state_of_the_NAS_is_mapped_for_the_status_door(NasState state, bool started, int elapsed, string door, string? error, string step)
    {
        var view = new WakeView("p", "Box", state, 120, started, elapsed);
        Assert.Equal((door, error, step), (view.DoorState.State, view.DoorState.Error, view.Step));
    }
}
