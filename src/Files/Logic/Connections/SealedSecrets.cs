using Base.Accounts;
using Base.Data;
using Npgsql;

namespace Files.Connections;

/// <summary>
/// The remembered password of an own machine (no JulOS, decision 69): sealed with the base's <see cref="SecretBox"/> (AES-256-GCM, no cryptography of our own) into the column <c>secret_sealed</c> of the row (migration 007), bound to the id of the row, so a value
/// copied to another row does not decrypt. Only rows without a host id and of the named person (DATA-01); a row of a JulOS host keeps its secret in the vault and never here. A value that cannot be decrypted (another key, another row, damaged) is "no secret": the
/// person is asked again. Nothing here logs a password.
/// </summary>
public sealed class SealedSecrets(NpgsqlDataSource db, SecretBox box)
{
    public async Task<string?> ReadAsync(Guid person, Guid id, CancellationToken ct)
    {
        var sealedValue = (await db.QueryAsync("select secret_sealed from files_connections where user_id = $1 and id = $2 and host_id is null", static r => r.IsDBNull(0) ? null : r.GetFieldValue<byte[]>(0), ct, person, id)).FirstOrDefault();
        return sealedValue is null ? null : box.Decrypt(sealedValue, id);
    }

    /// <summary>Seals the password into the own machine's row; false when the person has no such row (or it is a JulOS host's).</summary>
    public async Task<bool> WriteAsync(Guid person, Guid id, string password, CancellationToken ct) =>
        await db.ExecAsync("update files_connections set secret_sealed = $3 where user_id = $1 and id = $2 and host_id is null", ct, person, id, box.Encrypt(password, id)) == 1;

    /// <summary>Forgets the remembered password (a removed machine takes its row with it; this is for a person who asks to forget).</summary>
    public async Task ClearAsync(Guid person, Guid id, CancellationToken ct) =>
        await db.ExecAsync("update files_connections set secret_sealed = null where user_id = $1 and id = $2", ct, person, id);
}
