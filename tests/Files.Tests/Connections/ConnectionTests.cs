using System.Text.Json;
using Base.Core;
using Base.Service;
using Files.Connections;
using Files.Julos;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Files.Tests.Connections;

/// <summary>
/// The machine connections of a person (decision 64): metadata in Files, the secret only in the vault of JulOS (here in memory). What protects: a person never sees or changes another's connection, a vault that refuses stores nothing, no secret
/// appears in the rows, the history, the logs or any answer of the lists, a change asks for the proof. Everything is made up (SEC-06): example.com, 192.0.2.x, throwaway secrets.
/// </summary>
public sealed class ConnectionTests
{
    private const string Pw = "made-up-password-7731", KeyText = "-----BEGIN MADE UP KEY-----\nmade-up-key-material-5512\n-----END MADE UP KEY-----";

    private sealed class Env : IAsyncDisposable
    {
        public required AppKit Kit { get; init; }
        public required FakeJulos Julos { get; init; }
        public required CaptureLogs Logs { get; init; }
        public Guid Alice { get; set; }
        public string AliceToken { get; set; } = "";
        public Guid Bob { get; set; }
        public string BobToken { get; set; } = "";

        public async ValueTask DisposeAsync() => await Kit.DisposeAsync();

        /// <summary>Runs a service as the person (the proof is given first unless <paramref name="proof"/> is false).</summary>
        public async Task<Result<TOut>> RunAs<TIn, TOut>(Guid person, string token, Service<TIn, TOut> service, TIn input, bool proof = true)
        {
            if (proof) await Kit.Data.ExecAsync("update sessions set confirmed_at = now() where user_id = $1", CancellationToken.None, person);
            await using var scope = Kit.App.Services.CreateAsyncScope();
            var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
            rs.Enter();
            rs.SetClient(new ClientInfo("192.0.2.7", "test", "192.0.2.7"));
            await rs.ResolveCallerAsync(token, CancellationToken.None);
            return await rs.Run(service, input, CancellationToken.None);
        }

        public T Svc<T>() where T : class => Kit.App.Services.GetServices<IService>().OfType<T>().Single();

        public Task<Result<ConnectionView>> AddAsync(ConnectionInput input, bool alice = true, bool proof = true) =>
            alice ? RunAs(Alice, AliceToken, Svc<AddConnection>(), input, proof) : RunAs(Bob, BobToken, Svc<AddConnection>(), input, proof);

        public Task<long> CountAsync(string sql, params object[] args) => Kit.Data.ScalarAsync<long>(sql, CancellationToken.None, args);

        public Task<string> TextAsync(string sql) => Kit.Data.ScalarAsync<string>(sql, CancellationToken.None)!;

        public async Task<string> EverythingStoredAsync() =>
            await TextAsync("select coalesce(string_agg(row_to_json(c)::text, ' '), '') from files_connections c") + " " + await TextAsync("select coalesce(string_agg(row_to_json(a)::text, ' '), '') from files_audit a");

        public async Task<IReadOnlyList<ConnectionView>> ListAsync(bool alice = true) =>
            (await (alice ? RunAs(Alice, AliceToken, Svc<ListConnections>(), new None()) : RunAs(Bob, BobToken, Svc<ListConnections>(), new None()))).Value;
    }

    private sealed class CaptureLogs : ILoggerProvider
    {
        public List<string> Lines { get; } = [];

        public ILogger CreateLogger(string categoryName) => new Capture(this);

        public void Dispose() { }

        private sealed class Capture(CaptureLogs owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                owner.Lines.Add(formatter(state, exception) + " " + exception);
        }
    }

    private static async Task<Env> StartAsync()
    {
        var julos = new FakeJulos();
        var logs = new CaptureLogs();
        var kit = await AppKit.StartAsync(background: false, services: s =>
        {
            s.AddSingleton<IJulosDoors>(julos);
            s.AddSingleton<IJulosLink>(julos);
            s.AddSingleton<ILoggerProvider>(logs);
        });
        var env = new Env { Kit = kit, Julos = julos, Logs = logs };
        (env.Alice, env.AliceToken) = await kit.AddPersonAsync("Alice Example", "member");
        (env.Bob, env.BobToken) = await kit.AddPersonAsync("Bob Example", "member");
        return env;
    }

    private static ConnectionInput Input(string name = "Server", string address = "192.0.2.10", string secret = Pw) =>
        new(name, null, address, 22, "alice", "password", secret, null);

    private static string Entry(Guid person, Guid connection) => "files.conn." + connection.ToString("D");

    [Fact]
    public async Task Adding_stores_the_metadata_and_puts_the_secret_into_the_vault_and_nowhere_else()
    {
        await using var env = await StartAsync();
        var made = await env.AddAsync(Input());
        Assert.True(made.Ok, made.Error?.Code);
        var view = made.Value;
        Assert.Equal(("Server", "192.0.2.10", 22, "alice", "password"), (view.Name, view.Address, view.Port, view.Login, view.AuthKind));
        Assert.Null(view.HostKeyFingerprint);
        // the vault holds the secret under files.conn.<id>, for this person only
        var entry = Assert.Single(env.Julos.Vault);
        Assert.Equal((FakeJulos.SubOf(env.Alice), Entry(env.Alice, view.Id)), entry.Key);
        Assert.Equal(1, entry.Value.Version);
        Assert.Equal(Pw, entry.Value.Value["secret"]!.GetValue<string>());
        Assert.Equal("password", entry.Value.Value["kind"]!.GetValue<string>());
        // the rows, the history and the logs hold no secret and no address
        var stored = await env.EverythingStoredAsync();
        Assert.DoesNotContain(Pw, stored);
        Assert.DoesNotContain("made-up-hub-key", stored);
        Assert.DoesNotContain(Pw, string.Join("\n", env.Logs.Lines));
        Assert.DoesNotContain("made-up-hub-key", string.Join("\n", env.Logs.Lines));
        Assert.Equal(2, await env.CountAsync("select count(*) from files_audit where action = 'conn_add' and user_id = $1", env.Alice));    // started, ok
        Assert.Equal(1, await env.CountAsync("select count(*) from files_audit where action = 'conn_add' and result = 'ok'"));
        Assert.DoesNotContain("192.0.2.10", await env.TextAsync("select coalesce(string_agg(row_to_json(a)::text, ' '), '') from files_audit a"));
    }

    [Fact]
    public async Task A_key_connection_keeps_the_key_and_its_passphrase_in_the_vault()
    {
        await using var env = await StartAsync();
        var made = await env.AddAsync(new ConnectionInput("Key box", Guid.NewGuid(), "nas.example.com", 2222, "alice", "key", KeyText, "made-up-phrase-2468"));
        Assert.True(made.Ok, made.Error?.Code);
        Assert.Equal(2222, made.Value.Port);
        var doc = Assert.Single(env.Julos.Vault.Values).Value;
        Assert.Equal(("key", KeyText, "made-up-phrase-2468"), (doc["kind"]!.GetValue<string>(), doc["secret"]!.GetValue<string>(), doc["passphrase"]!.GetValue<string>()));
        var stored = await env.EverythingStoredAsync();
        Assert.DoesNotContain("made-up-key-material-5512", stored);
        Assert.DoesNotContain("made-up-phrase-2468", stored);
    }

    [Theory]
    [InlineData("put", DoorFailure.Unavailable, "files.julos_unreachable")]
    [InlineData("put", DoorFailure.Denied, "files.julos_denied")]
    [InlineData("put", DoorFailure.Full, "files.vault_full")]
    [InlineData("put", DoorFailure.Busy, "files.julos_busy")]
    public async Task Adding_with_a_vault_that_refuses_stores_nothing_and_says_why_with_a_stable_code(string call, DoorFailure failure, string code)
    {
        await using var env = await StartAsync();
        env.Julos.Fail[call] = failure;
        var made = await env.AddAsync(Input());
        Assert.False(made.Ok);
        Assert.Equal(code, made.Error!.Code);
        Assert.Equal(0, await env.CountAsync("select count(*) from files_connections"));
        Assert.Empty(env.Julos.Vault);
        Assert.Equal(1, await env.CountAsync("select count(*) from files_audit where action = 'conn_add' and result = 'failed'"));
    }

    [Fact]
    public async Task Adding_without_JulOS_connected_or_without_the_right_stores_nothing()
    {
        await using var env = await StartAsync();
        env.Julos.NotConnected.Add(env.Alice);
        Assert.Equal("files.julos_not_connected", (await env.AddAsync(Input())).Error!.Code);
        env.Julos.NotConnected.Clear();
        env.Julos.Scopes.Remove(JulosScopes.Vault);
        Assert.Equal("files.julos_no_right", (await env.AddAsync(Input())).Error!.Code);
        Assert.Equal(0, await env.CountAsync("select count(*) from files_connections"));
        Assert.Empty(env.Julos.Vault);
    }

    [Fact]
    public async Task A_wrong_input_costs_neither_a_proof_nor_a_vault_call_and_names_every_wrong_field()
    {
        await using var env = await StartAsync();
        var made = await env.AddAsync(new ConnectionInput("", null, "a b", 0, "", "password", Pw, null), proof: false);
        Assert.Equal("invalid", made.Error!.Code);
        Assert.True(made.Error.Fields!.Count >= 4);
        Assert.Empty(env.Julos.Calls);
    }

    [Fact]
    public async Task Adding_changing_and_removing_ask_for_the_proof_before_anything_is_done()
    {
        await using var env = await StartAsync();
        var needed = await env.AddAsync(Input(), proof: false);
        Assert.Equal("stepup.needed", needed.Error!.Code);
        Assert.Equal("files.write", needed.Error.Fields!["purpose"]);
        var made = await env.AddAsync(Input());
        await env.Kit.Data.ExecAsync("update sessions set confirmed_at = null where user_id = $1", CancellationToken.None, env.Alice);
        Assert.Equal("stepup.needed", (await env.RunAs(env.Alice, env.AliceToken, env.Svc<ChangeConnection>(), new ChangeConnectionInput(made.Value.Id.ToString(), Input("Other")), proof: false)).Error!.Code);
        Assert.Equal("stepup.needed", (await env.RunAs(env.Alice, env.AliceToken, env.Svc<RemoveConnection>(), made.Value.Id.ToString(), proof: false)).Error!.Code);
        Assert.Single(env.Julos.Vault);
        Assert.Equal("Server", Assert.Single(await env.ListAsync()).Name);
    }

    [Fact]
    public async Task A_person_never_lists_changes_removes_or_reads_the_connection_of_another()
    {
        await using var env = await StartAsync();
        var mine = (await env.AddAsync(Input("Alice's server"))).Value;
        // Bob sees none of it
        Assert.Empty((await env.RunAs(env.Bob, env.BobToken, env.Svc<ListConnections>(), new None())).Value);
        Assert.Single((await env.RunAs(env.Alice, env.AliceToken, env.Svc<ListConnections>(), new None())).Value);
        // Bob cannot change it (with or without a new secret), remove it, or read its secret; for him it is simply not there
        var change = await env.RunAs(env.Bob, env.BobToken, env.Svc<ChangeConnection>(), new ChangeConnectionInput(mine.Id.ToString(), Input("Hijacked", "192.0.2.66", "bobs-new-secret-9")));
        Assert.Equal("files.connection_not_found", change.Error!.Code);
        Assert.Equal("files.connection_not_found", (await env.RunAs(env.Bob, env.BobToken, env.Svc<RemoveConnection>(), mine.Id.ToString())).Error!.Code);
        var read = await env.Kit.App.Services.GetRequiredService<ReadConnectionSecret>().ReadAsync(env.Bob, mine.Id, CancellationToken.None);
        Assert.Equal("files.connection_not_found", read.Error!.Code);
        // nothing of Alice's changed, in the rows or in the vault
        var still = Assert.Single((await env.RunAs(env.Alice, env.AliceToken, env.Svc<ListConnections>(), new None())).Value);
        Assert.Equal(("Alice's server", "192.0.2.10"), (still.Name, still.Address));
        var entry = Assert.Single(env.Julos.Vault);
        Assert.Equal(Pw, entry.Value.Value["secret"]!.GetValue<string>());
        Assert.Equal(1, entry.Value.Version);
        Assert.DoesNotContain(env.Julos.Calls, c => c.Contains("delete") || c.StartsWith("put") && c.Contains("@1"));
        // Bob's own connection is his, and Alice's list does not get it
        var bobs = (await env.AddAsync(Input("Bob's server", "192.0.2.20", "bobs-own-secret-3"), alice: false)).Value;
        Assert.Equal(2, env.Julos.Vault.Count);
        Assert.Equal(["Alice's server"], (await env.RunAs(env.Alice, env.AliceToken, env.Svc<ListConnections>(), new None())).Value.Select(c => c.Name));
        Assert.Equal(["Bob's server"], (await env.RunAs(env.Bob, env.BobToken, env.Svc<ListConnections>(), new None())).Value.Select(c => c.Name));
        Assert.Equal("files.connection_not_found", (await env.Kit.App.Services.GetRequiredService<ReadConnectionSecret>().ReadAsync(env.Alice, bobs.Id, CancellationToken.None)).Error!.Code);
    }

    [Fact]
    public async Task No_answer_of_the_lists_holds_a_secret()
    {
        await using var env = await StartAsync();
        await env.AddAsync(Input());
        await env.AddAsync(new ConnectionInput("Key box", null, "nas.example.com", 22, "alice", "key", KeyText, "made-up-phrase-2468"));
        env.Julos.Hosts.Add(new HostRow(Guid.NewGuid(), "Server", "server.example.com", "Debian 13", true));
        var list = JsonSerializer.Serialize((await env.RunAs(env.Alice, env.AliceToken, env.Svc<ListConnections>(), new None())).Value);
        var hosts = JsonSerializer.Serialize((await env.RunAs(env.Alice, env.AliceToken, env.Svc<ListJulosHosts>(), new None())).Value);
        foreach (var answer in new[] { list, hosts, ((await env.RunAs(env.Alice, env.AliceToken, env.Svc<ListConnections>(), new None())).Value.First()).ToString() })
        {
            Assert.DoesNotContain(Pw, answer);
            Assert.DoesNotContain("made-up-key-material", answer);
            Assert.DoesNotContain("made-up-phrase", answer);
            Assert.DoesNotContain("made-up-hub-key", answer);
            Assert.DoesNotContain("secret", answer, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Contains("Key box", list);
    }

    [Fact]
    public async Task The_list_of_machines_comes_from_JulOS_and_a_failure_has_a_stable_code()
    {
        await using var env = await StartAsync();
        env.Julos.Hosts.Add(new HostRow(Guid.NewGuid(), "Server", "server.example.com", "Debian 13", true));
        var ok = await env.RunAs(env.Alice, env.AliceToken, env.Svc<ListJulosHosts>(), new None());
        Assert.Equal("Server", Assert.Single(ok.Value).Name);
        env.Julos.Fail["hosts"] = DoorFailure.Unavailable;
        Assert.Equal("files.julos_unreachable", (await env.RunAs(env.Alice, env.AliceToken, env.Svc<ListJulosHosts>(), new None())).Error!.Code);
        env.Julos.Fail.Clear();
        env.Julos.Scopes.Remove(JulosScopes.Hosts);
        Assert.Equal("files.julos_no_right", (await env.RunAs(env.Alice, env.AliceToken, env.Svc<ListJulosHosts>(), new None())).Error!.Code);
        env.Julos.Scopes.Add(JulosScopes.Hosts);
        env.Julos.NotConnected.Add(env.Alice);
        Assert.Equal("files.julos_not_connected", (await env.RunAs(env.Alice, env.AliceToken, env.Svc<ListJulosHosts>(), new None())).Error!.Code);
        // the connections themselves are Files' own rows: listed without JulOS
        Assert.True((await env.RunAs(env.Alice, env.AliceToken, env.Svc<ListConnections>(), new None())).Ok);
    }

    [Fact]
    public async Task Changing_without_a_secret_leaves_the_vault_alone_and_a_new_address_forgets_the_host_key()
    {
        await using var env = await StartAsync();
        var made = (await env.AddAsync(Input())).Value;
        Assert.True(await ConnectionStore.SetHostKeyAsync(env.Kit.Data, env.Alice, made.Id, "ssh-ed25519", "SHA256:made-up-fingerprint", DateTimeOffset.UtcNow, CancellationToken.None));
        var calls = env.Julos.Calls.Count;
        var renamed = await env.RunAs(env.Alice, env.AliceToken, env.Svc<ChangeConnection>(), new ChangeConnectionInput(made.Id.ToString(), Input("Renamed")));
        Assert.True(renamed.Ok, renamed.Error?.Code);
        Assert.Equal(("Renamed", "SHA256:made-up-fingerprint"), (renamed.Value.Name, renamed.Value.HostKeyFingerprint));      // same machine: the confirmed key stays
        Assert.Equal(calls, env.Julos.Calls.Count);                                                                             // no vault call at all
        var moved = await env.RunAs(env.Alice, env.AliceToken, env.Svc<ChangeConnection>(), new ChangeConnectionInput(made.Id.ToString(), Input("Renamed", "192.0.2.11") with { Secret = null }));
        Assert.True(moved.Ok, moved.Error?.Code);
        Assert.Equal("192.0.2.11", moved.Value.Address);
        Assert.Null(moved.Value.HostKeyFingerprint);                                                                             // another machine: the key must be confirmed again
        Assert.Null(moved.Value.HostKeyAlgorithm);
        Assert.Equal(Pw, Assert.Single(env.Julos.Vault).Value.Value["secret"]!.GetValue<string>());
    }

    [Fact]
    public async Task Changing_with_a_new_secret_replaces_the_vault_entry_and_a_changed_kind_needs_one()
    {
        await using var env = await StartAsync();
        var made = (await env.AddAsync(Input())).Value;
        var asKey = new ConnectionInput("Server", null, "192.0.2.10", 22, "alice", "key", null, null);
        var refused = await env.RunAs(env.Alice, env.AliceToken, env.Svc<ChangeConnection>(), new ChangeConnectionInput(made.Id.ToString(), asKey));
        Assert.Equal("required", refused.Error!.Fields!["secret"]);
        Assert.Equal("password", Assert.Single(env.Julos.Vault).Value.Value["kind"]!.GetValue<string>());
        var changed = await env.RunAs(env.Alice, env.AliceToken, env.Svc<ChangeConnection>(), new ChangeConnectionInput(made.Id.ToString(), asKey with { Secret = KeyText }));
        Assert.True(changed.Ok, changed.Error?.Code);
        Assert.Equal("key", changed.Value.AuthKind);
        var entry = Assert.Single(env.Julos.Vault).Value;
        Assert.Equal(2, entry.Version);
        Assert.Equal(KeyText, entry.Value["secret"]!.GetValue<string>());
        Assert.DoesNotContain("made-up-key-material", await env.EverythingStoredAsync());
        // a vault that refuses changes nothing in the row either
        env.Julos.Fail["put"] = DoorFailure.Unavailable;
        var failed = await env.RunAs(env.Alice, env.AliceToken, env.Svc<ChangeConnection>(), new ChangeConnectionInput(made.Id.ToString(), asKey with { Name = "Never", Secret = KeyText + "\n" }));
        Assert.Equal("files.julos_unreachable", failed.Error!.Code);
        Assert.Equal("Server", Assert.Single(await env.ListAsync()).Name);
    }

    [Fact]
    public async Task Removing_takes_the_vault_entry_and_the_row_and_when_JulOS_cannot_be_reached_the_connection_stays()
    {
        await using var env = await StartAsync();
        var made = (await env.AddAsync(Input())).Value;
        env.Julos.Fail["delete"] = DoorFailure.Unavailable;
        Assert.Equal("files.julos_unreachable", (await env.RunAs(env.Alice, env.AliceToken, env.Svc<RemoveConnection>(), made.Id.ToString())).Error!.Code);
        Assert.Single(env.Julos.Vault);
        Assert.Single((await env.RunAs(env.Alice, env.AliceToken, env.Svc<ListConnections>(), new None())).Value);
        env.Julos.Fail.Clear();
        Assert.True((await env.RunAs(env.Alice, env.AliceToken, env.Svc<RemoveConnection>(), made.Id.ToString())).Ok);
        Assert.Empty(env.Julos.Vault);
        Assert.Empty((await env.RunAs(env.Alice, env.AliceToken, env.Svc<ListConnections>(), new None())).Value);
        Assert.Equal(1, await env.CountAsync("select count(*) from files_audit where action = 'conn_remove' and result = 'ok'"));
        // an entry that is already gone does not keep the row
        var second = (await env.AddAsync(Input("Second"))).Value;
        env.Julos.Vault.Clear();
        Assert.True((await env.RunAs(env.Alice, env.AliceToken, env.Svc<RemoveConnection>(), second.Id.ToString())).Ok);
        Assert.Empty((await env.RunAs(env.Alice, env.AliceToken, env.Svc<ListConnections>(), new None())).Value);
    }

    [Fact]
    public async Task The_engine_reads_the_secret_of_an_own_connection_only_and_a_missing_entry_is_vault_missing()
    {
        await using var env = await StartAsync();
        var made = (await env.AddAsync(Input())).Value;
        var read = env.Kit.App.Services.GetRequiredService<ReadConnectionSecret>();
        var opened = await read.ReadAsync(env.Alice, made.Id, CancellationToken.None);
        Assert.True(opened.Ok, opened.Error?.Code);
        Assert.Equal(("password", Pw, null), (opened.Value.Secret.Kind, opened.Value.Secret.Secret, opened.Value.Secret.Passphrase));
        Assert.Equal(made.Id, opened.Value.Connection.Id);
        // a secret is never printed
        Assert.DoesNotContain(Pw, opened.Value.Secret.ToString());
        Assert.DoesNotContain(Pw, opened.Value.ToString());
        Assert.DoesNotContain(Pw, string.Join("\n", env.Logs.Lines));
        // it is no service (no door, no tool): only the engine's code reaches it
        Assert.DoesNotContain(env.Kit.App.Services.GetServices<IService>(), s => s is ReadConnectionSecret);
        env.Julos.Vault.Clear();
        Assert.Equal("files.vault_missing", (await read.ReadAsync(env.Alice, made.Id, CancellationToken.None)).Error!.Code);
        env.Julos.NotConnected.Add(env.Alice);
        Assert.Equal("files.julos_not_connected", (await read.ReadAsync(env.Alice, made.Id, CancellationToken.None)).Error!.Code);
    }

    [Fact]
    public async Task A_vault_value_that_is_not_what_Files_wrote_is_refused_and_logs_hold_no_secret_when_the_vault_fails()
    {
        await using var env = await StartAsync();
        var made = (await env.AddAsync(Input())).Value;
        var key = (FakeJulos.SubOf(env.Alice), Entry(env.Alice, made.Id));
        env.Julos.Vault[key] = (1, System.Text.Json.Nodes.JsonNode.Parse("""{"v":2,"kind":"password","secret":"x"}""")!);
        var read = env.Kit.App.Services.GetRequiredService<ReadConnectionSecret>();
        Assert.Equal("files.julos_failed", (await read.ReadAsync(env.Alice, made.Id, CancellationToken.None)).Error!.Code);
        env.Julos.Vault[key] = (1, ConnectionVault.DocumentOf("key", KeyText, null));          // a key for a password connection
        Assert.Equal("files.julos_failed", (await read.ReadAsync(env.Alice, made.Id, CancellationToken.None)).Error!.Code);
        env.Julos.Fail["put"] = DoorFailure.Unavailable;
        await env.AddAsync(Input("Another", "192.0.2.30", "never-logged-secret-8842"));
        Assert.DoesNotContain("never-logged-secret-8842", string.Join("\n", env.Logs.Lines));
        Assert.DoesNotContain("never-logged-secret-8842", await env.EverythingStoredAsync());
    }

    [Fact]
    public async Task A_person_may_have_only_a_limited_number_of_connections()
    {
        await using var env = await StartAsync();
        for (var i = 0; i < ConnectionStore.MaxPerPerson; i++)
            Assert.True(await ConnectionStore.AddAsync(env.Kit.Data, env.Alice, Guid.NewGuid(), "n" + i, null, "192.0.2.1", 22, "alice", "password", DateTimeOffset.UtcNow, CancellationToken.None) is not null);
        var more = await env.AddAsync(Input("One too many"));
        Assert.False(more.Ok);
        Assert.Empty(env.Julos.Vault);
        Assert.True((await env.AddAsync(Input("Bob can", "192.0.2.5"), alice: false)).Ok);
    }
}
