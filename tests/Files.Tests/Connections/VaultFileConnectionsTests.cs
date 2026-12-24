using Base.Data;
using Files.Connections;
using Files.Explorer;
using Files.Julos;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Connections;

/// <summary>
/// The vault behind the seam of the SFTP engine (decisions 64 and 67): only the person's own rows, no secret of another person, a missing vault entry is "no secret", any other failure is a generic "unreachable", the host key is kept on the own row only.
/// Everything is made up (SEC-06): example.com, 192.0.2.x, throwaway secrets.
/// </summary>
public sealed class VaultFileConnectionsTests
{
    private const string Pw = "made-up-password-4410", KeyText = "-----BEGIN MADE UP KEY-----\nmade-up-key-material-9087\n-----END MADE UP KEY-----";

    private sealed class Env : IAsyncDisposable
    {
        public required AppKit Kit { get; init; }
        public required FakeJulos Julos { get; init; }
        public Guid Alice { get; set; }
        public Guid Bob { get; set; }

        public SealedSecrets Sealed => Kit.App.Services.GetRequiredService<SealedSecrets>();

        public IFileConnections Seam => Kit.App.Services.GetRequiredService<IFileConnections>();

        public async ValueTask DisposeAsync() => await Kit.DisposeAsync();

        /// <summary>The row of the person for a JulOS host (the host is listed with this address as its host name), and its secret in the vault of the fake JulOS (none when <paramref name="secret"/> is null).</summary>
        public async Task<Guid> AddAsync(Guid person, string name, string kind, string? secret, string address = "192.0.2.10", string? passphrase = null, Guid? host = null)
        {
            var id = Guid.NewGuid();
            var hostId = host ?? Guid.NewGuid();
            if (!Julos.HostsOf(person).Any(h => h.Id == hostId)) Julos.HostsOf(person).Add(new HostRow(hostId, name, address, "Debian", false));
            Assert.NotNull(await ConnectionStore.AddAsync(Kit.Data, person, id, name, hostId, address, 22, "login", kind, DateTimeOffset.UtcNow, CancellationToken.None));
            if (secret is not null) Julos.Vault[(FakeJulos.SubOf(person), ConnectionVault.KeyOf(id))] = (1, ConnectionVault.DocumentOf(kind, secret, passphrase));
            return id;
        }

        /// <summary>The row of an own machine (no host id, no JulOS): the person has no JulOS.</summary>
        public async Task<Guid> AddOwnAsync(Guid person, string name, string address = "nas.example.com", string login = "")
        {
            var id = Guid.NewGuid();
            Assert.NotNull(await ConnectionStore.AddAsync(Kit.Data, person, id, name, null, address, 22, login, "password", DateTimeOffset.UtcNow, CancellationToken.None));
            return id;
        }
    }

    private static async Task<Env> StartAsync()
    {
        var julos = new FakeJulos();
        var kit = await AppKit.StartAsync(background: false, services: s =>
        {
            s.AddSingleton<IJulosDoors>(julos);
            s.AddSingleton<IJulosLink>(julos);
        });
        var env = new Env { Kit = kit, Julos = julos };
        env.Alice = (await kit.AddPersonAsync("Alice Example", "member")).Id;
        env.Bob = (await kit.AddPersonAsync("Bob Example", "member")).Id;
        return env;
    }

    [Fact]
    public async Task The_list_holds_the_own_rows_only_and_the_kinds_map_to_the_enum()
    {
        await using var env = await StartAsync();
        var pw = await env.AddAsync(env.Alice, "Box", "password", Pw);
        var key = await env.AddAsync(env.Alice, "Key box", "key", KeyText);
        var bobs = await env.AddAsync(env.Bob, "Bob's box", "password", "bobs-made-up-secret-1");
        var mine = await env.Seam.ListAsync(env.Alice, CancellationToken.None);
        Assert.Equal(new[] { pw, key }.Order(), mine.Select(c => c.Id).Order());
        Assert.DoesNotContain(mine, c => c.Id == bobs);
        Assert.Equal(ConnectionAuth.Password, mine.Single(c => c.Id == pw).AuthKind);
        Assert.Equal(ConnectionAuth.Key, mine.Single(c => c.Id == key).AuthKind);
        Assert.Equal(("Box", "192.0.2.10", 22, "login", null, null), (mine.Single(c => c.Id == pw).Name, mine.Single(c => c.Id == pw).Address, mine.Single(c => c.Id == pw).Port, mine.Single(c => c.Id == pw).Login, mine.Single(c => c.Id == pw).HostKeyAlgorithm, mine.Single(c => c.Id == pw).HostKeyFingerprint));
        Assert.Equal(bobs, Assert.Single(await env.Seam.ListAsync(env.Bob, CancellationToken.None)).Id);
        Assert.Empty(await env.Seam.ListAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task The_secret_of_an_own_connection_is_given_and_another_persons_id_gives_nothing()
    {
        await using var env = await StartAsync();
        var pw = await env.AddAsync(env.Alice, "Box", "password", Pw);
        var key = await env.AddAsync(env.Alice, "Key box", "key", KeyText, passphrase: "made-up-phrase-3321");
        var password = await env.Seam.SecretAsync(env.Alice, pw, CancellationToken.None);
        Assert.Equal((Pw, null, null), (password!.Password, password.PrivateKey, password.Passphrase));
        var private_ = await env.Seam.SecretAsync(env.Alice, key, CancellationToken.None);
        Assert.Equal((null, KeyText, "made-up-phrase-3321"), (private_!.Password, private_.PrivateKey, private_.Passphrase));
        // Bob asks for Alice's connection: nothing, and the vault was not even asked for it
        env.Julos.Calls.Clear();
        Assert.Null(await env.Seam.SecretAsync(env.Bob, pw, CancellationToken.None));
        Assert.Null(await env.Seam.SecretAsync(env.Bob, Guid.NewGuid(), CancellationToken.None));
        Assert.DoesNotContain(env.Julos.Calls, c => c.StartsWith("get"));
        Assert.DoesNotContain(Pw, private_.ToString() + password);
    }

    [Fact]
    public async Task A_missing_vault_entry_gives_null_and_any_other_failure_is_a_generic_unreachable()
    {
        await using var env = await StartAsync();
        var lost = await env.AddAsync(env.Alice, "Lost", "password", null);
        Assert.Null(await env.Seam.SecretAsync(env.Alice, lost, CancellationToken.None));       // vault_missing: the engine asks for a typed password
        var pw = await env.AddAsync(env.Alice, "Box", "password", Pw);
        env.Julos.Fail["get"] = DoorFailure.Unavailable;
        var problem = await Assert.ThrowsAsync<PlaceProblem>(() => env.Seam.SecretAsync(env.Alice, pw, CancellationToken.None));
        Assert.Equal("unreachable", problem.Code);
        Assert.DoesNotContain(Pw, problem.Message);
        Assert.DoesNotContain("julos", problem.Message, StringComparison.OrdinalIgnoreCase);
        env.Julos.Fail.Clear();
        env.Julos.NotConnected.Add(env.Alice);
        Assert.Equal("unreachable", (await Assert.ThrowsAsync<PlaceProblem>(() => env.Seam.SecretAsync(env.Alice, pw, CancellationToken.None))).Code);
        env.Julos.NotConnected.Clear();
        // an entry that is not what Files wrote is no secret to use either
        env.Julos.Vault[(FakeJulos.SubOf(env.Alice), ConnectionVault.KeyOf(pw))] = (2, ConnectionVault.DocumentOf("key", KeyText, null));
        Assert.Equal("unreachable", (await Assert.ThrowsAsync<PlaceProblem>(() => env.Seam.SecretAsync(env.Alice, pw, CancellationToken.None))).Code);
    }

    [Fact]
    public async Task Without_the_right_vault_there_is_no_secret_and_no_failure_so_a_typed_password_can_be_used()
    {
        await using var env = await StartAsync();
        var pw = await env.AddAsync(env.Alice, "Box", "password", Pw);
        env.Julos.Scopes.Remove(JulosScopes.Vault);                  // hosts without vault (A2-1)
        Assert.Null(await env.Seam.SecretAsync(env.Alice, pw, CancellationToken.None));
        Assert.Single(await env.Seam.ListAsync(env.Alice, CancellationToken.None));
    }

    [Fact]
    public async Task The_host_key_is_saved_on_the_own_row_only_and_replaces_an_earlier_one()
    {
        await using var env = await StartAsync();
        var mine = await env.AddAsync(env.Alice, "Box", "password", Pw);
        var bobs = await env.AddAsync(env.Bob, "Bob's box", "password", "bobs-made-up-secret-1");
        await env.Seam.SaveHostKeyAsync(env.Alice, mine, "ssh-ed25519", "SHA256:made-up-first", CancellationToken.None);
        var row = Assert.Single(await env.Seam.ListAsync(env.Alice, CancellationToken.None));
        Assert.Equal(("ssh-ed25519", "SHA256:made-up-first"), (row.HostKeyAlgorithm, row.HostKeyFingerprint));
        await env.Seam.SaveHostKeyAsync(env.Alice, mine, "ssh-rsa", "SHA256:made-up-second", CancellationToken.None);
        Assert.Equal("SHA256:made-up-second", Assert.Single(await env.Seam.ListAsync(env.Alice, CancellationToken.None)).HostKeyFingerprint);
        // Alice cannot set a key on Bob's row, and Bob's row stays without one
        await env.Seam.SaveHostKeyAsync(env.Alice, bobs, "ssh-ed25519", "SHA256:made-up-hijack", CancellationToken.None);
        var bobRow = Assert.Single(await env.Seam.ListAsync(env.Bob, CancellationToken.None));
        Assert.Null(bobRow.HostKeyFingerprint);
        Assert.Null(bobRow.HostKeyAlgorithm);
    }

    [Fact]
    public async Task With_the_vault_registered_the_apps_machines_are_the_SFTP_engine()
    {
        await using var env = await StartAsync();
        Assert.IsType<VaultFileConnections>(env.Seam);
        Assert.IsType<SftpHostFiles>(env.Kit.App.Services.GetRequiredService<IHostFiles>());
        await env.AddAsync(env.Alice, "Box", "password", Pw);
        var places = await env.Kit.App.Services.GetRequiredService<IHostFiles>().PlacesAsync(env.Alice, CancellationToken.None);
        var place = Assert.Single(places);
        Assert.Equal("h-" + env.Julos.HostsOf(env.Alice).Single().Id.ToString("N"), place.Id);       // with JulOS a machine is a JulOS host
        Assert.Equal("Debian", place.Sub);
        Assert.Equal("files.sub_julos", FilePlaces.SubKey(place));
        Assert.Empty(await env.Kit.App.Services.GetRequiredService<IHostFiles>().PlacesAsync(env.Bob, CancellationToken.None));
    }

    // ---- the two modes (decision 69)

    [Fact]
    public async Task With_JulOS_the_machines_are_its_hosts_with_a_host_name_and_never_another_persons_rows()
    {
        await using var env = await StartAsync();
        var withName = Guid.NewGuid();
        var noName = Guid.NewGuid();
        var badName = Guid.NewGuid();
        env.Julos.HostsOf(env.Alice).AddRange([new HostRow(withName, "Server", "srv.example.com", "Debian", true), new HostRow(noName, "Router", null, null, false), new HostRow(badName, "Odd", "-oProxy=x", null, false)]);
        env.Julos.HostsOf(env.Bob).Add(new HostRow(withName, "Server", "srv.example.com", "Debian", true));      // the same JulOS host for Bob
        var bobs = await env.AddAsync(env.Bob, "Bobs", "password", Pw, host: withName);
        var ownRow = await env.AddOwnAsync(env.Alice, "Typed NAS");                                                // an own machine is no JulOS host: it stands beside them, last (decision 137)

        var list = await env.Seam.ListAsync(env.Alice, CancellationToken.None);
        Assert.Equal((2, ownRow, null), (list.Count, list[1].Id, list[1].HostId));
        var one = list[0];
        Assert.Equal(("Server", "srv.example.com", 22, "Debian", withName), (one.Name, one.Address, one.Port, one.Sub, one.HostId));
        Assert.Equal("h-" + withName.ToString("N"), one.PlaceId);
        Assert.False(one.HasRow);                           // no logon yet: no row, no login, so the page asks for both
        Assert.Equal("", one.Login);
        Assert.DoesNotContain(list, c => c.Id == bobs);
        // Bob's own row for the same host is Bob's: his login, his id
        var bob = Assert.Single(await env.Seam.ListAsync(env.Bob, CancellationToken.None));
        Assert.Equal((bobs, "login", true), (bob.RowId, bob.Login, bob.HasRow));
    }

    [Fact]
    public async Task A_JulOS_host_without_a_name_gets_a_neutral_label_and_its_address_never_reaches_the_history()
    {
        await using var env = await StartAsync();
        var host = Guid.NewGuid();
        env.Julos.HostsOf(env.Alice).Add(new HostRow(host, "  ", "srv.example.com", null, false));
        var meta = Assert.Single(await env.Seam.ListAsync(env.Alice, CancellationToken.None));
        Assert.DoesNotContain("example.com", meta.Name);
        Assert.Equal("JulOS " + host.ToString("N")[..4], meta.Name);
        await env.Seam.SaveLogonAsync(env.Alice, meta, "alice", null, null, null, CancellationToken.None);
        var written = await env.Kit.Data.ScalarAsync<string>("select coalesce(string_agg(row_to_json(a)::text, ' '), '') from files_audit a", CancellationToken.None) ?? "";
        Assert.Contains("conn_add", written);
        Assert.DoesNotContain("example.com", written);
    }

    [Fact]
    public async Task Without_JulOS_the_machines_are_the_own_rows_and_only_those_without_a_host()
    {
        await using var env = await StartAsync();
        env.Julos.NotConnected.Add(env.Alice);
        var nas = await env.AddOwnAsync(env.Alice, "NAS", "nas.example.com");
        var bobsOwn = await env.AddOwnAsync(env.Bob, "Bobs NAS");
        await env.AddAsync(env.Alice, "Old JulOS host", "password", Pw);                    // a row of a JulOS host: not listed without JulOS
        var one = Assert.Single(await env.Seam.ListAsync(env.Alice, CancellationToken.None));
        Assert.Equal((nas, nas.ToString("D"), "NAS", "nas.example.com"), (one.Id, one.PlaceId, one.Name, one.Sub));
        Assert.True(one.HasRow);
        Assert.DoesNotContain(await env.Seam.ListAsync(env.Alice, CancellationToken.None), c => c.Id == bobsOwn);
        // a person without the right "hosts" is a person without JulOS as well
        env.Julos.NotConnected.Clear();
        env.Julos.Scopes.Remove(JulosScopes.Hosts);
        Assert.Equal(nas, Assert.Single(await env.Seam.ListAsync(env.Alice, CancellationToken.None)).Id);
    }

    [Fact]
    public async Task A_host_list_that_fails_keeps_the_machines_already_logged_on_to_and_shows_no_new_one()
    {
        await using var env = await StartAsync();
        var row = await env.AddAsync(env.Alice, "Known", "password", Pw);
        env.Julos.HostsOf(env.Alice).Add(new HostRow(Guid.NewGuid(), "Fresh", "fresh.example.com", null, false));
        env.Julos.Fail["hosts"] = DoorFailure.Unavailable;
        Assert.Equal(row, Assert.Single(await env.Seam.ListAsync(env.Alice, CancellationToken.None)).Id);
        env.Julos.Fail.Clear();
        Assert.Equal(2, (await env.Seam.ListAsync(env.Alice, CancellationToken.None)).Count);
    }

    [Fact]
    public async Task A_typed_address_of_a_JulOS_host_is_kept_after_a_good_logon_and_needs_a_typed_password()
    {
        await using var env = await StartAsync();
        var host = Guid.NewGuid();
        env.Julos.HostsOf(env.Alice).Add(new HostRow(host, "Server", "srv", "Debian", true));
        var meta = Assert.Single(await env.Seam.ListAsync(env.Alice, CancellationToken.None));
        var moved = SftpHostFiles.AtTyped(meta, new PlaceLogon("alice", "typed", false, "192.0.2.20:2222"));
        Assert.Equal(("192.0.2.20", 2222, true, true), (moved.Address, moved.Port, moved.AddressTyped, moved.NewAddress));
        var id = await env.Seam.SaveLogonAsync(env.Alice, moved, "alice", null, "ssh-ed25519", "SHA256:made-up-first", CancellationToken.None);
        var kept = Assert.Single(await env.Seam.ListAsync(env.Alice, CancellationToken.None));
        Assert.Equal(("192.0.2.20", 2222, true, false, "SHA256:made-up-first"), (kept.Address, kept.Port, kept.AddressTyped, kept.NewAddress, kept.HostKeyFingerprint));
        // another address of a known machine: the known key does not count there, and it is kept only on the own row
        var again = SftpHostFiles.AtTyped(kept, new PlaceLogon("alice", "typed", false, "192.0.2.21"));
        Assert.Null(again.HostKeyFingerprint);
        await env.Seam.SaveLogonAsync(env.Bob, again, "alice", null, null, null, CancellationToken.None);
        Assert.Equal("192.0.2.20", Assert.Single(await env.Seam.ListAsync(env.Alice, CancellationToken.None)).Address);
        await env.Seam.SaveLogonAsync(env.Alice, again, "alice", null, null, null, CancellationToken.None);
        var last = Assert.Single(await env.Seam.ListAsync(env.Alice, CancellationToken.None));
        Assert.Equal((id, "192.0.2.21", 22, null), (last.RowId!.Value, last.Address, last.Port, last.HostKeyFingerprint));
        // a remembered password is never sent to a new address, and an own machine has no second address
        Assert.Equal("login_required", Assert.Throws<PlaceProblem>(() => SftpHostFiles.AtTyped(last, new PlaceLogon("alice", null, false, "192.0.2.66"))).Code);
        Assert.Equal("unreachable", Assert.Throws<PlaceProblem>(() => SftpHostFiles.AtTyped(last, new PlaceLogon("alice", "typed", false, "-oProxyCommand=x"))).Code);
        var own = await env.AddOwnAsync(env.Alice, "NAS");
        var nas = (await env.Seam.ListAsync(env.Alice, CancellationToken.None)).Single(c => c.Id == own);
        Assert.Equal(nas, SftpHostFiles.AtTyped(nas, new PlaceLogon("alice", "typed", false, "192.0.2.66")));
    }

    [Fact]
    public async Task What_Files_may_do_at_a_machine_is_chosen_at_the_sign_in_and_changed_only_by_its_person()
    {
        await using var env = await StartAsync();
        var host = Guid.NewGuid();
        env.Julos.HostsOf(env.Alice).Add(new HostRow(host, "Server", "srv.example.com", "Debian", true));
        env.Julos.HostsOf(env.Bob).Add(new HostRow(host, "Server", "srv.example.com", "Debian", true));
        var meta = Assert.Single(await env.Seam.ListAsync(env.Alice, CancellationToken.None));
        Assert.False(meta.ReadOnly);          // read and write is the start (decision 139)
        await env.Seam.SaveLogonAsync(env.Alice, meta with { NewReadOnly = true }, "alice", null, null, null, CancellationToken.None);
        await env.Seam.SaveLogonAsync(env.Bob, Assert.Single(await env.Seam.ListAsync(env.Bob, CancellationToken.None)), "bob", null, null, null, CancellationToken.None);
        async Task<bool> Reads(Guid person) => Assert.Single(await env.Seam.ListAsync(person, CancellationToken.None)).ReadOnly;
        Assert.Equal((true, false), (await Reads(env.Alice), await Reads(env.Bob)));
        var row = Assert.Single(await env.Seam.ListAsync(env.Alice, CancellationToken.None)).RowId!.Value;
        Assert.False(await ConnectionStore.SetReadOnlyAsync(env.Kit.Data, env.Bob, row, false, DateTimeOffset.UtcNow, CancellationToken.None));
        Assert.True(await Reads(env.Alice));
        Assert.True(await ConnectionStore.SetReadOnlyAsync(env.Kit.Data, env.Alice, row, false, DateTimeOffset.UtcNow, CancellationToken.None));
        Assert.False(await Reads(env.Alice));
    }

    [Fact]
    public async Task The_host_list_of_JulOS_is_asked_once_in_a_while_and_not_on_every_opening()
    {
        await using var env = await StartAsync();
        await env.AddAsync(env.Alice, "Known", "password", Pw);
        for (var i = 0; i < 4; i++) await env.Seam.ListAsync(env.Alice, CancellationToken.None);
        Assert.Equal(1, env.Julos.Calls.Count(c => c == "hosts"));
    }

    [Fact]
    public async Task The_first_good_logon_at_a_host_makes_its_row_once_with_the_key_and_the_login()
    {
        await using var env = await StartAsync();
        var host = Guid.NewGuid();
        env.Julos.HostsOf(env.Alice).Add(new HostRow(host, "Server", "srv.example.com", "Debian", true));
        var meta = Assert.Single(await env.Seam.ListAsync(env.Alice, CancellationToken.None));
        var id = await env.Seam.SaveLogonAsync(env.Alice, meta, "alice", null, "ssh-ed25519", "SHA256:made-up-first", CancellationToken.None);
        var again = await env.Seam.SaveLogonAsync(env.Alice, meta, "alice", null, "ssh-ed25519", "SHA256:made-up-first", CancellationToken.None);     // a second logon at the same moment
        Assert.Equal(id, again);
        var rows = await ConnectionStore.ListAsync(env.Kit.Data, env.Alice, CancellationToken.None);
        var row = Assert.Single(rows);
        Assert.Equal((host, "srv.example.com", 22, "alice", "password", "ssh-ed25519", "SHA256:made-up-first"), (row.HostId, row.Address, row.Port, row.Login, row.AuthKind, row.HostKeyAlgorithm, row.HostKeyFingerprint));
        Assert.Empty(env.Julos.Vault);                       // no "remember": nothing in the vault
        Assert.Empty(await ConnectionStore.ListAsync(env.Kit.Data, env.Bob, CancellationToken.None));
        var listed = Assert.Single(await env.Seam.ListAsync(env.Alice, CancellationToken.None));
        Assert.Equal((id, "alice", "SHA256:made-up-first"), (listed.RowId, listed.Login, listed.HostKeyFingerprint));
    }

    [Fact]
    public async Task Remember_with_JulOS_writes_the_vault_and_never_a_sealed_column()
    {
        await using var env = await StartAsync();
        var host = Guid.NewGuid();
        env.Julos.HostsOf(env.Alice).Add(new HostRow(host, "Server", "srv.example.com", "Debian", true));
        var meta = Assert.Single(await env.Seam.ListAsync(env.Alice, CancellationToken.None));
        var id = await env.Seam.SaveLogonAsync(env.Alice, meta, "alice", Pw, null, null, CancellationToken.None);
        var entry = env.Julos.Vault[(FakeJulos.SubOf(env.Alice), ConnectionVault.KeyOf(id))];
        Assert.Equal(Pw, entry.Value["secret"]!.GetValue<string>());
        Assert.Equal(Pw, (await env.Seam.SecretAsync(env.Alice, id, CancellationToken.None))!.Password);
        Assert.Null(await env.Sealed.ReadAsync(env.Alice, id, CancellationToken.None));
        Assert.DoesNotContain(Pw, string.Join('|', env.Julos.Calls));
    }

    // ---- the remembered password without JulOS: sealed in Files (decision 69)

    private static async Task<byte[]?> RawSealedAsync(Env env, Guid id) =>
        (await Base.Data.Db.QueryAsync(env.Kit.Data, "select secret_sealed from files_connections where id = $1", static r => r.IsDBNull(0) ? null : r.GetFieldValue<byte[]>(0), CancellationToken.None, id)).Single();

    [Fact]
    public async Task Remember_without_JulOS_seals_the_password_into_the_row_and_never_touches_the_vault()
    {
        await using var env = await StartAsync();
        env.Julos.NotConnected.Add(env.Alice);
        var nas = await env.AddOwnAsync(env.Alice, "NAS");
        var meta = Assert.Single(await env.Seam.ListAsync(env.Alice, CancellationToken.None));
        Assert.Null(await env.Seam.SecretAsync(env.Alice, nas, CancellationToken.None));
        await env.Seam.SaveLogonAsync(env.Alice, meta, "alice", Pw, null, null, CancellationToken.None);
        Assert.Equal(Pw, (await env.Seam.SecretAsync(env.Alice, nas, CancellationToken.None))!.Password);
        Assert.Empty(env.Julos.Vault);
        Assert.DoesNotContain(env.Julos.Calls, c => c.StartsWith("put") || c.StartsWith("get"));
        var raw = await RawSealedAsync(env, nas);
        Assert.NotNull(raw);
        Assert.DoesNotContain(Pw, System.Text.Encoding.UTF8.GetString(raw!));                          // sealed, not plain
        Assert.DoesNotContain(Pw, System.Convert.ToBase64String(raw));
        var row = Assert.Single(await ConnectionStore.ListAsync(env.Kit.Data, env.Alice, CancellationToken.None));
        Assert.Equal("alice", row.Login);                                                                // the login was kept by the same call
        // no list, no view, no history line holds the secret
        Assert.DoesNotContain(Pw, System.Text.Json.JsonSerializer.Serialize(row));
        Assert.DoesNotContain(Pw, System.Text.Json.JsonSerializer.Serialize(await env.Seam.ListAsync(env.Alice, CancellationToken.None)));
        var history = await Base.Data.Db.QueryAsync(env.Kit.Data, "select to_jsonb(a)::text from files_audit a", static r => r.GetString(0), CancellationToken.None);
        Assert.NotEmpty(history);
        Assert.All(history, line => Assert.DoesNotContain(Pw, line));
    }

    [Fact]
    public async Task A_sealed_password_of_another_row_or_another_person_does_not_open()
    {
        await using var env = await StartAsync();
        env.Julos.NotConnected.Add(env.Alice);
        var first = await env.AddOwnAsync(env.Alice, "First", login: "alice");
        var second = await env.AddOwnAsync(env.Alice, "Second", login: "alice");
        Assert.True(await env.Sealed.WriteAsync(env.Alice, first, Pw, CancellationToken.None));
        Assert.Equal(Pw, await env.Sealed.ReadAsync(env.Alice, first, CancellationToken.None));
        // the same bytes moved to the other row (what a copied column would be): bound to the id of the row, so nothing comes out
        await env.Kit.Data.ExecAsync("update files_connections set secret_sealed = (select secret_sealed from files_connections where id = $1) where id = $2", CancellationToken.None, first, second);
        Assert.NotNull(await RawSealedAsync(env, second));
        Assert.Null(await env.Sealed.ReadAsync(env.Alice, second, CancellationToken.None));
        Assert.Null(await env.Seam.SecretAsync(env.Alice, second, CancellationToken.None));
        // another person gets neither the secret nor a write
        Assert.Null(await env.Sealed.ReadAsync(env.Bob, first, CancellationToken.None));
        Assert.False(await env.Sealed.WriteAsync(env.Bob, first, "bobs-made-up-secret-1", CancellationToken.None));
        Assert.Equal(Pw, await env.Sealed.ReadAsync(env.Alice, first, CancellationToken.None));
        await env.Sealed.ClearAsync(env.Alice, first, CancellationToken.None);
        Assert.Null(await env.Sealed.ReadAsync(env.Alice, first, CancellationToken.None));
    }

    [Fact]
    public async Task A_row_of_a_JulOS_host_never_takes_a_sealed_password()
    {
        await using var env = await StartAsync();
        var row = await env.AddAsync(env.Alice, "Box", "password", null);
        Assert.False(await env.Sealed.WriteAsync(env.Alice, row, Pw, CancellationToken.None));
        Assert.Null(await RawSealedAsync(env, row));
    }
}
