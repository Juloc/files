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
/// THE ENGINE of the machine places (decisions 7, 64 and 67): <see cref="IHostFiles"/> over SFTP with SSH.NET. The connections of a person come from <see cref="IFileConnections"/> (the JulOS vault for JulOS hosts; an own machine's password is sealed in Files' own column, decision 69). <see cref="OpenAsync"/> checks that the
/// connection is the CALLER's (a connection of another person is <c>connection_not_found</c>), checks the host key before any password leaves (trust on first use, decision 70), logs on with the secret of the vault or with the password typed for this one attempt (never kept: not in a field,
/// a log, an exception or the history), and keeps the connection in a pool (<see cref="SessionPool"/>: ONE connection per person, place and logon that overlapping requests take in turn, a second and a third while something long holds it, at most four per person and machine, 60 seconds idle).
/// Used space only where the server offers statvfs@openssh.com.
/// </summary>
public sealed class SftpHostFiles(IFileConnections connections, ILogger<SftpHostFiles> log, TimeProvider? time = null) : IHostFiles, IDisposable
{
    /// <summary>The time a connect may take (TCP, key exchange and logon together).</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(120);

    private readonly SessionPool _pool = new(time);

    /// <summary>The places (per person) whose REMEMBERED password was refused by the machine; kept in memory only, until a password typed by the person works. The stored secret itself is never deleted.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid User, string Place), bool> _failedSecrets = new();

    public async Task<IReadOnlyList<FilePlace>> PlacesAsync(Guid userId, CancellationToken ct) =>
        (await connections.ListAsync(userId, ct)).Select(PlaceOf).ToList();

    private static FilePlace PlaceOf(ConnectionMeta m) => new(m.PlaceId, m.Name, false, m.Sub, Access: !m.HasRow ? null : m.ReadOnly ? FilePlace.Reads : FilePlace.Writes);

    public async Task<OpenedPlace> OpenAsync(Guid userId, string placeId, PlaceLogon? logon, string? acceptHostKey, CancellationToken ct)
    {
        var meta = AtTyped(await FindAsync(userId, placeId, ct), logon);
        if (logon?.ReadOnly is { } only) meta = meta with { ReadOnly = only, NewReadOnly = only };
        var place = PlaceOf(meta) with { Access = meta.ReadOnly ? FilePlace.Reads : FilePlace.Writes };
        // the user name typed for this opening wins over the one known (a session is pooled under the one it logged on with)
        var login = !string.IsNullOrEmpty(logon?.Login) ? logon.Login : meta.Login;
        var key = PoolKey(meta, login);
        var typed = !string.IsNullOrEmpty(logon?.Password);
        var (ticket, spare) = await TurnAsync(userId, meta.PlaceId, key, logon, ct);
        if (spare)
        {
            try { return new(place, new SftpFileSession(await MakeAsync(ticket), _pool)); }
            catch (PlaceProblem) { /* no second connection (the password was not remembered, or the machine takes only one): the turn at the first one is waited for, as ever */ }
            ticket = await _pool.AcquireAsync(userId, meta.PlaceId, key, ct);
        }
        // a password typed for this attempt is always checked by a fresh logon (it must be right, and "remember" must be honoured); the fresh connection then replaces the idle one
        if (ticket.Session is SftpLink pooled && !typed) return new(place, new SftpFileSession(pooled, _pool));
        return new(place, new SftpFileSession(await MakeAsync(ticket), _pool));

        async Task<SftpLink> MakeAsync(SessionPool.Ticket turn)
        {
            SftpLink link;
            try
            {
                // a remembered password that has just failed is not sent again until the person types one that works (decision 68 h)
                if (logon is null && _failedSecrets.ContainsKey((userId, meta.PlaceId))) throw new PlaceProblem("password_required", "A password is needed.");
                link = await ConnectAsync(userId, meta, logon, acceptHostKey, ct);
            }
            catch { _pool.Cancel(turn); throw; }
            _pool.Add(turn, link);
            return link;
        }
    }

    /// <summary>How long a request waits for the first connection before a second one is made: longer than any listing, shorter than a person's patience.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1.5);

    /// <summary>
    /// The turn at a connection. Overlapping requests of one person and place take the first connection in turn, without a second logon (decision 68 g); but what holds it for long (a copy of thousands of files, a large download, a film) must not
    /// block the place until it is done: then a second and a third connection serve the rest (decision 134), logged on with what is remembered. Never for a logon typed just now.
    /// </summary>
    private async Task<(SessionPool.Ticket Ticket, bool Spare)> TurnAsync(Guid userId, string machine, string key, PlaceLogon? logon, CancellationToken ct)
    {
        if (logon is not null) return (await _pool.AcquireAsync(userId, machine, key, ct), false);
        string[] keys = [key, key + "|2", key + "|3"];
        if (_pool.TryFree(userId, keys) is { } free) return (free, false);
        try { return (await _pool.AcquireAsync(userId, machine, key, ct, Patience), false); }
        catch (PlaceProblem e) when (e.Code == "too_many_sessions") { /* something long holds it */ }
        if (_pool.TryFree(userId, keys) is { } now) return (now, false);
        foreach (var other in keys[1..])
            if (!_pool.Has(userId, other)) return (await _pool.AcquireAsync(userId, machine, other, ct), true);
        return (await _pool.AcquireAsync(userId, machine, key, ct), false);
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
        if (string.IsNullOrEmpty(placeId) || placeId.Length > 64) throw new PlaceProblem("connection_not_found", "No such place.");
        // the list of THIS person: another person's connection (or host) is not in it, and that is all the caller learns
        var meta = (await connections.ListAsync(userId, ct)).FirstOrDefault(c => string.Equals(c.PlaceId, placeId, StringComparison.OrdinalIgnoreCase));
        return meta ?? throw new PlaceProblem("connection_not_found", "No such place.");
    }

    /// <summary>
    /// The machine at the address the person typed for it (decision 137): only a JulOS host, only with a typed password (a remembered one is never sent to a new address), and with no known key, because it is another machine for all we know (its first key is trusted, decision 70).
    /// </summary>
    public static ConnectionMeta AtTyped(ConnectionMeta meta, PlaceLogon? logon)
    {
        if (meta.HostId is null || string.IsNullOrEmpty(logon?.Address)) return meta;
        var (host, port) = Files.Connections.MachineInput.SplitPort(logon.Address);
        if (port is null || !Files.Connections.ConnectionInput.ValidAddress(host)) throw new PlaceProblem("unreachable", "The address is not usable.", AskAddress);
        if (string.Equals(host, meta.Address, StringComparison.OrdinalIgnoreCase) && port == meta.Port) return meta;
        if (string.IsNullOrEmpty(logon.Password)) throw new PlaceProblem("login_required", "A new address needs a typed password.", AskAddress);
        return meta with { Address = host, Port = port.Value, AddressTyped = true, NewAddress = true, HostKeyAlgorithm = null, HostKeyFingerprint = null };
    }

    /// <summary>What a problem carries when the page should ask for the address too. It names no address.</summary>
    private static readonly IReadOnlyDictionary<string, string> AskAddress = new Dictionary<string, string> { ["address"] = "ask" };

    /// <summary>Whether the page should ask where a JulOS host is: its name is not found on Files' network, or the address was typed before. An own machine has nothing but its typed address.</summary>
    private static async Task<IReadOnlyDictionary<string, string>?> AddressAsync(ConnectionMeta meta, CancellationToken ct)
    {
        if (meta.HostId is null) return null;
        if (meta.AddressTyped) return AskAddress;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(3));
        try { return (await System.Net.Dns.GetHostAddressesAsync(meta.Address, limit.Token)).Length > 0 ? null : AskAddress; }
        catch (SocketException) { return AskAddress; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return AskAddress; }
    }

    /// <summary>A connection whose address, port, login or kind of logon was edited is another connection for the pool: its old session is not reused. The place id is stable from the first logon on (a JulOS host gets its row then).</summary>
    private static string PoolKey(ConnectionMeta m, string login) => string.Join('|', m.PlaceId, m.Address, m.Port, login, m.AuthKind);

    private async Task<SftpLink> ConnectAsync(Guid userId, ConnectionMeta meta, PlaceLogon? logon, string? acceptHostKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(meta.Address) || meta.Address.Any(char.IsControl) || meta.Port is < 1 or > 65535)
            throw new PlaceProblem("unreachable", "The address of the machine is not usable.");
        // the user name typed for this opening wins over the one of the connection; with neither the page asks for user name and password (decision 69)
        var login = !string.IsNullOrEmpty(logon?.Login) ? logon.Login : meta.Login;
        if (string.IsNullOrEmpty(login)) throw new PlaceProblem("login_required", "A user name and a password are needed.", meta.AddressTyped ? null : await AddressAsync(meta, ct));
        if (login.Length > 64 || login.StartsWith('-') || login.Any(char.IsControl)) throw new PlaceProblem("logon_failed", "The logon failed.");

        // a JulOS host that was never logged on to has no row and so no secret
        var secret = meta.HasRow ? await connections.SecretAsync(userId, meta.RowId ?? meta.Id, ct) : null;
        var methods = new List<AuthenticationMethod>();
        byte[]? passwordBytes = null;
        PrivateKeyFile? keyFile = null;
        var handedOver = false;
        var typed = false;
        try
        {
            if (meta.AuthKind == ConnectionAuth.Key)
            {
                if (string.IsNullOrEmpty(secret?.PrivateKey)) throw new PlaceProblem("logon_failed", "The logon failed.");
                try
                {
                    using var keyStream = new MemoryStream(Encoding.UTF8.GetBytes(secret.PrivateKey));
                    keyFile = new PrivateKeyFile(keyStream, string.IsNullOrEmpty(secret.Passphrase) ? null : secret.Passphrase);
                    methods.Add(new PrivateKeyAuthenticationMethod(login, keyFile));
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
                // the machine refused the password that was REMEMBERED: it is not sent again until the person types one (the stored one is never deleted)
                if (e is SshAuthenticationException && decision?.Problem is null && meta.AuthKind == ConnectionAuth.Password && !typed) _failedSecrets[(userId, meta.PlaceId)] = true;
                // a key that was just saved or confirmed is kept even when the logon then fails: the person is not asked about it twice (a JulOS host without a row waits for its first logon)
                if (meta is { HasRow: true, NewAddress: false }) await SaveKeyAsync(userId, meta, decision, ct);
                var problem = Problem(meta, decision, e, rememberedPassword: meta.AuthKind == ConnectionAuth.Password && !typed);
                throw problem.Code is "unreachable" or "timeout" && await AddressAsync(meta, ct) is { } ask ? new PlaceProblem(problem.Code, problem.Message, ask) : problem;
            }
            // from here on the connection is made and logged on: whatever goes wrong now (the store failing, the request being cancelled) closes it before the exception leaves, or nobody would
            try
            {
                // a new address is kept first (it drops the key of the old one), then the key found there
                await SaveLogonAsync(userId, meta, login, logon, typed, decision, ct);
                if (meta.HasRow) await SaveKeyAsync(userId, meta, decision, ct);
                var home = RemotePath.Normalize(client.WorkingDirectory, null) is { Length: > 0 } h ? h : "/";
                if (typed) _failedSecrets.TryRemove((userId, meta.PlaceId), out _);
                var link = new SftpLink(client, home, keyFile);
                handedOver = true;
                return link;
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
        finally
        {
            if (passwordBytes is not null) CryptographicOperations.ZeroMemory(passwordBytes);
            if (!handedOver) keyFile?.Dispose();
        }
    }

    /// <summary>
    /// After a good logon: the row of a JulOS host that has none is made (with the host key), a new user name is kept, and with "remember" the typed password goes where the mode keeps it. The session works even when this fails (it is logged by type only).
    /// </summary>
    private async Task SaveLogonAsync(Guid userId, ConnectionMeta meta, string login, PlaceLogon? logon, bool typedPassword, HostKeyDecision? decision, CancellationToken ct)
    {
        var remember = meta.AuthKind == ConnectionAuth.Password && typedPassword && logon is { Remember: true } ? logon.Password : null;
        var key = decision is { Trust: true, Save: true } && !meta.HasRow ? decision : null;
        if (meta.HasRow && !meta.NewAddress && meta.NewReadOnly is null && remember is null && string.Equals(login, meta.Login, StringComparison.Ordinal)) return;
        try { await connections.SaveLogonAsync(userId, meta, login, remember, key?.Algorithm, key?.Fingerprint, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("The logon of {Place} could not be kept ({Type})", meta.PlaceId, e.GetType().Name); }
    }

    private async Task SaveKeyAsync(Guid userId, ConnectionMeta meta, HostKeyDecision? decision, CancellationToken ct)
    {
        if (decision is not { Trust: true, Save: true }) return;
        // when the vault cannot keep it the session still works; the person is asked again next time
        try { await connections.SaveHostKeyAsync(userId, meta.RowId ?? meta.Id, decision.Algorithm, decision.Fingerprint, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("The host key of {Connection} could not be saved ({Type})", meta.PlaceId, e.GetType().Name); }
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
        log.LogWarning("SFTP place {Connection} could not be opened: {Code} ({Type})", meta.PlaceId, code, e.GetType().Name);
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
