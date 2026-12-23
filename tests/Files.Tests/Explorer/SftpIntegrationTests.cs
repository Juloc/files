using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Files.Explorer;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Renci.SshNet;

namespace Files.Tests.Explorer;

/// <summary>One throwaway SSH server (a Docker container, 127.0.0.1 only) for the whole class; without Docker the tests skip.</summary>
public sealed class SshServerFixture : IAsyncLifetime
{
    internal ThrowawaySshServer? Server { get; private set; }

    /// <summary>A key pair made by ssh-keygen (an unprotected one and one with a pass phrase); null where the tool is missing.</summary>
    internal (string Plain, string Protected, string Phrase)? Keys { get; private set; }

    private string? _keyDir;

    public async ValueTask InitializeAsync()
    {
        string? publicKeys = null;
        try
        {
            _keyDir = Path.Combine(Path.GetTempPath(), "files-sshkeys-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_keyDir);
            var phrase = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
            if (Gen("plain", "") && Gen("prot", phrase))
            {
                Keys = (File.ReadAllText(Path.Combine(_keyDir, "plain")), File.ReadAllText(Path.Combine(_keyDir, "prot")), phrase);
                publicKeys = File.ReadAllText(Path.Combine(_keyDir, "plain.pub")).Trim() + "\n" + File.ReadAllText(Path.Combine(_keyDir, "prot.pub")).Trim();
            }
        }
        catch { Keys = null; }
        Server = await ThrowawaySshServer.StartAsync(publicKeys);
    }

    private bool Gen(string file, string phrase)
    {
        var psi = new ProcessStartInfo("ssh-keygen", ["-q", "-t", "ed25519", "-N", phrase, "-C", "made-up", "-f", Path.Combine(_keyDir!, file)]) { RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = Process.Start(psi)!;
        p.WaitForExit(20000);
        return p.ExitCode == 0;
    }

    public async ValueTask DisposeAsync()
    {
        if (Server is not null) await Server.DisposeAsync();
        if (_keyDir is not null) try { Directory.Delete(_keyDir, true); } catch { }
    }
}

/// <summary>
/// The SFTP engine against a real OpenSSH server (the throwaway container): the host key check, the logon with a password (vault, typed, wrong) and with a key, the pool, and every operation of the session: list, upload, download, rename, delete, folders, links.
/// Made-up data only (SEC-06).
/// </summary>
public class SftpIntegrationTests(SshServerFixture fx) : IClassFixture<SshServerFixture>
{
    private static readonly ILogger<SftpHostFiles> Quiet = NullLogger<SftpHostFiles>.Instance;

    private ThrowawaySshServer Server => fx.Server ?? throw new InvalidOperationException();

    private const string Own = "*";

    /// <summary>A person with one connection to the server whose key is already saved (trust on first use, through the engine itself) and a FRESH engine: nothing pooled, no password known to it.</summary>
    private async Task<(FakeFileConnections Vault, Guid User, ConnectionMeta Meta, SftpHostFiles Hosts)> SetupAsync(string? vaultPassword = Own)
    {
        Assert.SkipWhen(fx.Server is null, "Docker or the SSH image is not available");
        var vault = new FakeFileConnections();
        var user = Guid.NewGuid();
        var added = vault.Add(user, "127.0.0.1", Server.Port, ThrowawaySshServer.User, vaultPassword is null ? null : new ConnectionSecret(vaultPassword == Own ? Server.Password : vaultPassword));
        var id = added.Id.ToString();
        using (var first = new SftpHostFiles(vault, Quiet))
        {
            await (await first.OpenAsync(user, id, new PlaceLogon(null, Server.Password, false), null, default)).Session.DisposeAsync();      // the first key is trusted and saved
        }
        var meta = (await vault.ListAsync(user, default)).Single();
        Assert.NotNull(meta.HostKeyFingerprint);
        return (vault, user, meta, new SftpHostFiles(vault, Quiet));
    }

    private async Task<IFileSession> OpenAsync(SftpHostFiles hosts, Guid user, ConnectionMeta meta) =>
        (await hosts.OpenAsync(user, meta.Id.ToString(), new PlaceLogon(null, Server.Password, false), null, default)).Session;

    private static string NewDir() => "/config/t-" + Guid.NewGuid().ToString("N")[..10];

    /// <summary>A plain SSH.NET client (the test's own hand) for what the session cannot do: make a link.</summary>
    private SftpClient Raw()
    {
        var c = new SftpClient("127.0.0.1", Server.Port, ThrowawaySshServer.User, Server.Password);
        c.HostKeyReceived += (_, e) => e.CanTrust = true;
        c.Connect();
        return c;
    }

    private static async Task Put(IFileSession s, string path, byte[] data)
    {
        await using var w = await s.CreateAsync(path, default);
        await w.WriteAsync(data);
    }

    private static async Task<byte[]> Get(IFileSession s, string path)
    {
        await using var r = await s.OpenReadAsync(path, default);
        using var ms = new MemoryStream();
        await r.CopyToAsync(ms);
        return ms.ToArray();
    }

    private static async Task<RemoteFileError> Fails(Func<Task> action) => (await Assert.ThrowsAsync<RemoteFileException>(action)).Error;

    // ---- host key

    [Fact]
    public async Task A_first_key_is_trusted_and_saved_and_the_same_key_later_is_enough()
    {
        Assert.SkipWhen(fx.Server is null, "no Docker");
        var vault = new FakeFileConnections();
        var user = Guid.NewGuid();
        var meta = vault.Add(user, "127.0.0.1", Server.Port, ThrowawaySshServer.User, new ConnectionSecret(Server.Password));
        using var hosts = new SftpHostFiles(vault, Quiet);

        await using (var session = (await hosts.OpenAsync(user, meta.Id.ToString(), null, null, default)).Session)       // no question about the key
            Assert.NotNull(await session.StatAsync("/", true, default));
        var saved = Assert.Single(vault.SavedKeys);
        Assert.Equal("ssh-ed25519", saved.Algorithm);
        Assert.StartsWith("SHA256:", saved.Fingerprint);

        // later (a new engine, nothing pooled) the saved key is the same: trusted, not saved again
        using var again = new SftpHostFiles(vault, Quiet);
        await using var second = (await again.OpenAsync(user, meta.Id.ToString(), null, null, default)).Session;
        Assert.NotNull(await second.StatAsync("/", true, default));
        Assert.Single(vault.SavedKeys);
    }

    [Fact]
    public async Task A_changed_key_is_refused_with_the_known_fingerprint_and_can_be_confirmed()
    {
        Assert.SkipWhen(fx.Server is null, "no Docker");
        var vault = new FakeFileConnections();
        var user = Guid.NewGuid();
        var meta = vault.Add(user, "127.0.0.1", Server.Port, ThrowawaySshServer.User, new ConnectionSecret(Server.Password), algorithm: "ssh-ed25519", fingerprint: "SHA256:an-older-key-made-up");
        using var hosts = new SftpHostFiles(vault, Quiet);
        var e = await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(user, meta.Id.ToString(), null, null, default));
        Assert.Equal("host_key_changed", e.Code);
        Assert.Equal("SHA256:an-older-key-made-up", e.Detail!["known"]);
        await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(user, meta.Id.ToString(), null, "ssh-ed25519 SHA256:not-this-one", default));   // another key's id does not count
        Assert.Empty(vault.SavedKeys);
        await (await hosts.OpenAsync(user, meta.Id.ToString(), null, e.Detail["key"], default)).Session.DisposeAsync();
        Assert.Equal(e.Detail["fingerprint"], (await vault.ListAsync(user, default)).Single().HostKeyFingerprint);   // replaced by the confirmed one
    }

    // ---- logon

    [Fact]
    public async Task A_typed_password_is_used_once_and_never_kept()
    {
        var (vault, user, meta, hosts) = await SetupAsync(null);
        using var _ = hosts;
        var id = meta.Id.ToString();
        Assert.Equal("password_required", (await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(user, id, null, null, default))).Code);
        const string wrong = "wrong-pw-made-up-9";
        var bad = await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(user, id, new PlaceLogon(null, wrong, false), null, default));
        Assert.Equal("logon_failed", bad.Code);
        Assert.DoesNotContain(wrong, bad.ToString());
        Assert.DoesNotContain(Server.Password, bad.ToString());

        await (await hosts.OpenAsync(user, id, new PlaceLogon(null, Server.Password, false), null, default)).Session.DisposeAsync();
        Assert.Null((await vault.SecretAsync(user, meta.Id, default))?.Password);   // the vault got nothing back
        using var fresh = new SftpHostFiles(vault, Quiet);                          // a new engine knows no password: the page is asked again
        Assert.Equal("password_required", (await Assert.ThrowsAsync<PlaceProblem>(() => fresh.OpenAsync(user, id, null, null, default))).Code);
    }

    [Fact]
    public async Task The_password_of_the_vault_logs_on_and_a_typed_one_replaces_a_stale_one()
    {
        var (_, user, meta, hosts) = await SetupAsync("stale-pw-made-up");
        using var _h = hosts;
        // a remembered password that no longer works is not deleted and not "refused": the page asks again (decision 69)
        Assert.Equal("password_required", (await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(user, meta.Id.ToString(), null, null, default))).Code);
        await using var s = (await hosts.OpenAsync(user, meta.Id.ToString(), new PlaceLogon(null, Server.Password, false), null, default)).Session;
        Assert.NotNull(await s.StatAsync("/", true, default));

        var (_, user2, meta2, hosts2) = await SetupAsync();
        using var _h2 = hosts2;
        await using var s2 = (await hosts2.OpenAsync(user2, meta2.Id.ToString(), null, null, default)).Session;
        Assert.Equal("/config", s2.HomeDirectory);
    }

    [Fact]
    public async Task A_private_key_logs_on_with_and_without_a_pass_phrase()
    {
        Assert.SkipWhen(fx.Server is null || fx.Keys is null, "no Docker or no ssh-keygen");
        var keys = fx.Keys!.Value;
        var vault = new FakeFileConnections();
        var user = Guid.NewGuid();
        using var hosts = new SftpHostFiles(vault, Quiet);
        var plain = vault.Add(user, "127.0.0.1", Server.Port, ThrowawaySshServer.User, new ConnectionSecret(PrivateKey: keys.Plain), auth: ConnectionAuth.Key);
        var prot = vault.Add(user, "127.0.0.1", Server.Port, ThrowawaySshServer.User, new ConnectionSecret(PrivateKey: keys.Protected, Passphrase: keys.Phrase), auth: ConnectionAuth.Key);
        var noPhrase = vault.Add(user, "127.0.0.1", Server.Port, ThrowawaySshServer.User, new ConnectionSecret(PrivateKey: keys.Protected), auth: ConnectionAuth.Key);
        foreach (var c in new[] { plain, prot })
        {
            await using var s = (await hosts.OpenAsync(user, c.Id.ToString(), null, null, default)).Session;
            Assert.NotNull(await s.StatAsync("/", true, default));
        }
        // the key with a pass phrase but no pass phrase in the vault cannot log on (a new engine: no pooled session)
        using var other = new SftpHostFiles(vault, Quiet);
        Assert.Equal("logon_failed", (await Assert.ThrowsAsync<PlaceProblem>(() => other.OpenAsync(user, noPhrase.Id.ToString(), null, null, default))).Code);
    }

    // ---- the first logon of a JulOS host and remembering it (decision 69)

    [Fact]
    public async Task The_first_logon_at_a_host_without_a_row_makes_the_row_with_the_key_and_remembers_only_when_asked()
    {
        Assert.SkipWhen(fx.Server is null, "no Docker");
        var vault = new FakeFileConnections();
        var user = Guid.NewGuid();
        var host = vault.AddHost(user, "127.0.0.1", Server.Port, "Server", "Debian");
        using var hosts = new SftpHostFiles(vault, Quiet);
        var id = host.PlaceId;
        Assert.StartsWith("h-", id);
        Assert.Equal("login_required", (await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(user, id, null, null, default))).Code);
        Assert.Equal("login_required", (await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(user, id, new PlaceLogon(null, Server.Password, true), null, default))).Code);
        Assert.Equal("password_required", (await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(user, id, new PlaceLogon(ThrowawaySshServer.User, null, true), null, default))).Code);
        Assert.Equal("logon_failed", (await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(user, id, new PlaceLogon(ThrowawaySshServer.User, "wrong-pw-made-up-9", true), null, default))).Code);
        Assert.Empty(vault.Logons);                      // a failed logon makes no row and keeps nothing
        Assert.Empty(vault.SavedKeys);

        var opened = await hosts.OpenAsync(user, id, new PlaceLogon(ThrowawaySshServer.User, Server.Password, false), null, default);
        Assert.Equal(("Server", "Debian"), (opened.Place.Name, opened.Place.Sub));
        await opened.Session.DisposeAsync();
        var made = Assert.Single(vault.Logons);
        Assert.Equal((ThrowawaySshServer.User, null, true), (made.Login, made.Remembered, made.Made));       // the login is kept, the password is not (no "remember")
        var row = (await vault.ListAsync(user, default)).Single();
        Assert.True(row.HasRow);
        Assert.Equal("ssh-ed25519", row.HostKeyAlgorithm);
        Assert.Equal(id, row.PlaceId);                    // the place keeps its id

        // another engine: the login is known, the password is not
        using var next = new SftpHostFiles(vault, Quiet);
        Assert.Equal("password_required", (await Assert.ThrowsAsync<PlaceProblem>(() => next.OpenAsync(user, id, null, null, default))).Code);
        await (await next.OpenAsync(user, id, new PlaceLogon(null, Server.Password, true), null, default)).Session.DisposeAsync();
        Assert.Equal(Server.Password, vault.Logons[1].Remembered);
        Assert.False(vault.Logons[1].Made);
        // a third engine uses the remembered password by itself, and asks nothing more to be kept
        using var third = new SftpHostFiles(vault, Quiet);
        await using var session = (await third.OpenAsync(user, id, null, null, default)).Session;
        Assert.NotNull(await session.StatAsync("/", true, default));
        Assert.Equal(2, vault.Logons.Count);
    }

    [Fact]
    public async Task A_remembered_password_that_stops_working_is_not_deleted_and_the_page_asks_again()
    {
        var (vault, user, meta, hosts) = await SetupAsync("stale-pw-made-up");
        using var _ = hosts;
        for (var i = 0; i < 2; i++)
            Assert.Equal("password_required", (await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(user, meta.PlaceId, null, null, default))).Code);
        Assert.Equal("stale-pw-made-up", (await vault.SecretAsync(user, meta.Id, default))!.Password);
        Assert.Empty(vault.Logons);
    }

    // ---- files

    [Fact]
    public async Task List_upload_download_rename_and_delete_work()
    {
        var (_, user, meta, hosts) = await SetupAsync();
        using var _h = hosts;
        await using var s = await OpenAsync(hosts, user, meta);
        var dir = NewDir();
        await s.CreateDirectoryAsync(dir, default);
        Assert.Equal(RemoteFileError.Exists, await Fails(() => s.CreateDirectoryAsync(dir, default)));

        var data = RandomNumberGenerator.GetBytes(3_000_000);                 // bigger than one SFTP block
        await Put(s, dir + "/a.bin", data);
        Assert.Equal(RemoteFileError.Exists, await Fails(() => s.CreateAsync(dir + "/a.bin", default)));
        Assert.Equal(SHA256.HashData(data), SHA256.HashData(await Get(s, dir + "/a.bin")));

        var list = await s.ListAsync(dir, 100, default);
        var entry = Assert.Single(list.Entries);
        Assert.Equal(("a.bin", dir + "/a.bin", RemoteKind.File, 3_000_000L), (entry.Name, entry.Path, entry.Kind, entry.Size));
        Assert.Matches("^[r-][w-][x-][r-][w-][x-][r-][w-][x-]$", entry.Mode);
        Assert.False(list.Truncated);
        Assert.True((DateTimeOffset.UtcNow - entry.Modified).Duration() < TimeSpan.FromMinutes(5));

        // a temporary name and a rename, as FileTransfer writes (a name that is taken stays taken without "overwrite")
        await Put(s, dir + "/.files-0123456789ab.part", "new"u8.ToArray());
        Assert.Equal(RemoteFileError.Exists, await Fails(() => s.RenameAsync(dir + "/.files-0123456789ab.part", dir + "/a.bin", false, false, default)));
        Assert.Equal(3_000_000, (await s.StatAsync(dir + "/a.bin", false, default))!.Size);
        await s.RenameAsync(dir + "/.files-0123456789ab.part", dir + "/a.bin", true, false, default);
        Assert.Equal("new"u8.ToArray(), await Get(s, dir + "/a.bin"));
        await s.RenameAsync(dir + "/a.bin", dir + "/b.txt", false, false, default);
        Assert.Null(await s.StatAsync(dir + "/a.bin", false, default));
        Assert.Equal(RemoteKind.File, (await s.StatAsync(dir + "/b.txt", false, default))!.Kind);

        Assert.Equal(RemoteFileError.NotFound, await Fails(() => s.OpenReadAsync(dir + "/nothing", default)));
        Assert.Equal(RemoteFileError.NotFound, await Fails(() => s.ListAsync(dir + "/nothing", 10, default)));
        Assert.Equal(RemoteFileError.NotADirectory, await Fails(() => s.ListAsync(dir + "/b.txt", 10, default)));
        Assert.Equal(RemoteFileError.NotFound, await Fails(() => s.DeleteFileAsync(dir + "/nothing", false, default)));

        Assert.Equal(RemoteFileError.NotEmpty, await Fails(() => s.DeleteDirectoryAsync(dir, default)));
        await s.DeleteFileAsync(dir + "/b.txt", false, default);
        await s.DeleteDirectoryAsync(dir, default);
        Assert.Null(await s.StatAsync(dir, false, default));
        Assert.Equal(RemoteFileError.Denied, await Fails(() => s.CreateDirectoryAsync("/root/nope", default)));
    }

    [Fact]
    public async Task A_list_stops_at_the_limit_and_says_so()
    {
        var (_, user, meta, hosts) = await SetupAsync();
        using var _h = hosts;
        await using var s = await OpenAsync(hosts, user, meta);
        var dir = NewDir();
        await s.CreateDirectoryAsync(dir, default);
        for (var i = 0; i < 5; i++) await Put(s, $"{dir}/f{i}", [1]);
        var some = await s.ListAsync(dir, 3, default);
        Assert.Equal(3, some.Entries.Count);
        Assert.True(some.Truncated);
        var all = await s.ListAsync(dir, 5, default);
        Assert.Equal(5, all.Entries.Count);
        Assert.False(all.Truncated);
    }

    [Fact]
    public async Task Links_are_links_and_a_rename_or_delete_of_a_link_never_touches_the_target()
    {
        var (_, user, meta, hosts) = await SetupAsync();
        using var _h = hosts;
        await using var s = await OpenAsync(hosts, user, meta);
        var dir = NewDir();
        await s.CreateDirectoryAsync(dir, default);
        await s.CreateDirectoryAsync(dir + "/folder", default);
        await Put(s, dir + "/target.txt", "hello"u8.ToArray());
        using (var raw = Raw())
        {
            raw.SymbolicLink(dir + "/target.txt", dir + "/to-file");
            raw.SymbolicLink(dir + "/folder", dir + "/to-folder");
            raw.SymbolicLink(dir + "/missing", dir + "/broken");
        }

        var byName = (await s.ListAsync(dir, 100, default)).Entries.ToDictionary(e => e.Name);
        Assert.Equal((RemoteKind.Link, RemoteKind.File), (byName["to-file"].Kind, byName["to-file"].Resolved!.Value));
        Assert.Equal((RemoteKind.Link, RemoteKind.Directory), (byName["to-folder"].Kind, byName["to-folder"].Resolved!.Value));
        Assert.Equal(RemoteKind.Link, byName["broken"].Kind);
        Assert.Null(byName["broken"].Resolved);
        Assert.True(byName["to-folder"].IsOpenable);

        // stat: lstat shows the link, stat the target; a broken link is a link for lstat and nothing for stat
        Assert.Equal(RemoteKind.Link, (await s.StatAsync(dir + "/to-file", false, default))!.Kind);
        Assert.Equal(RemoteKind.File, (await s.StatAsync(dir + "/to-file", true, default))!.Kind);
        Assert.Equal(RemoteKind.Link, (await s.StatAsync(dir + "/broken", false, default))!.Kind);
        Assert.Null(await s.StatAsync(dir + "/broken", true, default));
        Assert.Equal(RemoteKind.Directory, (await s.StatAsync(dir + "/folder", false, default))!.Kind);

        await s.RenameAsync(dir + "/to-file", dir + "/renamed-link", false, fromIsLink: true, default);
        Assert.Equal(RemoteKind.Link, (await s.StatAsync(dir + "/renamed-link", false, default))!.Kind);
        Assert.Equal(RemoteKind.File, (await s.StatAsync(dir + "/target.txt", false, default))!.Kind);   // the target stayed where it was
        Assert.Null(await s.StatAsync(dir + "/to-file", false, default));

        await s.DeleteFileAsync(dir + "/renamed-link", isLink: true, default);
        await s.DeleteFileAsync(dir + "/to-folder", isLink: true, default);
        await s.DeleteFileAsync(dir + "/broken", isLink: true, default);
        Assert.Equal("hello"u8.ToArray(), await Get(s, dir + "/target.txt"));
        Assert.Equal(RemoteKind.Directory, (await s.StatAsync(dir + "/folder", false, default))!.Kind);
        Assert.Equal(2, (await s.ListAsync(dir, 100, default)).Entries.Count);
        // no pipe, device or folder is opened as a file
        Assert.Equal(RemoteFileError.Failed, await Fails(() => s.OpenReadAsync(dir + "/folder", default)));
    }

    [Fact]
    public async Task Renaming_a_link_over_a_link_with_overwrite_removes_the_link_and_never_its_target()
    {
        var (_, user, meta, hosts) = await SetupAsync();
        using var _h = hosts;
        await using var s = await OpenAsync(hosts, user, meta);
        var dir = NewDir();
        await s.CreateDirectoryAsync(dir, default);
        await Put(s, dir + "/keep.txt", "keep"u8.ToArray());
        await Put(s, dir + "/other.txt", "other"u8.ToArray());
        using (var raw = Raw())
        {
            raw.SymbolicLink(dir + "/keep.txt", dir + "/at-destination");
            raw.SymbolicLink(dir + "/other.txt", dir + "/moving");
        }
        await s.RenameAsync(dir + "/moving", dir + "/at-destination", true, fromIsLink: true, default);
        Assert.Equal("keep"u8.ToArray(), await Get(s, dir + "/keep.txt"));                                  // the target of the replaced link is untouched
        Assert.Equal(RemoteKind.Link, (await s.StatAsync(dir + "/at-destination", false, default))!.Kind);
        Assert.Equal(RemoteKind.File, (await s.StatAsync(dir + "/at-destination", true, default))!.Kind);
        Assert.Equal("other"u8.ToArray(), await Get(s, dir + "/at-destination"));                            // it now points where the moved link pointed
        Assert.Null(await s.StatAsync(dir + "/moving", false, default));
    }

    [Fact]
    public async Task Paths_that_leave_the_place_or_break_the_rules_are_refused_before_they_reach_the_server()
    {
        var (_, user, meta, hosts) = await SetupAsync();
        using var _h = hosts;
        await using var s = await OpenAsync(hosts, user, meta);
        foreach (var bad in new[] { "/config/../etc/passwd", "../x", "relative/path", "/config/\0x", "/config/a\nb", "/.." })
        {
            Assert.Equal(RemoteFileError.Failed, await Fails(() => s.OpenReadAsync(bad, default)));
            Assert.Equal(RemoteFileError.Failed, await Fails(() => s.ListAsync(bad, 10, default)));
            Assert.Equal(RemoteFileError.Failed, await Fails(() => s.StatAsync(bad, true, default)));
            Assert.Equal(RemoteFileError.Failed, await Fails(() => s.CreateAsync(bad, default)));
            Assert.Equal(RemoteFileError.Failed, await Fails(() => s.DeleteFileAsync(bad, false, default)));
            Assert.Equal(RemoteFileError.Failed, await Fails(() => s.RenameAsync("/config/ok", bad, false, false, default)));
        }
        // "~" is the home folder of the login
        Assert.Equal("/config", (await s.StatAsync("~", true, default))!.Path);
        Assert.NotEmpty((await s.ListAsync("~", 1000, default)).Entries);
    }

    // ---- pool

    [Fact]
    public async Task Overlapping_requests_share_the_one_connection_in_turn_and_none_fails_or_logs_on_again()
    {
        var (vault, user, meta, hosts) = await SetupAsync();
        using var _h = hosts;
        var id = meta.Id.ToString();
        var reads = vault.SecretReads;
        var first = (await hosts.OpenAsync(user, id, null, null, default)).Session;
        // more requests than the limit of four arrive while the first one holds the connection (a folder of pictures asks for thumbnails at once)
        var others = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            await using var s = (await hosts.OpenAsync(user, id, null, null, default)).Session;
            return await s.StatAsync("/", true, default);
        })).ToList();
        await Task.Delay(300);
        Assert.All(others, t => Assert.False(t.IsCompleted));
        Assert.NotNull(await first.StatAsync("/", true, default));
        await first.DisposeAsync();
        Assert.All(await Task.WhenAll(others).WaitAsync(TimeSpan.FromSeconds(60)), Assert.NotNull);
        Assert.Equal(reads + 1, vault.SecretReads);                   // one logon only: the secret was read once

        // another person's pool is their own
        var other = Guid.NewGuid();
        Assert.Empty(await hosts.PlacesAsync(other, default));
    }

    [Fact]
    public async Task A_place_stays_usable_while_a_long_job_holds_its_first_connection()
    {
        var (vault, user, meta, hosts) = await SetupAsync();
        using var _h = hosts;
        var id = meta.Id.ToString();
        await using var job = (await hosts.OpenAsync(user, id, null, null, default)).Session;          // held to the end, as by a copy of thousands of files
        var started = System.Diagnostics.Stopwatch.StartNew();
        await using (var look = (await hosts.OpenAsync(user, id, null, null, default)).Session) Assert.NotNull(await look.StatAsync("/", true, default));
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(20), started.Elapsed.ToString());
        var reads = vault.SecretReads;
        for (var i = 0; i < 3; i++) await using (var look = (await hosts.OpenAsync(user, id, null, null, default)).Session) Assert.NotNull(await look.StatAsync("/", true, default));
        Assert.Equal(reads, vault.SecretReads);                       // the second connection is kept and taken at once, no logon for each step
        Assert.NotNull(await job.StatAsync("/", true, default));
    }

    [Fact]
    public async Task A_typed_password_that_was_not_remembered_serves_the_requests_that_overlap_it()
    {
        Assert.SkipWhen(fx.Server is null, "no Docker");
        using var probe = new TcpProbe(Server.Port);
        var vault = new FakeFileConnections();
        var user = Guid.NewGuid();
        var meta = vault.Add(user, "127.0.0.1", probe.Port, ThrowawaySshServer.User, null);
        using var hosts = new SftpHostFiles(vault, Quiet);
        var id = meta.Id.ToString();
        var first = (await hosts.OpenAsync(user, id, new PlaceLogon(null, Server.Password, false), null, default)).Session;
        var overlapping = Enumerable.Range(0, 5).Select(_ => Task.Run(async () =>
        {
            await using var s = (await hosts.OpenAsync(user, id, null, null, default)).Session;      // no password to hand: it must not need one
            return await s.StatAsync("/", true, default);
        })).ToList();
        await first.DisposeAsync();
        Assert.All(await Task.WhenAll(overlapping).WaitAsync(TimeSpan.FromSeconds(60)), Assert.NotNull);
        Assert.Equal(1, probe.Made);                                   // one logon for all of them
    }

    [Fact]
    public async Task A_connection_that_logged_on_is_closed_when_the_request_is_cancelled_while_the_logon_is_kept()
    {
        Assert.SkipWhen(fx.Server is null, "no Docker");
        using var probe = new TcpProbe(Server.Port);
        var vault = new FakeFileConnections { SaveLogonThrows = new OperationCanceledException() };
        var user = Guid.NewGuid();
        var meta = vault.Add(user, "127.0.0.1", probe.Port, ThrowawaySshServer.User, null);
        using var hosts = new SftpHostFiles(vault, Quiet);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hosts.OpenAsync(user, meta.Id.ToString(), new PlaceLogon(null, Server.Password, true), null, default));
        Assert.Equal(1, probe.Made);                                   // the logon did happen
        await Eventually(() => probe.Open == 0);                       // and the connection did not stay open on the machine
        // the slot is free again: a later request logs on normally
        vault.SaveLogonThrows = null;
        await using var s = (await hosts.OpenAsync(user, meta.Id.ToString(), new PlaceLogon(null, Server.Password, true), null, default)).Session;
        Assert.NotNull(await s.StatAsync("/", true, default));
    }

    private static async Task Eventually(Func<bool> done)
    {
        for (var i = 0; i < 300 && !done(); i++) await Task.Delay(20);
        Assert.True(done());
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task A_remembered_password_that_failed_is_not_sent_again_until_a_typed_one_works()
    {
        var (vault, user, meta, setup) = await SetupAsync("stale-pw-made-up");
        setup.Dispose();
        var clock = new Clock();
        using var hosts = new SftpHostFiles(vault, Quiet, clock);
        var id = meta.Id.ToString();
        var reads = vault.SecretReads;
        Assert.Equal("password_required", (await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(user, id, null, null, default))).Code);
        Assert.Equal(reads + 1, vault.SecretReads);                    // this one went to the machine
        for (var i = 0; i < 3; i++)                                    // the usage door, thumbnails and downloads ask quietly: no more attempts with the stale password
        {
            Assert.Equal("password_required", (await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(user, id, null, null, default))).Code);
            Assert.Null(await hosts.UsageAsync(user, id, default));
        }
        Assert.Equal(reads + 1, vault.SecretReads);
        Assert.Equal("stale-pw-made-up", (await vault.SecretAsync(user, meta.Id, default))!.Password);   // never deleted by the engine

        // a typed password that is wrong keeps it so; one that works (and is remembered) ends it
        Assert.Equal("logon_failed", (await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(user, id, new PlaceLogon(null, "wrong-pw-made-up-9", false), null, default))).Code);
        Assert.Equal("password_required", (await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(user, id, null, null, default))).Code);
        await (await hosts.OpenAsync(user, id, new PlaceLogon(null, Server.Password, true), null, default)).Session.DisposeAsync();
        clock.Now += SessionPool.IdleLimit + TimeSpan.FromSeconds(1);     // the pooled connection is gone: a quiet open must log on by itself again
        var before = vault.SecretReads;
        await using var quiet = (await hosts.OpenAsync(user, id, null, null, default)).Session;
        Assert.Equal(before + 1, vault.SecretReads);
        Assert.NotNull(await quiet.StatAsync("/", true, default));
    }

    [Fact]
    public async Task A_typed_password_always_logs_on_afresh_checks_the_password_honours_remember_and_replaces_the_idle_connection()
    {
        Assert.SkipWhen(fx.Server is null, "no Docker");
        using var probe = new TcpProbe(Server.Port);
        var vault = new FakeFileConnections();
        var user = Guid.NewGuid();
        var meta = vault.Add(user, "127.0.0.1", probe.Port, ThrowawaySshServer.User, new ConnectionSecret(Server.Password));
        using var hosts = new SftpHostFiles(vault, Quiet);
        var id = meta.Id.ToString();
        await (await hosts.OpenAsync(user, id, null, null, default)).Session.DisposeAsync();      // an idle connection of the key is pooled
        Assert.Equal(1, probe.Made);

        // a wrong typed password is NOT accepted because a connection happens to be idle
        Assert.Equal("logon_failed", (await Assert.ThrowsAsync<PlaceProblem>(() => hosts.OpenAsync(user, id, new PlaceLogon(null, "wrong-pw-made-up-9", false), null, default))).Code);
        Assert.Equal(2, probe.Made);
        await (await hosts.OpenAsync(user, id, null, null, default)).Session.DisposeAsync();      // the idle one is still there and still good
        Assert.Equal(2, probe.Made);
        Assert.Equal(1, await probe.OpenSettledAsync(1));   // the failed logon's connection is closed (seen by the probe a moment later)

        // a right one logs on afresh, is remembered when asked, and the new connection takes the place of the idle one
        await (await hosts.OpenAsync(user, id, new PlaceLogon(null, Server.Password, true), null, default)).Session.DisposeAsync();
        Assert.Equal(3, probe.Made);
        Assert.Equal(Server.Password, Assert.Single(vault.Logons).Remembered);
        await Eventually(() => probe.Open == 1);
        await (await hosts.OpenAsync(user, id, null, null, default)).Session.DisposeAsync();
        Assert.Equal(3, probe.Made);
    }

    [Fact]
    public async Task A_stream_that_is_still_open_keeps_the_connection_until_it_is_closed()
    {
        var (vault, user, meta, hosts) = await SetupAsync();
        using var _h = hosts;
        var id = meta.Id.ToString();
        var session = (await hosts.OpenAsync(user, id, null, null, default)).Session;
        var dir = NewDir();
        await session.CreateDirectoryAsync(dir, default);
        await Put(session, dir + "/f", new byte[100_000]);
        var stream = await session.OpenReadAsync(dir + "/f", default);
        await session.DisposeAsync();                                   // the lease is given back, the stream is not finished
        var buffer = new byte[100_000];
        var total = 0;
        int n;
        while ((n = await stream.ReadAsync(buffer.AsMemory(total), default)) > 0) total += n;
        Assert.Equal(100_000, total);
        await stream.DisposeAsync();
        var reads = vault.SecretReads;
        await using var again = (await hosts.OpenAsync(user, id, null, null, default)).Session;      // now it is in the pool again
        Assert.Equal(reads, vault.SecretReads);
        Assert.Equal(RemoteFileError.Closed, await Fails(async () => { await session.ListAsync(dir, 1, default); }));   // a disposed session is closed to its caller
        await again.DeleteFileAsync(dir + "/f", false, default);
        await again.DeleteDirectoryAsync(dir, default);
    }

    // ---- usage

    [Fact]
    public async Task Used_space_comes_from_statvfs_and_asks_no_question()
    {
        var (_, user, meta, hosts) = await SetupAsync();
        using var _h = hosts;
        var usage = await hosts.UsageAsync(user, meta.Id.ToString(), default);
        Assert.NotNull(usage);
        Assert.True(usage!.TotalBytes > 0 && usage.FreeBytes is >= 0 && usage.FreeBytes <= usage.TotalBytes);

        // a key that changed, or a password that is missing: no answer, and no question
        var vault = new FakeFileConnections();
        var u = Guid.NewGuid();
        var changed = vault.Add(u, "127.0.0.1", Server.Port, ThrowawaySshServer.User, new ConnectionSecret(Server.Password), algorithm: "ssh-ed25519", fingerprint: "SHA256:an-older-key-made-up");
        var noPassword = vault.Add(u, "127.0.0.1", Server.Port, ThrowawaySshServer.User, null);
        using var fresh = new SftpHostFiles(vault, Quiet);
        Assert.Null(await fresh.UsageAsync(u, changed.Id.ToString(), default));
        Assert.Null(await fresh.UsageAsync(u, noPassword.Id.ToString(), default));
    }

}

/// <summary>A TCP relay between the engine and the throwaway server that counts the connections: how many were made and how many are still open (the client side has not closed). It shows what a test cannot see from the engine: a logon that was made, a connection that was closed.</summary>
internal sealed class TcpProbe : IDisposable
{
    private readonly System.Net.Sockets.TcpListener _listener = new(System.Net.IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private int _made, _open;

    public int Port => ((System.Net.IPEndPoint)_listener.LocalEndpoint).Port;
    public int Made => Volatile.Read(ref _made);
    public int Open => Volatile.Read(ref _open);
    /// <summary>The open count once closing connections have been seen (a closed client reaches the probe a moment later); waits at most 3 s for <paramref name="expected"/>.</summary>
    public async Task<int> OpenSettledAsync(int expected)
    {
        for (var i = 0; i < 60 && Open != expected; i++) await Task.Delay(50);
        return Open;
    }

    public TcpProbe(int upstreamPort)
    {
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                System.Net.Sockets.TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_stop.Token); } catch { return; }
                _ = Task.Run(() => Relay(client, upstreamPort));
            }
        });
    }

    private async Task Relay(System.Net.Sockets.TcpClient client, int upstreamPort)
    {
        Interlocked.Increment(ref _made);
        Interlocked.Increment(ref _open);
        using var c = client;
        using var up = new System.Net.Sockets.TcpClient();
        try
        {
            await up.ConnectAsync(System.Net.IPAddress.Loopback, upstreamPort, _stop.Token);
            var a = c.GetStream();
            var b = up.GetStream();
            // the connection is over as soon as the CLIENT side ends
            var toServer = a.CopyToAsync(b, _stop.Token);
            var toClient = b.CopyToAsync(a, _stop.Token);
            await Task.WhenAny(toServer, toClient);
        }
        catch { /* the relay ends with the test */ }
        finally { Interlocked.Decrement(ref _open); }
    }

    public void Dispose() { _stop.Cancel(); _listener.Stop(); }
}
