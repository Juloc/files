using Base.Accounts;
using Base.Data;
using Npgsql;

namespace Files.Links;

/// <summary>
/// The share links (table <c>files_links</c>, migration 004). Every statement of the person names them (DATA-03); the one reach beyond that is <see cref="FindAsync"/>, which the public door uses with the SHA-256 of a token. The token is made by the
/// base's <see cref="FileRules.NewToken"/> (256 random bits, base64url) and only its hash is stored (FILE-04).
/// // stopgap until base offers path share links (C-14): the base shares only the files it stores itself, by id.
/// </summary>
public static class LinkStore
{
    public const int MaxPerFile = FileRules.MaxLinksPerFile;

    /// <summary>The days a link may live: one day, a week or a month.</summary>
    public static bool DaysOk(int days) => days is 1 or 7 or 30;

    public static string UrlOf(string token) => "/s/" + token;

    private static LinkView ReadView(Npgsql.NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetFieldValue<DateTimeOffset>(3), r.GetFieldValue<DateTimeOffset>(4), r.GetInt32(5));

    /// <summary>The live links (not expired) of the person for one file, newest first.</summary>
    public static Task<List<LinkView>> ListAsync(NpgsqlDataSource db, Guid person, string place, string path, DateTimeOffset now, CancellationToken ct) =>
        db.QueryAsync("select id, place_id, path, created_at, expires_at, downloads from files_links where user_id = $1 and place_id = $2 and path = $3 and expires_at > $4 order by created_at desc, id limit 100",
            ReadView, ct, person, place, path, now);

    /// <summary>All live links of the person (the list of "my links"), newest first, at most 500; <paramref name="place"/> narrows it to one place. Only the person's own: another person's links never appear.</summary>
    public static Task<List<LinkView>> ListAllAsync(NpgsqlDataSource db, Guid person, string? place, DateTimeOffset now, CancellationToken ct) =>
        db.QueryAsync("select id, place_id, path, created_at, expires_at, downloads from files_links where user_id = $1 and ($2::text is null or place_id = $2) and expires_at > $3 order by created_at desc, id limit 500",
            ReadView, ct, person, place, now);

    /// <summary>Makes a link unless the file has <see cref="MaxPerFile"/> live ones already; false then. Also removes this person's links that ran out more than a week ago.</summary>
    public static async Task<bool> AddAsync(NpgsqlDataSource db, Guid person, string place, string path, Guid id, byte[] hash, long size, DateTimeOffset modified, DateTimeOffset now, DateTimeOffset expires, CancellationToken ct)
    {
        await db.ExecAsync("delete from files_links where user_id = $1 and expires_at < $2", ct, person, now.AddDays(-7));
        var made = await db.QueryAsync("""
            insert into files_links (id, user_id, place_id, path, token_hash, created_at, expires_at, size, modified_at)
            select $1, $2, $3, $4, $5, $6, $7, $9, $10
            where (select count(*) from files_links where user_id = $2 and place_id = $3 and path = $4 and expires_at > $6) < $8
            returning id
            """, static r => r.GetGuid(0), ct, id, person, place, path, hash, now, expires, MaxPerFile, size, Stamp(modified));
        return made.Count == 1;
    }

    /// <summary>Place and path of a link of the person; null when the person has no such link.</summary>
    public static async Task<(string Place, string Path)?> FindOwnAsync(NpgsqlDataSource db, Guid person, Guid id, CancellationToken ct)
    {
        var rows = await db.QueryAsync("select place_id, path from files_links where id = $1 and user_id = $2", static r => (r.GetString(0), r.GetString(1)), ct, id, person);
        return rows.Count == 1 ? rows[0] : null;
    }

    /// <summary>Takes a link of the person back; its place and path, null when the person has no such link.</summary>
    public static async Task<(string Place, string Path)?> DeleteAsync(NpgsqlDataSource db, Guid person, Guid id, CancellationToken ct)
    {
        var rows = await db.QueryAsync("delete from files_links where id = $1 and user_id = $2 returning place_id, path", static r => (r.GetString(0), r.GetString(1)), ct, id, person);
        return rows.Count == 1 ? rows[0] : null;
    }

    /// <summary>
    /// The public door's question: the live link with this token, whose maker is still an active person. The token is shape-checked and hashed here; null for anything else, so nobody can tell why (FILE-04). Not counted: only the bytes count.
    /// </summary>
    public static async Task<LinkRow?> FindAsync(NpgsqlDataSource db, string? token, DateTimeOffset now, CancellationToken ct)
    {
        if (!FileRules.TokenShape(token)) return null;
        var rows = await db.QueryAsync("""
            select l.id, l.user_id, l.place_id, l.path, l.expires_at, l.size, l.modified_at
            from files_links l join users u on u.id = l.user_id
            where l.token_hash = $1 and l.expires_at > $2 and u.state = 'active' and u.hub_ended_at is null
            """, static r => new LinkRow(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetFieldValue<DateTimeOffset>(4), r.GetInt64(5), r.GetFieldValue<DateTimeOffset>(6)), ct, FileRules.HashOf(token!), now);
        return rows.Count == 1 ? rows[0] : null;
    }

    /// <summary>A time of a file as the database keeps it (whole microseconds, UTC), so what was stored and what the file system says now compare equal.</summary>
    public static DateTimeOffset Stamp(DateTimeOffset t) => new(t.UtcTicks / 10 * 10, TimeSpan.Zero);

    /// <summary>
    /// Ends every link of this place whose path is <paramref name="path"/> or lies below it, for ALL makers (Shared is everybody's; in "mine" only the owner's links exist for these paths, <paramref name="owner"/> narrows to them because "mine" is a
    /// different folder for each person). LIKE wildcards in the path are escaped. Called BEFORE a step that removes or replaces an entry.
    /// </summary>
    public static Task EndUnderAsync(NpgsqlDataSource db, string place, string path, Guid? owner, CancellationToken ct)
    {
        var below = (path == "/" ? "" : path).Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "/%";
        return db.ExecAsync("delete from files_links where place_id = $1 and (path = $2 or path like $3 escape '\\') and ($4::uuid is null or user_id = $4)", ct, place, path, below, owner);
    }

    public static Task CountAsync(NpgsqlDataSource db, Guid id, CancellationToken ct) =>
        db.ExecAsync("update files_links set downloads = downloads + 1 where id = $1", ct, id);
}
