using Base.Data;
using Files.Dav;
using Npgsql;

namespace Files.Computers;

/// <summary>One request of a computer to be connected (a row of <c>files_computer_requests</c>, without the hashes).</summary>
/// <param name="Address">Where it came from, null when that is not known to be the computer's own address.</param>
public sealed record ComputerRequest(Guid Id, string Name, string Number, string? Address, ComputerRequestState State, Guid? Person, Guid? Session, DateTimeOffset Ends, DateTimeOffset? Asked, bool Replaces = false);

/// <summary>
/// The requests of computers that want to be connected (table <c>files_computer_requests</c>, migration 019). A request belongs to nobody until a person allows it; from then on it names that person. Found by the hash of the computer's secret, by the hash
/// of the code in the link, or by its id (only for a card on the person's own page). Every write runs inside the transaction of the service that calls.
/// </summary>
public static class ComputerRequestStore
{
    private const string Columns = "id, name, number, address, state, user_id, session_id, ends_at, asked_at, replaces";

    private static ComputerRequest Read(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
            r.GetString(4) switch { "allowed" => ComputerRequestState.Allowed, "denied" => ComputerRequestState.Denied, "used" => ComputerRequestState.Used, _ => ComputerRequestState.Waiting },
            r.IsDBNull(5) ? null : r.GetGuid(5), r.IsDBNull(6) ? null : r.GetGuid(6), r.GetFieldValue<DateTimeOffset>(7), r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8), r.GetBoolean(9));

    /// <summary>Lets one start at a time through until the commit, so two at once cannot both pass a limit; drops the old rows, then counts: what this client started since <paramref name="since"/>, and what is open now.</summary>
    public static async Task<(long Client, long Open)> CountAsync(SqlTx tx, string client, DateTimeOffset now, DateTimeOffset since, DateTimeOffset old, CancellationToken ct)
    {
        await tx.ExecAsync("select pg_advisory_xact_lock(hashtextextended('files.computer_requests', 0))", ct);
        await tx.ExecAsync("delete from files_computer_requests where created_at < $1", ct, old);
        return (await tx.QueryAsync("select count(*) filter (where client = $1 and created_at > $2), count(*) filter (where state in ('waiting', 'allowed') and ends_at > $3) from files_computer_requests",
            static r => (r.GetInt64(0), r.GetInt64(1)), ct, client, since, now))[0];
    }

    public static ValueTask<int> AddAsync(SqlTx tx, Guid id, string deviceHash, string codeHash, string number, string name, string client, string? address, DateTimeOffset now, DateTimeOffset ends, CancellationToken ct) =>
        tx.ExecAsync("insert into files_computer_requests (id, device_hash, code_hash, number, name, client, address, created_at, ends_at) values ($1, $2, $3, $4, $5, $6, $7, $8, $9)", ct, id, deviceHash, codeHash, number, name, client, address, now, ends);

    /// <summary>The request of this computer, held until the commit: of two questions at once the second waits and then sees what the first did.</summary>
    public static async Task<ComputerRequest?> HoldByDeviceAsync(SqlTx tx, string deviceHash, CancellationToken ct) =>
        (await tx.QueryAsync($"select {Columns} from files_computer_requests where device_hash = $1 for update", Read, ct, deviceHash)).FirstOrDefault();

    /// <summary>The request a card is about, by the code of its link or by its id.</summary>
    public static async Task<ComputerRequest?> FindAsync(ISqlRead sql, string? codeHash, Guid? id, bool hold, CancellationToken ct) =>
        (await sql.QueryAsync($"select {Columns} from files_computer_requests where {(codeHash is null ? "id = $1" : "code_hash = $1")}{(hold ? " for update" : "")}", Read, ct, codeHash is null ? (object?)id : codeHash)).FirstOrDefault();

    /// <summary>The waiting requests whose address is known, newest first; the caller shows only those of the person's own network.</summary>
    public static ValueTask<List<ComputerRequest>> WaitingAsync(ISqlRead sql, DateTimeOffset now, CancellationToken ct) =>
        sql.QueryAsync($"select {Columns} from files_computer_requests where state = 'waiting' and ends_at > $1 and address is not null order by created_at desc, id limit {ComputerRequestRules.OpenAtMost}", Read, ct, now);

    public static ValueTask<int> AllowAsync(SqlTx tx, Guid id, Guid person, Guid session, bool replaces, CancellationToken ct) =>
        tx.ExecAsync("update files_computer_requests set state = 'allowed', user_id = $2, session_id = $3, replaces = $4 where id = $1 and state = 'waiting'", ct, id, person, session, replaces);

    /// <summary>The person's live keys of the drive that carry this name: the computer they connected before under it (more than one when they were made side by side).</summary>
    public static ValueTask<List<Guid>> SameNameAsync(ISqlRead sql, Guid person, string name, CancellationToken ct) =>
        sql.QueryAsync("select id from access_tokens where user_id = $1 and scope = $2 and lower(name) = lower($3) and revoked_at is null and expires_at > now()", static r => r.GetGuid(0), ct, person, DavPaths.Scope, name);

    public static ValueTask<int> DenyAsync(SqlTx tx, Guid id, CancellationToken ct) =>
        tx.ExecAsync("update files_computer_requests set state = 'denied' where id = $1 and state in ('waiting', 'allowed')", ct, id);

    public static ValueTask<int> UseAsync(SqlTx tx, Guid id, CancellationToken ct) =>
        tx.ExecAsync("update files_computer_requests set state = 'used' where id = $1 and state = 'allowed'", ct, id);

    public static ValueTask<int> AskedAsync(SqlTx tx, Guid id, DateTimeOffset now, CancellationToken ct) =>
        tx.ExecAsync("update files_computer_requests set asked_at = $2 where id = $1", ct, id, now);

    /// <summary>Deletes what is older than <see cref="ComputerRequestRules.Keep"/> (the daily sweep; every start does it too).</summary>
    public static Task<int> SweepAsync(NpgsqlDataSource db, DateTimeOffset now, CancellationToken ct) =>
        db.ExecAsync("delete from files_computer_requests where created_at < $1", ct, now - ComputerRequestRules.Keep);
}
