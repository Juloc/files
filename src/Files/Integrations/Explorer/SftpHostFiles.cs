using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Files.Explorer;

/// <summary>What the check of a host key decided: trust it (and save it when the person just confirmed it), or refuse it with the problem the page shows.</summary>
public sealed record HostKeyDecision(bool Trust, bool Save, PlaceProblem? Problem, string Algorithm, string Fingerprint);

/// <summary>
/// The host key rule (decisions 7 and 70, changed by 70): trust on first use. A machine with no saved key is trusted and its key is saved (no question); the saved key again is trusted; a DIFFERENT key stops the opening with <c>host_key_changed</c> (with the known
/// fingerprint) and is trusted, and saved, only when the person confirmed exactly THIS key (<c>acceptHostKey</c> is its id). The check runs before any password is sent. <c>host_key_new</c> is no longer raised.
/// </summary>
public static class SftpHostKeys
{
    /// <summary>The id of a key that the page passes back as <c>acceptHostKey</c>: the algorithm and the fingerprint, so a confirmation fits one key only.</summary>
    public static string KeyId(string algorithm, string fingerprint) => algorithm + " " + fingerprint;

    public static HostKeyDecision Decide(string? knownAlgorithm, string? knownFingerprint, string algorithm, string fingerprint, string? acceptHostKey)
    {
        var known = !string.IsNullOrEmpty(knownAlgorithm) && !string.IsNullOrEmpty(knownFingerprint);
        if (!known) return new(true, true, null, algorithm, fingerprint);       // first use: trust and save
        if (string.Equals(knownAlgorithm, algorithm, StringComparison.Ordinal) && string.Equals(knownFingerprint, fingerprint, StringComparison.Ordinal)) return new(true, false, null, algorithm, fingerprint);
        var id = KeyId(algorithm, fingerprint);
        if (acceptHostKey is not null && string.Equals(acceptHostKey, id, StringComparison.Ordinal)) return new(true, true, null, algorithm, fingerprint);
        var detail = new Dictionary<string, string> { ["key"] = id, ["fingerprint"] = fingerprint, ["algorithm"] = algorithm, ["known"] = knownFingerprint! };
        return new(false, false, new PlaceProblem("host_key_changed", "The key of the machine has changed.", detail), algorithm, fingerprint);
    }
}

/// <summary>
/// THE ENGINE of the machine places (decisions 7, 64 and 67): <see cref="IHostFiles"/> over SFTP with SSH.NET. The connections of a person come from <see cref="IFileConnections"/> (the JulOS vault; Files keeps no secret). <see cref="OpenAsync"/> checks that the
/// connection is the CALLER's (a connection of another person is <c>connection_not_found</c>), checks the host key before any password leaves (trust on first use, decision 70), logs on with the secret of the vault or with the password typed for this one attempt (never kept: not in a field,
/// a log, an exception or the history), and keeps the connection in a pool (<see cref="SessionPool"/>: at most four per person, 60 seconds idle). Used space only where the server offers statvfs@openssh.com.
/// </summary>
public sealed class SftpHostFiles(IFileConnections connections, ILogger<SftpHostFiles> log, TimeProvider? time = null) : IHostFiles, IDisposable
{
    /// <summary>The time a connect may take (TCP, key exchange and logon together).</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(120);

    private readonly SessionPool _pool = new(time);

    public async Task<IReadOnlyList<FilePlace>> PlacesAsync(Guid userId, CancellationToken ct) =>
        (await connections.ListAsync(userId, ct)).Select(c => new FilePlace(c.Id.ToString("D"), c.Name)).ToList();

    public async Task<OpenedPlace> OpenAsync(Guid userId, string placeId, PlaceLogon? logon, string? acceptHostKey, CancellationToken ct)
    {
        var meta = await FindAsync(userId, placeId, ct);
        var place = new FilePlace(meta.Id.ToString("D"), meta.Name);
        var key = PoolKey(meta);
        if (_pool.Take(userId, key) is SftpLink pooled) return new(place, new SftpFileSession(pooled, _pool));

        _pool.Reserve(userId);
        SftpLink link;
        try { link = await ConnectAsync(userId, meta, logon, acceptHostKey, ct); }
        catch { _pool.Cancel(userId); throw; }
        _pool.Add(userId, key, link);
        return new(place, new SftpFileSession(link, _pool));
    }

    public async Task<PlaceUsage?> UsageAsync(Guid userId, string placeId, CancellationToken ct)
    {
        // no question to the person: a place that needs a password, a key to confirm or a new logon that fails is simply "unknown"
        try
        {
            var opened = await OpenAsync(userId, placeId, null, null, ct);
            await using var session = (SftpFileSession)opened.Session;
            return await session.UsageAsync(ct);
        }
        catch (PlaceProblem) { return null; }
    }

    private async Task<ConnectionMeta> FindAsync(Guid userId, string placeId, CancellationToken ct)
    {
        if (!Guid.TryParse(placeId, out var id)) throw new PlaceProblem("connection_not_found", "No such place.");
        // the list of THIS person: another person's connection is not in it, and that is all the caller learns
        var meta = (await connections.ListAsync(userId, ct)).FirstOrDefault(c => c.Id == id);
        return meta ?? throw new PlaceProblem("connection_not_found", "No such place.");
    }

    /// <summary>A connection whose address, port, login or kind of logon was edited is another connection for the pool: its old session is not reused.</summary>
    private static string PoolKey(ConnectionMeta m) => string.Join('|', m.Id.ToString("N"), m.Address, m.Port, m.Login, m.AuthKind);

    private async Task<SftpLink> ConnectAsync(Guid userId, ConnectionMeta meta, PlaceLogon? logon, string? acceptHostKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(meta.Address) || meta.Address.Any(char.IsControl) || meta.Port is < 1 or > 65535)
            throw new PlaceProblem("unreachable", "The address of the machine is not usable.");
        // the user name typed for this opening wins over the one of the connection; with neither the page asks for user name and password (decision 69)
        var login = !string.IsNullOrEmpty(logon?.Login) ? logon.Login : meta.Login;
        if (string.IsNullOrEmpty(login)) throw new PlaceProblem("login_required", "A user name and a password are needed.");
        if (login.Length > 64 || login.StartsWith('-') || login.Any(char.IsControl)) throw new PlaceProblem("logon_failed", "The logon failed.");

        var secret = await connections.SecretAsync(userId, meta.Id, ct);
        var methods = new List<AuthenticationMethod>();
        byte[]? passwordBytes = null;
        var typed = false;
        try
        {
            if (meta.AuthKind == ConnectionAuth.Key)
            {
                if (string.IsNullOrEmpty(secret?.PrivateKey)) throw new PlaceProblem("logon_failed", "The logon failed.");
                try
                {
                    using var keyStream = new MemoryStream(Encoding.UTF8.GetBytes(secret.PrivateKey));
                    methods.Add(new PrivateKeyAuthenticationMethod(login, new PrivateKeyFile(keyStream, string.IsNullOrEmpty(secret.Passphrase) ? null : secret.Passphrase)));
                }
                catch (Exception e) when (e is SshException or ArgumentException or NotSupportedException or IOException or FormatException or InvalidOperationException)
                {
                    throw new PlaceProblem("logon_failed", "The logon failed.");
                }
            }
            else
            {
                // the password typed for this attempt is the person's deliberate act and wins over the vault's (a changed password then still works); without either the page asks
                typed = !string.IsNullOrEmpty(logon?.Password);
                var password = typed ? logon!.Password : secret?.Password;
                if (string.IsNullOrEmpty(password)) throw new PlaceProblem("password_required", "A password is needed.");
                passwordBytes = Encoding.UTF8.GetBytes(password);
                methods.Add(new PasswordAuthenticationMethod(login, passwordBytes));
                var answered = false;
                var interactive = new KeyboardInteractiveAuthenticationMethod(login);
                interactive.AuthenticationPrompt += (_, e) =>
                {
                    if (answered) return;
                    answered = true;
                    foreach (var p in e.Prompts) p.Response = password;
                };
                methods.Add(interactive);
            }

            var info = new Renci.SshNet.ConnectionInfo(meta.Address, meta.Port, login, methods.ToArray()) { Timeout = ConnectTimeout };
            var client = new SftpClient(info) { OperationTimeout = OperationTimeout };
            HostKeyDecision? decision = null;
            client.HostKeyReceived += (_, e) =>
            {
                decision = SftpHostKeys.Decide(meta.HostKeyAlgorithm, meta.HostKeyFingerprint, e.HostKeyName, "SHA256:" + e.FingerPrintSHA256, acceptHostKey);
                e.CanTrust = decision.Trust;
            };

            try { await client.ConnectAsync(ct); }
            catch (Exception e)
            {
                client.Dispose();
                if (e is OperationCanceledException && ct.IsCancellationRequested) throw;
                // a key that was just confirmed is kept even when the logon then fails: the person is not asked about it twice
                await SaveKeyAsync(userId, meta, decision, ct);
                throw Problem(meta, decision, e, rememberedPassword: meta.AuthKind == ConnectionAuth.Password && !typed);
            }
            await SaveKeyAsync(userId, meta, decision, ct);
            var home = RemotePath.Normalize(client.WorkingDirectory, null) is { Length: > 0 } h ? h : "/";
            return new SftpLink(client, home);
        }
        finally
        {
            if (passwordBytes is not null) CryptographicOperations.ZeroMemory(passwordBytes);
        }
    }

    private async Task SaveKeyAsync(Guid userId, ConnectionMeta meta, HostKeyDecision? decision, CancellationToken ct)
    {
        if (decision is not { Trust: true, Save: true }) return;
        // when the vault cannot keep it the session still works; the person is asked again next time
        try { await connections.SaveHostKeyAsync(userId, meta.Id, decision.Algorithm, decision.Fingerprint, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("The host key of {Connection} could not be saved ({Type})", meta.Id, e.GetType().Name); }
    }

    /// <summary>A password that was remembered and now fails is NOT deleted: the page is asked for a new one (<c>password_required</c>); a password typed just now that fails is <c>logon_failed</c>.</summary>
    private PlaceProblem Problem(ConnectionMeta meta, HostKeyDecision? decision, Exception e, bool rememberedPassword)
    {
        if (decision?.Problem is { } p) return p;
        var code = e switch
        {
            SshAuthenticationException => rememberedPassword ? "password_required" : "logon_failed",
            SshOperationTimeoutException or TimeoutException => "timeout",
            OperationCanceledException => "timeout",
            SocketException or SshConnectionException => "unreachable",
            SshException => "sftp_unavailable",
            _ => "unreachable",
        };
        // the type of the failure and the connection, never the words of the library (and never a secret)
        log.LogWarning("SFTP place {Connection} could not be opened: {Code} ({Type})", meta.Id, code, e.GetType().Name);
        return new PlaceProblem(code, code switch
        {
            "logon_failed" => "The logon failed.",
            "password_required" => "A password is needed.",
            "timeout" => "The machine did not answer in time.",
            "sftp_unavailable" => "The machine offers no file transfer.",
            _ => "The machine cannot be reached.",
        });
    }

    public void Dispose() => _pool.Dispose();
}
