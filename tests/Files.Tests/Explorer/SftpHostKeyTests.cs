using Base.Service;
using Files.Explorer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Files.Tests.Explorer;

/// <summary>The strict host key check (decision 7) as a pure rule, and the guarantees of <see cref="SftpHostFiles"/> that need no server: whose connection it is, no password, nothing secret in a message.</summary>
public class SftpHostKeyTests
{
    private const string Algo = "ssh-ed25519", Print = "SHA256:made-up-fingerprint-1", Other = "SHA256:made-up-fingerprint-2";

    [Fact]
    public void A_first_key_is_never_trusted_by_itself()
    {
        var d = SftpHostKeys.Decide(null, null, Algo, Print, null);
        Assert.False(d.Trust);
        Assert.Equal("host_key_new", d.Problem!.Code);
        Assert.Equal(Algo, d.Problem.Detail!["algorithm"]);
        Assert.Equal(Print, d.Problem.Detail["fingerprint"]);
        Assert.Equal(SftpHostKeys.KeyId(Algo, Print), d.Problem.Detail["key"]);
        Assert.False(d.Problem.Detail.ContainsKey("known"));
    }

    [Fact]
    public void A_changed_key_is_a_warning_and_names_the_known_one()
    {
        var d = SftpHostKeys.Decide(Algo, Other, Algo, Print, null);
        Assert.False(d.Trust);
        Assert.Equal("host_key_changed", d.Problem!.Code);
        Assert.Equal(Other, d.Problem.Detail!["known"]);
        Assert.Equal(Print, d.Problem.Detail["fingerprint"]);
    }

    [Fact]
    public void The_same_algorithm_with_another_fingerprint_and_another_algorithm_both_count_as_changed()
    {
        Assert.Equal("host_key_changed", SftpHostKeys.Decide("ssh-rsa", Print, Algo, Print, null).Problem!.Code);
        Assert.Equal("host_key_changed", SftpHostKeys.Decide(Algo, Print, Algo, Other, null).Problem!.Code);
    }

    [Fact]
    public void The_known_key_is_trusted_and_not_saved_again()
    {
        var d = SftpHostKeys.Decide(Algo, Print, Algo, Print, null);
        Assert.True(d.Trust);
        Assert.False(d.Save);
        Assert.Null(d.Problem);
    }

    [Fact]
    public void A_confirmation_of_exactly_this_key_trusts_and_saves_it_for_a_new_and_a_changed_key()
    {
        var id = SftpHostKeys.KeyId(Algo, Print);
        var fresh = SftpHostKeys.Decide(null, null, Algo, Print, id);
        Assert.True(fresh.Trust); Assert.True(fresh.Save); Assert.Equal((Algo, Print), (fresh.Algorithm, fresh.Fingerprint));
        var changed = SftpHostKeys.Decide(Algo, Other, Algo, Print, id);
        Assert.True(changed.Trust); Assert.True(changed.Save);
    }

    [Fact]
    public void A_confirmation_of_another_key_does_not_count()
    {
        var d = SftpHostKeys.Decide(null, null, Algo, Print, SftpHostKeys.KeyId(Algo, Other));
        Assert.False(d.Trust);
        Assert.Equal("host_key_new", d.Problem!.Code);
        Assert.False(SftpHostKeys.Decide(null, null, Algo, Print, "").Trust);
        Assert.False(SftpHostKeys.Decide(null, null, Algo, Print, Print).Trust);
    }

    // ---- the engine without a server

    private static readonly ILogger<SftpHostFiles> Quiet = Microsoft.Extensions.Logging.Abstractions.NullLogger<SftpHostFiles>.Instance;

    [Fact]
    public async Task Another_persons_connection_is_not_found_and_so_is_nonsense()
    {
        var vault = new FakeFileConnections();
        var alice = Guid.NewGuid();
        var mallory = Guid.NewGuid();
        var c = vault.Add(alice, "192.0.2.10", 22, "alice", new ConnectionSecret("pw-made-up-1"));
        using var hosts = new SftpHostFiles(vault, Quiet);
        Assert.Single(await hosts.PlacesAsync(alice, default));
        Assert.Empty(await hosts.PlacesAsync(mallory, default));
        foreach (var id in new[] { c.Id.ToString("D"), "shared", "", "../etc", Guid.NewGuid().ToString("D") })
            Assert.Equal("connection_not_found", (await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(mallory, id, new PlaceLogon(null, "pw-made-up-1", false), null, default))).Code);
        Assert.Equal(0, vault.SecretReads);            // refused before the vault gave any secret
        Assert.Null(await hosts.UsageAsync(mallory, c.Id.ToString("D"), default));
    }

    [Fact]
    public async Task A_place_is_named_by_the_id_of_its_connection()
    {
        var vault = new FakeFileConnections();
        var u = Guid.NewGuid();
        var c = vault.Add(u, "192.0.2.10", 22, "alice", null, name: "NAS");
        using var hosts = new SftpHostFiles(vault, Quiet);
        var place = Assert.Single(await hosts.PlacesAsync(u, default));
        Assert.Equal(new FilePlace(c.Id.ToString("D"), "NAS"), place);
    }

    [Fact]
    public async Task Without_any_password_the_page_is_asked_to_ask_and_no_connection_is_made()
    {
        var vault = new FakeFileConnections();
        var u = Guid.NewGuid();
        var c = vault.Add(u, "192.0.2.10", 22, "alice", null);        // 192.0.2.x answers nothing: a connect would take the timeout
        using var hosts = new SftpHostFiles(vault, Quiet);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("password_required", (await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(u, c.Id.ToString(), null, null, default))).Code);
        Assert.Equal("password_required", (await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(u, c.Id.ToString(), new PlaceLogon(null, "", false), null, default))).Code);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3));
        Assert.Null(await hosts.UsageAsync(u, c.Id.ToString(), default));    // the start page never gets a question
    }

    [Fact]
    public async Task Without_a_known_login_the_page_is_asked_for_user_and_password_and_with_a_login_only_for_the_password()
    {
        var vault = new FakeFileConnections();
        var u = Guid.NewGuid();
        var c = vault.Add(u, "192.0.2.10", 22, "", null);              // a machine nobody logged on to yet: no login known
        using var hosts = new SftpHostFiles(vault, Quiet);
        var id = c.Id.ToString();
        Assert.Equal("login_required", (await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(u, id, null, null, default))).Code);
        Assert.Equal("login_required", (await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(u, id, new PlaceLogon(null, "pw-made-up-1", false), null, default))).Code);
        Assert.Equal("password_required", (await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(u, id, new PlaceLogon("alice", null, true), null, default))).Code);
        Assert.Null(await hosts.UsageAsync(u, id, default));          // the start page is never asked a question
    }

    [Fact]
    public void A_logon_prints_nothing()
    {
        var text = new PlaceLogon("alice-made-up", "pw-made-up-1", true).ToString();
        Assert.DoesNotContain("pw-made-up-1", text);
        Assert.DoesNotContain("alice-made-up", text);
    }

    [Fact]
    public async Task A_key_connection_without_a_usable_key_fails_the_logon()
    {
        var vault = new FakeFileConnections();
        var u = Guid.NewGuid();
        var none = vault.Add(u, "127.0.0.1", 22, "alice", null, auth: ConnectionAuth.Key);
        var junk = vault.Add(u, "127.0.0.1", 22, "alice", new ConnectionSecret(PrivateKey: "not a key at all"), auth: ConnectionAuth.Key);
        using var hosts = new SftpHostFiles(vault, Quiet);
        foreach (var c in new[] { none, junk })
            Assert.Equal("logon_failed", (await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(u, c.Id.ToString(), null, null, default))).Code);
    }

    [Fact]
    public async Task A_closed_port_is_unreachable_and_no_message_holds_the_password()
    {
        const string typed = "typed-pw-made-up-7";
        var vault = new FakeFileConnections();
        var u = Guid.NewGuid();
        var c = vault.Add(u, "127.0.0.1", 1, "alice", null);
        using var hosts = new SftpHostFiles(vault, Quiet);
        var e = await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(u, c.Id.ToString(), new PlaceLogon(null, typed, false), null, default));
        Assert.Equal("unreachable", e.Code);
        Assert.DoesNotContain(typed, e.ToString());
        Assert.Empty(vault.SavedKeys);
        Assert.Null((await vault.SecretAsync(u, c.Id, default))?.Password);   // nothing was kept
    }

    [Fact]
    public void A_secret_prints_nothing()
    {
        var s = new ConnectionSecret("pw-made-up-1", "-----BEGIN KEY-----", "phrase-made-up");
        Assert.DoesNotContain("pw-made-up-1", s.ToString());
        Assert.DoesNotContain("BEGIN", s.ToString());
        Assert.DoesNotContain("phrase-made-up", s.ToString());
    }

    [Fact]
    public void Paths_that_leave_a_place_are_refused_by_the_rules_the_session_uses()
    {
        foreach (var bad in new[] { "/a/../b", "/..", "a/b", "/a/\0b", "/a\nb", new string('x', 4100) }) Assert.Null(RemotePath.Normalize(bad, "/home/u"));
        Assert.Equal("/home/u/x", RemotePath.Normalize("~/x", "/home/u"));
        foreach (var name in new[] { "../x", "a/b", "..", ".", "", "a\nb" }) Assert.False(RemotePath.SafeSegment(name));
        Assert.True(RemotePath.SafeSegment("..x"));
    }
}

/// <summary>Which engine the app registers (decisions 7 and 64): the app registers the vault's connections itself, so the SFTP engine is the default; a test's own connections come first. <see cref="NoHostFiles"/> stays for a host without any.</summary>
public class SftpRegistrationTests
{
    private static async Task<Type> EngineAsync(Action<IServiceCollection>? services)
    {
        var root = Path.Combine(Path.GetTempPath(), "files-sftpreg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var kit = await AppKit.StartAsync(background: false, services: services, configure: b => b.Configuration["BASE_DATA"] = root);
            return kit.App.Services.GetRequiredService<IHostFiles>().GetType();
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public async Task The_app_has_the_sftp_engine_with_its_vault_and_a_connection_registered_first_wins()
    {
        Assert.Equal(typeof(SftpHostFiles), await EngineAsync(null));
        Assert.Equal(typeof(SftpHostFiles), await EngineAsync(s => s.AddSingleton<IFileConnections>(new FakeFileConnections())));
    }
}
