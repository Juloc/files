namespace Files.Explorer;

/// <summary>How a connection logs on: with the password of its secret, or with a private key (and its pass phrase, when the key has one).</summary>
public enum ConnectionAuth { Password, Key }

/// <summary>
/// What the explorer may know about a connection of a person, WITHOUT its secret: the id (the place id of the explorer), the name a person sees, the address and port of the SSH server, the login, how it logs on, and the host key that the person confirmed earlier
/// (its algorithm, e.g. <c>ssh-ed25519</c>, and its fingerprint as <c>SHA256:...</c>); both null while no key was confirmed.
/// </summary>
public sealed record ConnectionMeta(Guid Id, string Name, string Address, int Port, string Login, ConnectionAuth AuthKind, string? HostKeyAlgorithm = null, string? HostKeyFingerprint = null);

/// <summary>
/// The secret of one connection: a password, or a private key (OpenSSH or PEM text) with its pass phrase. Read for ONE logon and dropped; never written to a log, an exception, the history or a database of Files. A password may be null for a connection whose
/// password is asked for at every logon (the explorer then asks the person, <c>password_required</c>). The text form hides everything, so a record printed by mistake shows no secret.
/// </summary>
public sealed record ConnectionSecret(string? Password = null, string? PrivateKey = null, string? Passphrase = null)
{
    public override string ToString() => nameof(ConnectionSecret) + " { hidden }";
}

/// <summary>
/// THE SEAM between the SFTP engine (<see cref="SftpHostFiles"/>) and where connections are kept (the JulOS vault and hosts door, built apart from the engine; decision 64). Files keeps no secret itself. Every call belongs to ONE person: it returns only the connections
/// of <paramref name="user"/>, and a connection of another person is "not found" (null), never an error that tells it exists. An implementation may cache the list shortly; the engine asks on every open, so a deleted or changed connection takes effect at once.
/// </summary>
public interface IFileConnections
{
    /// <summary>The connections of this person, without secrets.</summary>
    Task<IReadOnlyList<ConnectionMeta>> ListAsync(Guid user, CancellationToken ct);

    /// <summary>The secret of one connection of this person, read for one logon; null when there is none (a password asked for at each logon) or the connection is not theirs.</summary>
    Task<ConnectionSecret?> SecretAsync(Guid user, Guid connectionId, CancellationToken ct);

    /// <summary>Keeps the host key the person confirmed (algorithm and <c>SHA256:...</c> fingerprint) with the connection; it replaces an earlier one.</summary>
    Task SaveHostKeyAsync(Guid user, Guid connectionId, string algorithm, string fingerprint, CancellationToken ct);
}
