using Base.Accounts;
using Base.Data;
using Npgsql;

namespace Files.Pick;

/// <summary>
/// Which connected app a pick or save page is for (decision 74). The page names the app by <c>app=</c>: the id the app told at connect (<c>client_id</c>, what the base's dialog sends), not the name people see (an app called "Belege" has the id
/// <c>receipts</c>). A connection from before apps told their id counts by its name in the form of a key (<see cref="NameKey"/>). Only a live connection that holds the right and is the ONLY one of that id counts (two are ambiguous, so neither is
/// trusted: no page, no framing); its origin is the one origin that may frame the page and the one a message goes to. The table is the base's <c>connected_apps</c>; Files only reads it (there is no base service that lists it for a person).
/// </summary>
public sealed class PickApps(NpgsqlDataSource db)
{
    /// <summary>The name an app gave itself as a key; "?" when it cannot be one (a "?" names no app).</summary>
    public static string NameKey(string? name)
    {
        var t = (name ?? "").Trim().ToLowerInvariant();
        return t.Length is >= 1 and <= 31 && char.IsAsciiLetterLower(t[0]) && t.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-') ? t : "?";
    }

    /// <summary>The id a connected app is known by here: the one it told at connect, else its name as a key.</summary>
    public static string KeyOf(ConnectedApp app) => ConnectRules.ClientIdOk(app.ClientId) ? app.ClientId! : NameKey(app.Name);

    /// <summary>
    /// The origin as a policy may carry it, or null: https (http only for this machine), a host, no user, path, query or fragment, nothing but letters, digits and <c>:.-[]</c> (so it holds no space, semicolon or quote: it goes into <c>frame-ancestors</c> and into a
    /// <c>postMessage</c> as it is).
    /// </summary>
    public static string? SafeOrigin(string? origin)
    {
        if (string.IsNullOrEmpty(origin) || origin.Length > 200 || !Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return null;
        if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.AbsolutePath != "/" || uri.Host.Length == 0) return null;
        var local = uri.Host == "localhost" || uri.Host.EndsWith(".localhost", StringComparison.Ordinal) || (System.Net.IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) && System.Net.IPAddress.IsLoopback(ip));
        if (!(uri.Scheme == "https" || (uri.Scheme == "http" && local))) return null;
        var clean = uri.GetLeftPart(UriPartial.Authority);
        return clean.All(c => char.IsAsciiLetterOrDigit(c) || c is ':' or '.' or '-' or '/' or '[' or ']') ? clean : null;
    }

    /// <summary>The app of a live connection (the door's own check has passed): its key, name and origin; null when the origin is no safe one (the door still answers, there is just nothing to frame).</summary>
    public static PickApp Of(ConnectedApp connected) => new(connected.Id, KeyOf(connected), connected.Name, SafeOrigin(connected.Origin) ?? "");

    /// <summary>The one live connection of this app key that holds <paramref name="scope"/> and has a safe origin; null for anything else.</summary>
    public async Task<PickApp?> FindAsync(string? app, string scope, CancellationToken ct)
    {
        if (!ConnectRules.ClientIdOk(app)) return null;
        var live = await db.QueryAsync($"select {ConnectStore.Columns} from connected_apps where key_hash is not null and revoked_at is null", ConnectStore.Read, ct);
        var same = live.Where(a => KeyOf(a) == app).ToList();
        if (same.Count != 1 || !same[0].Scopes.Contains(scope, StringComparer.Ordinal) || SafeOrigin(same[0].Origin) is not { } origin) return null;
        return new PickApp(same[0].Id, app!, same[0].Name, origin);
    }
}
