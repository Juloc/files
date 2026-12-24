using System.Net;
using System.Text.Json;
using Base.Core;
using Base.Data;
using Base.Service;
using Files.Connections;
using Files.Explorer;
using Files.Julos;
using Files.Tests.Explorer;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Connections;

/// <summary>
/// The machines a person adds without JulOS and the mode that decides it (decision 69): added only without JulOS, only with the proof, only the own ones removed, nothing secret in the answers, and the doors over the same services. Everything is made up (SEC-06).
/// </summary>
public sealed class MachineTests
{
    private const string Pw = "made-up-password-5521";

    private sealed class Env : IAsyncDisposable
    {
        public required AppKit Kit { get; init; }
        public required FakeJulos Julos { get; init; }
        public Guid Alice { get; set; }
        public string AliceToken { get; set; } = "";
        public Guid Bob { get; set; }
        public string BobToken { get; set; } = "";

        public async ValueTask DisposeAsync() => await Kit.DisposeAsync();

        public async Task<Result<TOut>> RunAs<TIn, TOut>(Guid person, string token, Service<TIn, TOut> service, TIn input)
        {
            await using var scope = Kit.App.Services.CreateAsyncScope();
            var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
            rs.Enter();
            rs.SetClient(new ClientInfo("192.0.2.7", "test", "192.0.2.7"));
            await rs.ResolveCallerAsync(token, CancellationToken.None);
            return await rs.Run(service, input, CancellationToken.None);
        }

        public T Svc<T>() where T : class => Kit.App.Services.GetServices<IService>().OfType<T>().Single();

        public Task<Result<ConnectionView>> Add(string? address, string? name) => RunAs(Alice, AliceToken, Svc<AddMachine>(), new MachineInput(address, name));

        /// <summary>Removes a machine as the page does (decision 72): a critical step, so the form of the question is posted with its purpose; without <paramref name="press"/> the answer is "Really?" and nothing changes. True when the machine was removed (the page led on to the start).</summary>
        public async Task<bool> Remove(string token, string id, bool press = true)
        {
            var (status, body, _) = await PressForm.PostAsync(Kit.Client, token, "/files/machines/remove?id=" + Uri.EscapeDataString(id), press ? RemoveMachine.Purpose : null);
            if (!press) Assert.True(PressForm.IsReally(status, body), "no question: " + status);
            return status == HttpStatusCode.SeeOther;
        }

        public Task<long> Count(string sql, params object[] args) => Kit.Data.ScalarAsync<long>(sql, CancellationToken.None, args);
    }

    private static async Task<Env> StartAsync(bool julos)
    {
        var fake = new FakeJulos();
        var kit = await AppKit.StartAsync(background: false, services: s =>
        {
            s.AddSingleton<IJulosDoors>(fake);
            s.AddSingleton<IJulosLink>(fake);
        });
        var env = new Env { Kit = kit, Julos = fake };
        (env.Alice, env.AliceToken) = await kit.AddPersonAsync("Alice Example", "member");
        (env.Bob, env.BobToken) = await kit.AddPersonAsync("Bob Example", "member");
        if (!julos) { fake.NotConnected.Add(env.Alice); fake.NotConnected.Add(env.Bob); }
        return env;
    }

    [Theory]
    [InlineData("nas.example.com", "nas.example.com", 22)]
    [InlineData("nas.example.com:2222", "nas.example.com", 2222)]
    [InlineData("192.0.2.20:2201", "192.0.2.20", 2201)]
    [InlineData("2001:db8::1", "2001:db8::1", 22)]
    [InlineData("[2001:db8::1]", "2001:db8::1", 22)]
    [InlineData("[2001:db8::1]:2222", "2001:db8::1", 2222)]
    public void A_port_typed_after_the_address_is_used_and_none_means_22(string typed, string host, int port)
    {
        var (error, address, _, parsed) = new MachineInput(typed, "NAS").Parse();
        Assert.Null(error);
        Assert.Equal((host, port), (address, parsed));
    }

    [Theory]
    [InlineData("nas.example.com:0")]
    [InlineData("nas.example.com:65536")]
    [InlineData("nas.example.com:ssh")]
    [InlineData("nas.example.com:")]
    [InlineData("[2001:db8::1]:x")]
    public void A_port_that_is_not_one_refuses_the_address_instead_of_opening_port_22(string typed) =>
        Assert.NotNull(new MachineInput(typed, "NAS").Parse().Error);

    [Fact]
    public async Task Without_JulOS_a_machine_is_added_by_address_and_name_with_port_22_and_no_login()
    {
        await using var env = await StartAsync(julos: false);
        var made = await env.Add(" nas.example.com ", " Family NAS ");
        Assert.True(made.Ok, made.Error?.Code);
        Assert.Equal(("Family NAS", "nas.example.com", 22, "", "password", null), (made.Value.Name, made.Value.Address, made.Value.Port, made.Value.Login, made.Value.AuthKind, made.Value.HostId));
        var place = Assert.Single(await env.Kit.App.Services.GetRequiredService<IHostFiles>().PlacesAsync(env.Alice, CancellationToken.None));
        Assert.Equal((made.Value.Id.ToString("D"), "nas.example.com"), (place.Id, place.Sub));
        Assert.Equal("files.sub_own", FilePlaces.SubKey(place));
        Assert.Empty(await env.Kit.App.Services.GetRequiredService<IHostFiles>().PlacesAsync(env.Bob, CancellationToken.None));
        Assert.Empty(env.Julos.Vault);
        // the history names the machine and never its address
        Assert.Equal(1, await env.Count("select count(*) from files_audit where action = 'conn_add' and result = 'ok' and user_id = $1", env.Alice));
        Assert.DoesNotContain("nas.example.com", await env.Kit.Data.ScalarAsync<string>("select coalesce(string_agg(row_to_json(a)::text, ' '), '') from files_audit a", CancellationToken.None) ?? "");
        // the first opening asks for the user name and the password
        var opened = await Assert.ThrowsAsync<PlaceProblem>(() => env.Kit.App.Services.GetRequiredService<IHostFiles>().OpenAsync(env.Alice, place.Id, null, null, CancellationToken.None));
        Assert.Equal("login_required", opened.Code);
    }

    [Fact]
    public async Task With_JulOS_a_machine_without_an_agent_is_added_beside_its_machines()
    {
        await using var env = await StartAsync(julos: true);
        var made = await env.Add("nas.example.com", "NAS");
        Assert.True(made.Ok, made.Error?.Code);
        Assert.Null(made.Value.HostId);
        Assert.Contains(await env.Kit.App.Services.GetRequiredService<IHostFiles>().PlacesAsync(env.Alice, CancellationToken.None), p => p.Id == made.Value.Id.ToString("D"));
        Assert.DoesNotContain(await env.Kit.App.Services.GetRequiredService<IHostFiles>().PlacesAsync(env.Bob, CancellationToken.None), p => p.Id == made.Value.Id.ToString("D"));
        Assert.Empty(env.Julos.Vault);
    }

    [Fact]
    public async Task Adding_a_machine_needs_valid_fields_and_has_a_limit()
    {
        await using var env = await StartAsync(julos: false);
        foreach (var (address, name) in new[] { ("a b", "NAS"), ("-oProxyCommand=x", "NAS"), ("nas/example", "NAS"), ("user@nas", "NAS"), ("", "NAS"), ("nas.example.com", ""), ("nas.example.com", new string('n', 61)), ("nas.example.com", "two\nlines") })
        {
            var bad = await env.Add(address, name);
            Assert.Equal("invalid", bad.Error!.Code);
        }
        Assert.Equal(("required", "required"), ((await env.Add("", "")).Error!.Fields!["address"], (await env.Add("", "")).Error!.Fields!["name"]));
        Assert.True((await env.Add("192.0.2.10", new string('n', 60))).Ok);
        for (var i = 1; i < ConnectionStore.MaxPerPerson; i++) Assert.True((await env.Add("192.0.2." + (i % 200 + 1), "n" + i)).Ok);
        Assert.Equal("files.too_many_items", (await env.Add("192.0.2.9", "one too many")).Error!.Code);
    }

    [Fact]
    public async Task Removing_a_machine_takes_the_row_and_its_sealed_password_and_only_the_own_one()
    {
        await using var env = await StartAsync(julos: false);
        var mine = (await env.Add("nas.example.com", "NAS")).Value;
        Assert.True(await env.Kit.App.Services.GetRequiredService<SealedSecrets>().WriteAsync(env.Alice, mine.Id, Pw, CancellationToken.None));
        var bobs = Guid.NewGuid();
        await ConnectionStore.AddAsync(env.Kit.Data, env.Bob, bobs, "Bobs", null, "192.0.2.4", 22, "", "password", DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.False(await env.Remove(env.BobToken, mine.Id.ToString()));
        Assert.False(await env.Remove(env.AliceToken, bobs.ToString()));
        Assert.False(await env.Remove(env.AliceToken, "nonsense"));
        // without the press of "Really?" nothing is removed, and the question is shown
        Assert.False(await env.Remove(env.AliceToken, mine.Id.ToString(), press: false));
        Assert.Equal(2, await env.Count("select count(*) from files_connections"));
        Assert.True(await env.Remove(env.AliceToken, mine.Id.ToString()));
        Assert.Equal(0, await env.Count("select count(*) from files_connections where user_id = $1", env.Alice));
        Assert.Equal(1, await env.Count("select count(*) from files_connections where user_id = $1", env.Bob));
    }

    [Fact]
    public async Task Read_only_is_set_by_the_person_of_the_machine_and_by_nobody_else()
    {
        await using var env = await StartAsync(julos: false);
        var nas = (await env.Add("nas.example.com", "NAS")).Value;
        var set = env.Svc<SetMachineAccess>();
        async Task<bool> Reads() => await env.Kit.Data.ScalarAsync<bool>("select read_only from files_connections where id = $1", CancellationToken.None, nas.Id);
        Assert.False(await Reads());
        Assert.Equal("files.connection_not_found", (await env.RunAs(env.Bob, env.BobToken, set, new MachineAccessInput(nas.Id.ToString("D"), true))).Error!.Code);
        Assert.Equal("invalid", (await env.RunAs(env.Alice, env.AliceToken, set, new MachineAccessInput("nonsense", true))).Error!.Code);
        Assert.False(await Reads());
        Assert.True((await env.RunAs(env.Alice, env.AliceToken, set, new MachineAccessInput(nas.Id.ToString("D"), true))).Ok);
        Assert.True(await Reads());
        Assert.Equal("files.connection_not_found", (await env.RunAs(env.Bob, env.BobToken, set, new MachineAccessInput(nas.Id.ToString("D"), false))).Error!.Code);
        Assert.True(await Reads());
    }

    [Fact]
    public async Task Removing_the_row_of_a_JulOS_host_takes_its_vault_entry_first_and_the_host_stays_in_the_list()
    {
        await using var env = await StartAsync(julos: true);
        var host = Guid.NewGuid();
        env.Julos.HostsOf(env.Alice).Add(new HostRow(host, "Server", "srv.example.com", "Debian", true));
        var connections = env.Kit.App.Services.GetRequiredService<IFileConnections>();
        var meta = Assert.Single(await connections.ListAsync(env.Alice, CancellationToken.None));
        var row = await connections.SaveLogonAsync(env.Alice, meta, "alice", Pw, null, null, CancellationToken.None);
        Assert.Single(env.Julos.Vault);
        // JulOS cannot be reached: the row stays
        env.Julos.Fail["get"] = DoorFailure.Unavailable;
        Assert.False(await env.Remove(env.AliceToken, "h-" + host.ToString("N")));
        Assert.Equal(1, await env.Count("select count(*) from files_connections"));
        env.Julos.Fail.Clear();
        Assert.True(await env.Remove(env.AliceToken, "h-" + host.ToString("N")));
        Assert.Empty(env.Julos.Vault);
        Assert.Equal(0, await env.Count("select count(*) from files_connections"));
        var again = Assert.Single(await connections.ListAsync(env.Alice, CancellationToken.None));
        Assert.False(again.HasRow);
        Assert.NotEqual(row, again.Id);
    }

    [Fact]
    public async Task Without_the_right_vault_a_JulOS_row_can_be_removed_and_without_JulOS_it_too()
    {
        await using var env = await StartAsync(julos: true);
        var host = Guid.NewGuid();
        env.Julos.HostsOf(env.Alice).Add(new HostRow(host, "Server", "srv.example.com", "Debian", true));
        var connections = env.Kit.App.Services.GetRequiredService<IFileConnections>();
        var meta = Assert.Single(await connections.ListAsync(env.Alice, CancellationToken.None));
        await connections.SaveLogonAsync(env.Alice, meta, "alice", null, null, null, CancellationToken.None);
        env.Julos.Scopes.Remove(JulosScopes.Vault);                  // A2-1
        Assert.True(await env.Remove(env.AliceToken, "h-" + host.ToString("N")));
        Assert.Equal(0, await env.Count("select count(*) from files_connections"));
        // A2-2: JulOS is gone, the row of its host can still be removed by its id
        env.Julos.Scopes.Add(JulosScopes.Vault);
        var again = Assert.Single(await connections.ListAsync(env.Alice, CancellationToken.None));
        var row = await connections.SaveLogonAsync(env.Alice, again, "alice", null, null, null, CancellationToken.None);
        env.Julos.NotConnected.Add(env.Alice);
        Assert.True(await env.Remove(env.AliceToken, row.ToString()));
        Assert.Equal(0, await env.Count("select count(*) from files_connections"));
    }

    [Fact]
    public async Task Rows_of_the_other_mode_do_not_count_toward_the_limit_of_machines()
    {
        await using var env = await StartAsync(julos: false);
        for (var i = 0; i < ConnectionStore.MaxPerPerson; i++)
            Assert.NotNull(await ConnectionStore.AddAsync(env.Kit.Data, env.Alice, Guid.NewGuid(), "h" + i, Guid.NewGuid(), "192.0.2." + (i + 1), 22, "l", "password", DateTimeOffset.UtcNow, CancellationToken.None));
        Assert.True((await env.Add("nas.example.com", "NAS")).Ok);                           // 50 JulOS rows hidden, the own machine is still added
        Assert.Equal(1, await env.Count("select count(*) from files_connections where host_id is null"));
    }

    [Fact]
    public async Task The_mode_door_says_whether_JulOS_decides_and_the_machine_doors_follow_the_services()
    {
        await using var h = await ExplorerHost.StartAsync();           // no JulOS connected: the app's own link finds none
        static JsonElement J(ExplorerHost.R r) => JsonDocument.Parse(r.Body).RootElement;
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.AnonymousGetAsync("/api/files/machines/mode")).Status);
        Assert.False(J(await h.GetAsync("/api/files/machines/mode", h.Admin)).GetProperty("julos").GetBoolean());
        var body = new { address = "nas.example.com", name = "NAS" };
        Assert.Equal(HttpStatusCode.Forbidden, (await h.PostJsonAsync("/api/files/machines", body, withHeader: false)).Status);
        var made = await h.PostJsonAsync("/api/files/machines", body);
        Assert.Equal(HttpStatusCode.OK, made.Status);
        var id = J(made).GetProperty("id").GetString()!;
        Assert.Equal("NAS", J(made).GetProperty("name").GetString());
        // the other person does not see it and cannot remove it
        var removeUrl = "/files/machines/remove?id=" + id;
        Assert.NotEqual(HttpStatusCode.SeeOther, (await PressForm.PostAsync(h.Kit.Client, h.Member, removeUrl, RemoveMachine.Purpose)).Status);
        Assert.Equal(1, await h.Kit.Data.ScalarAsync<long>("select count(*) from files_connections", CancellationToken.None));
        var asked = await PressForm.PostAsync(h.Kit.Client, h.Admin, removeUrl, null);
        Assert.True(PressForm.IsReally(asked.Status, asked.Body));
        Assert.Equal(1, await h.Kit.Data.ScalarAsync<long>("select count(*) from files_connections", CancellationToken.None));
        Assert.Equal(HttpStatusCode.SeeOther, (await PressForm.PostAsync(h.Kit.Client, h.Admin, removeUrl, RemoveMachine.Purpose)).Status);
        Assert.Equal(0, await h.Kit.Data.ScalarAsync<long>("select count(*) from files_connections", CancellationToken.None));
    }
}
