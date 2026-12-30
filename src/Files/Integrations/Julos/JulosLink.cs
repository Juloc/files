using Base.Accounts;
using Base.Core;
using Files.Explorer;
using Base.Data;
using Npgsql;

namespace Files.Julos;

/// <summary>Finds what a call to JulOS needs for one person (<see cref="JulosAccess"/>), or the stable code of why there is none.</summary>
public interface IJulosLink
{
    /// <summary>The access, or an error whose code is <see cref="JulosCodes.NotConnected"/> (the person did not sign in through JulOS, or JulOS is not connected to Files) or <see cref="JulosCodes.NoRight"/> (the connection lacks <paramref name="scope"/>).</summary>
    ValueTask<Result<JulosAccess>> OpenAsync(Guid userId, string scope, CancellationToken ct);
}

/// <summary>
/// The connection this app made to JulOS (<c>/settings/connect</c>, as the hub, with the extra rights <c>hosts</c> and <c>vault</c> that the app declares in <c>BaseAppOptions.HubScopes</c>; the key is the hub's one key, opened by
/// <see cref="AppConnections"/> and handed out only while the stored hub connection still holds exactly that key) and the <c>sub</c> JulOS gave the person at sign-in (<c>users.hub_sub</c>). Reads only the person's own row.
/// </summary>
public sealed class JulosLink(NpgsqlDataSource db, AppConnections connections) : IJulosLink
{
    public async ValueTask<Result<JulosAccess>> OpenAsync(Guid userId, string scope, CancellationToken ct)
    {
        var sub = (await db.QueryAsync("select hub_sub from users where id = $1 and state = 'active' and hub_ended_at is null", static r => r.IsDBNull(0) ? null : r.GetString(0), ct, userId)).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(sub)) return Fail(JulosCodes.NotConnected);
        // the one connection of kind "hub" is JulOS: its origin is known from the stored row, its key and granted rights come from AppConnections
        var hub = (await db.QueryAsync(AppConnectionStore.HubSql, AppConnectionStore.Read, ct)).FirstOrDefault();
        if (hub is null) return Fail(JulosCodes.NotConnected);
        return From(sub, await connections.GetAsync(hub.Origin, ct), scope);
    }

    /// <summary>The access of a person from the two parts (pure: the tests use it). Null parts are "not there".</summary>
    public static Result<JulosAccess> From(string? sub, AppConnection? connection, string scope)
    {
        if (string.IsNullOrWhiteSpace(sub) || connection is null) return Fail(JulosCodes.NotConnected);
        if (!connection.Scopes.Contains(scope, StringComparer.Ordinal)) return Fail(JulosCodes.NoRight);
        return new JulosAccess(connection.Base, connection.Key, sub, connection.Scopes);
    }

    private static Error Fail(string code) => FileErrors.Of(code);
}
