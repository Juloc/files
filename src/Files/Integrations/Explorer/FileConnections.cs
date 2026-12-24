namespace Files.Explorer;

/// <summary>How a connection logs on: with the password of its secret, or with a private key (and its pass phrase, when the key has one).</summary>
public enum ConnectionAuth { Password, Key }

/// <summary>
/// What the explorer may know about a machine of a person, WITHOUT its secret: <see cref="Id"/> (the id of the row, or for a JulOS host that has no row yet the id of the host), the name a person sees, the address and port of the SSH server, the login ("" while none
/// is known), how it logs on, and the host key saved earlier (its algorithm, e.g. <c>ssh-ed25519</c>, and its fingerprint as <c>SHA256:...</c>; both null before the first use). <see cref="RowId"/> is the row of the connection when there is one; <see cref="HostId"/>
/// is the JulOS host (decision 69: with JulOS the machines are its hosts, the row is made at the first logon). <see cref="Sub"/> is the one fact the page shows under the name: the system of a JulOS host or the address of an own machine (data; the words around it
/// are texts, see <see cref="FilePlaces.SubKey"/>). <see cref="AddressTyped"/>: the person typed the address of this JulOS host, because its name is not found (decision 137). <see cref="ReadOnly"/>: Files changes nothing there (decision 139).
/// </summary>
public sealed record ConnectionMeta(Guid Id, string Name, string Address, int Port, string Login, ConnectionAuth AuthKind, string? HostKeyAlgorithm = null, string? HostKeyFingerprint = null, Guid? RowId = null, Guid? HostId = null, string? Sub = null, bool AddressTyped = false, bool ReadOnly = false)
{
    /// <summary>What the person chose at this sign-in (decision 139); null when nothing was asked. Not kept yet.</summary>
    public bool? NewReadOnly { get; init; }

    /// <summary>The address was typed for this very opening and is not kept yet (decision 137).</summary>
    public bool NewAddress { get; init; }

    /// <summary>The id of the place in the explorer's addresses: <c>h-&lt;hostGuidN&gt;</c> for a JulOS host, the id of the row (format D) for an own machine.</summary>
    public string PlaceId => HostId is { } host ? "h-" + host.ToString("N") : Id.ToString("D");

    /// <summary>A row exists (an own machine always has one; a JulOS host gets it with the first successful logon).</summary>
    public bool HasRow => HostId is null || RowId is not null;
}

/// <summary>
/// The secret of one connection: a password, or a private key (OpenSSH or PEM text) with its pass phrase. Read for ONE logon and dropped; never written to a log, an exception, the history or a database of Files. A password may be null for a connection whose
/// password is asked for at every logon (the explorer then asks the person, <c>password_required</c>). The text form hides everything, so a record printed by mistake shows no secret.
/// </summary>
public sealed record ConnectionSecret(string? Password = null, string? PrivateKey = null, string? Passphrase = null)
{
    public override string ToString() => nameof(ConnectionSecret) + " { hidden }";
}

/// <summary>
/// THE SEAM between the SFTP engine (<see cref="SftpHostFiles"/>) and where connections are kept (the JulOS vault and hosts door, built apart from the engine; decision 64). The secrets are in the JulOS vault (JulOS hosts) or sealed in Files' own column (own machines, decision 69). Every call belongs to ONE person: it returns only the connections
/// of <paramref name="user"/>, and a connection of another person is "not found" (null), never an error that tells it exists. An implementation may cache the list shortly; the engine asks on every open, so a deleted or changed connection takes effect at once.
/// </summary>
public interface IFileConnections
{
    /// <summary>The connections of this person, without secrets.</summary>
    Task<IReadOnlyList<ConnectionMeta>> ListAsync(Guid user, CancellationToken ct);

    /// <summary>The secret of one connection (row) of this person, read for one logon; null when there is none (a password asked for at each logon) or the connection is not theirs.</summary>
    Task<ConnectionSecret?> SecretAsync(Guid user, Guid connectionId, CancellationToken ct);

    /// <summary>
    /// After a successful logon: keeps a newly typed address, makes the row of a JulOS host that has none (host id, address, port, <paramref name="login"/>, kind password) with the host key, changes the login of a row when it differs, and, with <paramref name="rememberPassword"/> not null,
    /// keeps that password (the JulOS vault for a JulOS host, a sealed column of Files for an own machine; never both). Returns the id of the row. Never logs a secret.
    /// </summary>
    Task<Guid> SaveLogonAsync(Guid user, ConnectionMeta meta, string login, string? rememberPassword, string? hostKeyAlgorithm, string? hostKeyFingerprint, CancellationToken ct);

    /// <summary>Keeps the host key (saved on first use or confirmed after a change) (algorithm and <c>SHA256:...</c> fingerprint) with the connection; it replaces an earlier one.</summary>
    Task SaveHostKeyAsync(Guid user, Guid connectionId, string algorithm, string fingerprint, CancellationToken ct);
}
