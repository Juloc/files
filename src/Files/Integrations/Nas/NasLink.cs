using Base.Accounts;
using Base.Core;
using Base.Data;
using Files.Explorer;
using Npgsql;

namespace Files.Nas;

/// <summary>The rights Files asks the NAS app for when the owner connects it on <c>/settings/connect</c> ("Another app"): the status and the wake. Files is known there as the app <c>files</c>.</summary>
public static class NasScopes
{
    public const string Status = "nas.status", Wake = "nas.wake";

    public static readonly string[] All = [Status, Wake];
}

/// <summary>Finds what a call to the NAS app needs, or the stable code of why there is none.</summary>
public interface INasLink
{
    /// <summary>The access for <paramref name="scope"/>, or an error whose code is <see cref="NasCodes.NotConnected"/> or <see cref="NasCodes.NoRight"/>. With a <paramref name="userId"/> the access carries the person's hub id (null when they did not sign in through JulOS).</summary>
    ValueTask<Result<NasAccess>> OpenAsync(Guid? userId, string scope, CancellationToken ct);
}

/// <summary>
/// The connection this app made to the NAS app (<c>/settings/connect</c>, kind "Another app", the rights <see cref="NasScopes"/>): the NAS app is known by the origin the owner connected, so the one connection of kind <c>app</c> that holds a NAS right is it; its key comes
/// from <see cref="AppConnections"/> (opened there, never stored here). Reads the connection list and the person's own hub id only.
/// </summary>
public sealed class NasLink(NpgsqlDataSource db, AppConnections connections) : INasLink
{
    public async ValueTask<Result<NasAccess>> OpenAsync(Guid? userId, string scope, CancellationToken ct)
    {
        var rows = await db.QueryAsync(AppConnectionStore.ListSql, AppConnectionStore.Read, ct);
        var nas = rows.FirstOrDefault(r => r.Kind == ConnectionKind.App && r.Scopes.Any(s => s is NasScopes.Status or NasScopes.Wake));
        if (nas is null) return FileErrors.Of(NasCodes.NotConnected);
        string? person = null;
        if (userId is { } id) person = (await db.QueryAsync("select hub_sub from users where id = $1 and state = 'active' and hub_ended_at is null", static r => r.IsDBNull(0) ? null : r.GetString(0), ct, id)).FirstOrDefault();
        return From(person, await connections.GetAsync(nas.Origin, ct), scope);
    }

    /// <summary>The access from the two parts (pure: the tests use it). A null connection is "not there".</summary>
    public static Result<NasAccess> From(string? person, AppConnection? connection, string scope)
    {
        if (connection is null) return FileErrors.Of(NasCodes.NotConnected);
        if (!connection.Scopes.Contains(scope, StringComparer.Ordinal)) return FileErrors.Of(NasCodes.NoRight);
        return new NasAccess(connection.Base, connection.Key, string.IsNullOrWhiteSpace(person) ? null : person);
    }
}
