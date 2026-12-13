using Base.Core;
using Base.Data;
using Base.Service;
using Files.Connections;
using Files.Julos;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Files.Tests.Connections;

/// <summary>
/// The engine's read of a connection's secret (decision 64): the secret is only in the vault of JulOS (here in memory), a person reads only their own, and it appears in no log, row or print. Everything is made up (SEC-06): example.com, 192.0.2.x, throwaway secrets.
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

        /// <summary>A row of the person and its vault entry, as a logon of the engine finds them (the way the services of decision 69 and the engine make them).</summary>
        public async Task<ConnectionView> SeedAsync(Guid person, string name = "Server", string address = "192.0.2.10", string secret = Pw)
        {
            var id = Guid.NewGuid();
            var row = await ConnectionStore.AddAsync(Kit.Data, person, id, name, null, address, 22, "alice", "password", DateTimeOffset.UtcNow, CancellationToken.None);
            Julos.Vault[(FakeJulos.SubOf(person), Entry(person, id))] = (1, ConnectionVault.DocumentOf("password", secret, null));
            return row!;
        }

        public Task<long> CountAsync(string sql, params object[] args) => Kit.Data.ScalarAsync<long>(sql, CancellationToken.None, args);

        public Task<string> TextAsync(string sql) => Kit.Data.ScalarAsync<string>(sql, CancellationToken.None)!;

        public async Task<string> EverythingStoredAsync() =>
            await TextAsync("select coalesce(string_agg(row_to_json(c)::text, ' '), '') from files_connections c") + " " + await TextAsync("select coalesce(string_agg(row_to_json(a)::text, ' '), '') from files_audit a");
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

    private static string Entry(Guid person, Guid connection) => "files.conn." + connection.ToString("D");

    [Fact]
    public async Task A_person_never_reads_the_secret_of_another()
    {
        await using var env = await StartAsync();
        var mine = await env.SeedAsync(env.Alice, "Alice's server");
        var bobs = await env.SeedAsync(env.Bob, "Bob's server", "192.0.2.20", "bobs-own-secret-3");
        var read = env.Kit.App.Services.GetRequiredService<ReadConnectionSecret>();
        Assert.Equal("files.connection_not_found", (await read.ReadAsync(env.Bob, mine.Id, CancellationToken.None)).Error!.Code);
        Assert.Equal("files.connection_not_found", (await read.ReadAsync(env.Alice, bobs.Id, CancellationToken.None)).Error!.Code);
        Assert.Equal("bobs-own-secret-3", (await read.ReadAsync(env.Bob, bobs.Id, CancellationToken.None)).Value.Secret.Secret);
    }

    [Fact]
    public async Task The_engine_reads_the_secret_of_an_own_connection_only_and_a_missing_entry_is_vault_missing()
    {
        await using var env = await StartAsync();
        var made = await env.SeedAsync(env.Alice);
        var read = env.Kit.App.Services.GetRequiredService<ReadConnectionSecret>();
        var opened = await read.ReadAsync(env.Alice, made.Id, CancellationToken.None);
        Assert.True(opened.Ok, opened.Error?.Code);
        Assert.Equal(("password", Pw), (opened.Value.Secret.Kind, opened.Value.Secret.Secret));
        Assert.Null(opened.Value.Secret.Passphrase);
        Assert.Equal(made.Id, opened.Value.Connection.Id);
        // a secret is never printed
        Assert.DoesNotContain(Pw, opened.Value.Secret.ToString());
        Assert.DoesNotContain(Pw, opened.Value.ToString());
        Assert.DoesNotContain(Pw, string.Join("\n", env.Logs.Lines));
        // it is no service (no door, no tool): only the engine's code reaches it
        Assert.DoesNotContain(env.Kit.App.Services.GetServices<IService>(), s => s.GetType() == typeof(ReadConnectionSecret));
        env.Julos.Vault.Clear();
        Assert.Equal("files.vault_missing", (await read.ReadAsync(env.Alice, made.Id, CancellationToken.None)).Error!.Code);
        env.Julos.NotConnected.Add(env.Alice);
        Assert.Equal("files.julos_not_connected", (await read.ReadAsync(env.Alice, made.Id, CancellationToken.None)).Error!.Code);
    }

    [Fact]
    public async Task A_vault_value_that_is_not_what_Files_wrote_is_refused_and_logs_hold_no_secret_when_the_vault_fails()
    {
        await using var env = await StartAsync();
        var made = await env.SeedAsync(env.Alice);
        var key = (FakeJulos.SubOf(env.Alice), Entry(env.Alice, made.Id));
        env.Julos.Vault[key] = (1, System.Text.Json.Nodes.JsonNode.Parse("""{"v":2,"kind":"password","secret":"x"}""")!);
        var read = env.Kit.App.Services.GetRequiredService<ReadConnectionSecret>();
        Assert.Equal("files.julos_failed", (await read.ReadAsync(env.Alice, made.Id, CancellationToken.None)).Error!.Code);
        env.Julos.Vault[key] = (1, ConnectionVault.DocumentOf("key", KeyText, null));          // a key for a password connection
        Assert.Equal("files.julos_failed", (await read.ReadAsync(env.Alice, made.Id, CancellationToken.None)).Error!.Code);
        env.Julos.Fail["put"] = DoorFailure.Unavailable;
        Assert.DoesNotContain(Pw, string.Join("\n", env.Logs.Lines));
        Assert.DoesNotContain(Pw, await env.EverythingStoredAsync());
    }
}
