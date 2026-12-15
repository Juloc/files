using System.Text.Json.Nodes;
using Base.Core;
using Files.Explorer;
using Files.Julos;
using Microsoft.Extensions.Logging;

namespace Files.Connections;

/// <summary>
/// The secrets of the connections in the JulOS vault (decision 64): one entry <c>files.conn.&lt;id&gt;</c> per connection and person, the JSON <c>{"v":1,"kind":"password|key","secret":"...","passphrase":"..."}</c>. Files keeps a secret nowhere else except the sealed password of an own machine (decision 69, `SealedSecrets`).
/// Every method says in an <see cref="Error"/> with a stable code what went wrong (<see cref="JulosCodes"/>). Nothing here writes a secret, a body of the vault or the key of JulOS to a log: a failure logs the kind of failure only.
/// </summary>
public sealed class ConnectionVault(IJulosLink link, IJulosDoors doors, ILogger<ConnectionVault> log)
{
    public static string KeyOf(Guid id) => "files.conn." + id.ToString("D");

    public static JsonObject DocumentOf(string kind, string secret, string? passphrase)
    {
        var doc = new JsonObject { ["v"] = 1, ["kind"] = kind, ["secret"] = secret };
        if (passphrase is not null) doc["passphrase"] = passphrase;
        return doc;
    }

    private Error Failed(string what, DoorFailure failure)
    {
        log.LogWarning("The JulOS vault did not {What}: {Failure}", what, failure);
        return FileErrors.Of(JulosCodes.Of(failure));
    }

    /// <summary>
    /// Writes the secret. <paramref name="create"/> is a new connection (the entry must not exist: version 0); otherwise the entry is replaced at the version read, or made when it is gone, and a change made in between is read again once.
    /// </summary>
    public async ValueTask<Error?> PutAsync(Guid person, Guid id, string kind, string secret, string? passphrase, bool create, CancellationToken ct)
    {
        var opened = await link.OpenAsync(person, JulosScopes.Vault, ct);
        if (!opened.Ok) return opened.Error;
        var access = opened.Value!;
        var doc = DocumentOf(kind, secret, passphrase);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            long version = 0;
            if (!create)
            {
                var read = await doors.GetEntryAsync(access, KeyOf(id), ct);
                if (read.Ok) version = read.Value!.Version;
                else if (read.Failure != DoorFailure.NotFound) return Failed("read an entry", read.Failure);
            }
            var put = await doors.PutEntryAsync(access, KeyOf(id), doc, version, ct);
            if (put.Ok) return null;
            if (put.Failure != DoorFailure.Conflict || create) return Failed("write an entry", put.Failure);
        }
        return Failed("write an entry", DoorFailure.Conflict);
    }

    /// <summary>The secret of a connection. A missing entry is <c>vault_missing</c>; an entry that is not what Files wrote is <c>julos_failed</c>.</summary>
    public async ValueTask<Result<ConnectionSecret>> GetAsync(Guid person, Guid id, CancellationToken ct)
    {
        var opened = await link.OpenAsync(person, JulosScopes.Vault, ct);
        if (!opened.Ok) return opened.Error!;
        var read = await doors.GetEntryAsync(opened.Value!, KeyOf(id), ct);
        if (!read.Ok) return Failed("read an entry", read.Failure);
        return Parse(read.Value!.Value) is { } secret ? secret : FileErrors.Of(JulosCodes.Failed);
    }

    internal static ConnectionSecret? Parse(JsonNode? value)
    {
        if (value is not JsonObject o || o["v"] is not JsonValue v || !v.TryGetValue<int>(out var version) || version != 1) return null;
        if (o["kind"] is not JsonValue k || !k.TryGetValue<string>(out var kind) || kind is not (ConnectionInput.Password or ConnectionInput.Key)) return null;
        if (o["secret"] is not JsonValue s || !s.TryGetValue<string>(out var secret) || secret.Length == 0) return null;
        string? passphrase = null;
        if (o["passphrase"] is JsonValue p && !p.TryGetValue(out passphrase)) return null;
        return new ConnectionSecret(kind, secret, passphrase);
    }

    /// <summary>Takes the entry away. An entry that is not there is fine (the aim is reached); a change in between is read again once.</summary>
    public async ValueTask<Error?> DeleteAsync(Guid person, Guid id, CancellationToken ct)
    {
        var opened = await link.OpenAsync(person, JulosScopes.Vault, ct);
        if (!opened.Ok) return opened.Error;
        var access = opened.Value!;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var read = await doors.GetEntryAsync(access, KeyOf(id), ct);
            if (!read.Ok) return read.Failure == DoorFailure.NotFound ? null : Failed("read an entry", read.Failure);
            var gone = await doors.DeleteEntryAsync(access, KeyOf(id), read.Value!.Version, ct);
            if (gone.Ok || gone.Failure == DoorFailure.NotFound) return null;
            if (gone.Failure != DoorFailure.Conflict) return Failed("delete an entry", gone.Failure);
        }
        return Failed("delete an entry", DoorFailure.Conflict);
    }
}
