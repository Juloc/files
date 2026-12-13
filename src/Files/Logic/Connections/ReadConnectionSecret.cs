using Base.Core;
using Files.Explorer;
using Npgsql;

namespace Files.Connections;

/// <summary>
/// The one way to the password or key of a connection, for the SFTP engine only (decision 64): it asks for the person and the connection the engine is serving, and gets the connection and its secret for ONE logon. It is no service, no door and no tool: a
/// person's request never returns a secret, and the explorer's services never see one. The connection must be the person's own (a connection of another person is <c>connection_not_found</c>, DATA-01); the secret comes from the JulOS vault, so a vault that
/// is gone is <c>vault_missing</c> and the engine asks the person to type the password for one attempt (decision 7). The result is never stored by the caller, never logged, never shown again.
/// </summary>
public sealed class ReadConnectionSecret(NpgsqlDataSource db, ConnectionVault vault)
{
    public async ValueTask<Result<OpenedConnection>> ReadAsync(Guid person, Guid connection, CancellationToken ct)
    {
        if (await ConnectionStore.FindAsync(db, person, connection, ct) is not { } view) return FileErrors.Of("connection_not_found");
        var secret = await vault.GetAsync(person, connection, ct);
        if (!secret.Ok) return secret.Error!;
        // the vault must hold what the row says (a password for a password connection): anything else is not usable
        if (secret.Value.Kind != view.AuthKind) return FileErrors.Of(Files.Julos.JulosCodes.Failed);
        return new OpenedConnection(view, secret.Value);
    }
}
