using Base.Accounts;
using Base.Data;
using Npgsql;

namespace Files.Pick;

/// <summary>
/// The tickets and slots of the pick and save contract (tables <c>files_pick_tickets</c> and <c>files_save_slots</c>, migration 008, decision 74). A token is made by the base's <see cref="FileRules.NewToken"/> (256 random bits), and only its SHA-256 is stored (FILE-04).
/// Taking one is ONE statement that marks it used and checks everything it is bound to (the connected app, the app's key name, the hub subject, the time): a wrong app or subject finds no row and uses nothing up, so the maker of the ticket is not cheated of it; a second
/// take finds it used. The hub subject is required on both sides (contract, after the review): only a person who has one gets a ticket or a slot, and it is taken only with exactly that one; none, or another, is the same nothing. Every statement names the person's rows (DATA-01): the one reach beyond that is the take, which is the proof itself.
/// </summary>
public static class PickStore
{
    /// <summary>How long a ticket or a slot lives, and how many a person may hold open at once (a pick of many files is many tickets).</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    public const int MaxOpen = 500;

    /// <summary>A time as the database keeps it (whole microseconds, UTC), so the size and time a ticket recorded compare equal to what the file system says later.</summary>
    public static DateTimeOffset Stamp(DateTimeOffset t) => Links.LinkStore.Stamp(t);

    // ---- tickets ----

    /// <summary>Makes the tickets of ONE choice (all or none): false when the person would then hold more than <see cref="MaxOpen"/> open ones. Returns the tokens in the order of the files.</summary>
    public static async Task<IReadOnlyList<string>?> AddTicketsAsync(NpgsqlDataSource db, Guid person, string sub, PickApp app, IReadOnlyList<(string Place, string Path, long Size, DateTimeOffset Modified, string? FileId)> files, DateTimeOffset now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        long open;
        await using (var count = conn.Cmd(tx, "select count(*) from files_pick_tickets where user_id = $1 and used_at is null and expires_at > $2", person, now)) open = (long)(await count.ExecuteScalarAsync(ct))!;
        if (open + files.Count > MaxOpen) return null;
        var tokens = new List<string>(files.Count);
        foreach (var f in files)
        {
            var (token, hash) = FileRules.NewToken();
            await using var ins = conn.Cmd(tx, "insert into files_pick_tickets (token_hash, user_id, hub_sub, app, connection_id, place_id, path, size, modified_at, created_at, expires_at, file_id) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12)",
                hash, person, sub, app.App, app.ConnectionId, f.Place, f.Path, f.Size, Stamp(f.Modified), now, now + Lifetime, (object?)f.FileId ?? DBNull.Value);
            await ins.ExecuteNonQueryAsync(ct);
            tokens.Add(token);
        }
        await tx.CommitAsync(ct);
        return tokens;
    }

    /// <summary>What a ticket is bound to, and the one condition under which it may be had: the connected app (<c>$2</c>, <c>$3</c>), the hub subject (<c>$4</c>), unused and alive (<c>$5</c>).</summary>
    private const string Bound = "token_hash = $1 and connection_id = $2 and app = $3 and used_at is null and expires_at > $5 and hub_sub = $4";
    private const string Columns = "user_id, hub_sub, app, connection_id, place_id, path, size, modified_at, file_id";

    private static PickTicket Read(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetGuid(3), r.GetString(4), r.GetString(5), r.GetInt64(6), r.GetFieldValue<DateTimeOffset>(7), r.IsDBNull(8) ? null : r.GetString(8));

    /// <summary>Looks at a ticket without using anything up: what <see cref="TakeTicketAsync"/> would give now, so the file can be opened first.</summary>
    public static async Task<PickTicket?> FindTicketAsync(NpgsqlDataSource db, string? token, Guid connection, string app, string? sub, DateTimeOffset now, CancellationToken ct)
    {
        if (!FileRules.TokenShape(token) || string.IsNullOrEmpty(sub)) return null;
        var rows = await db.QueryAsync($"select {Columns} from files_pick_tickets where {Bound}", Read, ct, FileRules.HashOf(token!), connection, app, sub, now);
        return rows.Count == 1 ? rows[0] : null;
    }

    /// <summary>
    /// Redeems a ticket: it is used up and its binding returned, only for the connected app (<paramref name="connection"/> and its key name <paramref name="app"/>) it was made for, while it lives, and with the hub subject it was made with (none never agrees).
    /// One statement, so of two at the same moment one gets it. Null for anything else; the caller cannot tell which, and says only 404.
    /// </summary>
    public static async Task<PickTicket?> TakeTicketAsync(NpgsqlDataSource db, string? token, Guid connection, string app, string? sub, DateTimeOffset now, CancellationToken ct)
    {
        if (!FileRules.TokenShape(token) || string.IsNullOrEmpty(sub)) return null;
        var rows = await db.QueryAsync($"update files_pick_tickets set used_at = $5 where {Bound} returning {Columns}", Read, ct, FileRules.HashOf(token!), connection, app, sub, now);
        return rows.Count == 1 ? rows[0] : null;
    }

    /// <summary>Takes every ticket of this person for files of one place away, so none is redeemed any more (a disconnect of Google Drive): the number removed.</summary>
    public static Task<int> DropTicketsAsync(NpgsqlDataSource db, Guid person, string place, CancellationToken ct) =>
        db.ExecAsync("delete from files_pick_tickets where user_id = $1 and place_id = $2", ct, person, place);

    // ---- slots ----

    /// <summary>Makes one save slot; null when the person holds too many open ones.</summary>
    public static async Task<string?> AddSlotAsync(NpgsqlDataSource db, Guid person, string sub, PickApp app, string place, string folder, string name, long maxBytes, DateTimeOffset now, CancellationToken ct)
    {
        var (token, hash) = FileRules.NewToken();
        var made = await db.QueryAsync("""
            insert into files_save_slots (token_hash, user_id, hub_sub, app, connection_id, place_id, folder, name, max_bytes, created_at, expires_at)
            select $1, $2, $3::text, $4, $5, $6, $7, $8, $9, $10, $11
            where (select count(*) from files_save_slots where user_id = $2 and used_at is null and expires_at > $10) < $12
            returning 1
            """, static r => r.GetInt32(0), ct, hash, person, sub, app.App, app.ConnectionId, place, folder, name, maxBytes, now, now + Lifetime, MaxOpen);
        return made.Count == 1 ? token : null;
    }

    /// <summary>Takes a slot for the upload: used up at once (a failed or too large upload ends it, the person starts again), with the same binding rules as <see cref="TakeTicketAsync"/>.</summary>
    public static async Task<SaveSlot?> TakeSlotAsync(NpgsqlDataSource db, string? token, Guid connection, string app, string? sub, DateTimeOffset now, CancellationToken ct)
    {
        if (!FileRules.TokenShape(token) || string.IsNullOrEmpty(sub)) return null;
        var rows = await db.QueryAsync("""
            update files_save_slots set used_at = $5
            where token_hash = $1 and connection_id = $2 and app = $3 and used_at is null and expires_at > $5 and hub_sub = $4
            returning user_id, hub_sub, app, connection_id, place_id, folder, name, max_bytes
            """, static r => new SaveSlot(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetGuid(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetInt64(7)),
            ct, FileRules.HashOf(token!), connection, app, sub, now);
        return rows.Count == 1 ? rows[0] : null;
    }

    // ---- the sweep ----

    /// <summary>Removes the rows that ran out (used or not): the number removed. Run by the daily worker.</summary>
    public static async Task<int> SweepAsync(NpgsqlDataSource db, DateTimeOffset now, CancellationToken ct) =>
        await db.ExecAsync("delete from files_pick_tickets where expires_at < $1", ct, now) + await db.ExecAsync("delete from files_save_slots where expires_at < $1", ct, now);
}
