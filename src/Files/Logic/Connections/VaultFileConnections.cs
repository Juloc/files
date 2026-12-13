using Files.Explorer;
using Files.Julos;
using Npgsql;

namespace Files.Connections;

/// <summary>
/// The connections of the JulOS vault behind the seam <see cref="IFileConnections"/> (decisions 64 and 67): the SFTP engine gets the rows of <see cref="ConnectionStore"/> as <see cref="ConnectionMeta"/> and the secret from the vault through
/// <see cref="ReadConnectionSecret"/>, for ONE logon. Every call names the person (DATA-01): a connection of another person is not in the list, has no secret (null) and keeps no host key. A vault that has no entry gives null (the engine asks for a typed
/// password, decision 7); any other failure is <c>unreachable</c> with a generic message, never the secret and never the words of JulOS.
/// </summary>
public sealed class VaultFileConnections(NpgsqlDataSource db, ReadConnectionSecret reader, TimeProvider? time = null) : IFileConnections
{
    public async Task<IReadOnlyList<ConnectionMeta>> ListAsync(Guid user, CancellationToken ct) =>
        (await ConnectionStore.ListAsync(db, user, ct))
            .Select(c => new ConnectionMeta(c.Id, c.Name, c.Address, c.Port, c.Login, c.AuthKind == ConnectionInput.Key ? ConnectionAuth.Key : ConnectionAuth.Password, c.HostKeyAlgorithm, c.HostKeyFingerprint))
            .ToList();

    // Files.Connections.ConnectionSecret is the vault's form; the seam's Files.Explorer.ConnectionSecret is what the engine reads (the same name in two namespaces)
    public async Task<Files.Explorer.ConnectionSecret?> SecretAsync(Guid user, Guid connectionId, CancellationToken ct)
    {
        var read = await reader.ReadAsync(user, connectionId, ct);
        if (!read.Ok)
        {
            // not the person's own connection, or no entry in the vault: nothing to give (the engine asks for a password typed for this attempt)
            if (read.Error!.Code is "files." + JulosCodes.VaultMissing or "files.connection_not_found") return null;
            throw new PlaceProblem("unreachable", "The saved secret of this connection could not be read.");
        }
        var opened = read.Value;
        return opened.Secret.Kind == ConnectionInput.Key
            ? new Files.Explorer.ConnectionSecret(PrivateKey: opened.Secret.Secret, Passphrase: opened.Secret.Passphrase)
            : new Files.Explorer.ConnectionSecret(Password: opened.Secret.Secret);
    }

    public async Task SaveHostKeyAsync(Guid user, Guid connectionId, string algorithm, string fingerprint, CancellationToken ct) =>
        _ = await ConnectionStore.SetHostKeyAsync(db, user, connectionId, algorithm, fingerprint, (time ?? TimeProvider.System).GetUtcNow(), ct);
}
