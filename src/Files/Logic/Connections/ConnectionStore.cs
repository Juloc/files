using Base.Data;
using Npgsql;

namespace Files.Connections;

/// <summary>
/// The machine connections (table <c>files_connections</c>, migration 006). Every statement names the person (DATA-03): a connection of another person is a connection that is not there. No statement touches a secret; there is no column for one.
/// </summary>
public static class ConnectionStore
{
    public const int MaxPerPerson = 50;

    private const string Columns = "id, name, host_id, address, port, login, auth_kind, host_key_algorithm, host_key_fingerprint, created_at, changed_at";

    private static ConnectionView Read(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3), r.GetInt32(4), r.GetString(5), r.GetString(6), r.TextOrNull(7), r.TextOrNull(8), r.GetFieldValue<DateTimeOffset>(9), r.GetFieldValue<DateTimeOffset>(10));

    public static Task<List<ConnectionView>> ListAsync(NpgsqlDataSource db, Guid person, CancellationToken ct) =>
        db.QueryAsync($"select {Columns} from files_connections where user_id = $1 order by name, id limit {MaxPerPerson}", Read, ct, person);

    public static async Task<ConnectionView?> FindAsync(NpgsqlDataSource db, Guid person, Guid id, CancellationToken ct) =>
        (await db.QueryAsync($"select {Columns} from files_connections where user_id = $1 and id = $2", Read, ct, person, id)).FirstOrDefault();

    /// <summary>Makes the row unless the person has <see cref="MaxPerPerson"/> already; null then.</summary>
    public static async Task<ConnectionView?> AddAsync(NpgsqlDataSource db, Guid person, Guid id, string name, Guid? host, string address, int port, string login, string authKind, DateTimeOffset now, CancellationToken ct) =>
        (await db.QueryAsync($"""
            insert into files_connections (id, user_id, name, host_id, address, port, login, auth_kind, created_at, changed_at)
            select $1, $2, $3, $4, $5, $6, $7, $8, $9, $9
            where (select count(*) from files_connections where user_id = $2) < $10
            returning {Columns}
            """, Read, ct, id, person, name, host, address, port, login, authKind, now, MaxPerPerson)).FirstOrDefault();

    /// <summary>
    /// Makes the row of a JulOS host at its first logon (decision 69), once per person and host: null when the person has one for this host already (a second logon at the same moment) or has <see cref="MaxPerPerson"/> rows.
    /// </summary>
    public static async Task<ConnectionView?> AddForHostAsync(NpgsqlDataSource db, Guid person, Guid id, string name, Guid host, string address, int port, string login, DateTimeOffset now, CancellationToken ct) =>
        (await db.QueryAsync($"""
            insert into files_connections (id, user_id, name, host_id, address, port, login, auth_kind, created_at, changed_at)
            select $1, $2, $3, $4, $5, $6, $7, 'password', $8, $8
            where (select count(*) from files_connections where user_id = $2) < $9
              and not exists (select 1 from files_connections where user_id = $2 and host_id = $4)
            returning {Columns}
            """, Read, ct, id, person, name, host, address, port, login, now, MaxPerPerson)).FirstOrDefault();

    /// <summary>The login of a row, after a logon with another one (or the first one of an own machine).</summary>
    public static async Task<bool> SetLoginAsync(NpgsqlDataSource db, Guid person, Guid id, string login, DateTimeOffset now, CancellationToken ct) =>
        await db.ExecAsync("update files_connections set login = $3, changed_at = $4 where user_id = $1 and id = $2", ct, person, id, login, now) == 1;

    /// <summary>Changes the row of the person. A new address or port is another machine: the confirmed host key goes (null columns). Null when the person has no such connection.</summary>
    public static async Task<ConnectionView?> ChangeAsync(NpgsqlDataSource db, Guid person, Guid id, string name, Guid? host, string address, int port, string login, string authKind, DateTimeOffset now, CancellationToken ct) =>
        (await db.QueryAsync($"""
            update files_connections set name = $3, host_id = $4, login = $7, auth_kind = $8, changed_at = $9,
              host_key_algorithm = case when address = $5 and port = $6 then host_key_algorithm end,
              host_key_fingerprint = case when address = $5 and port = $6 then host_key_fingerprint end,
              address = $5, port = $6
            where user_id = $1 and id = $2
            returning {Columns}
            """, Read, ct, person, id, name, host, address, port, login, authKind, now)).FirstOrDefault();

    /// <summary>The key of the machine the person confirmed (decision 7): for the engine, after the person said yes. False when the person has no such connection.</summary>
    public static async Task<bool> SetHostKeyAsync(NpgsqlDataSource db, Guid person, Guid id, string algorithm, string fingerprint, DateTimeOffset now, CancellationToken ct) =>
        await db.ExecAsync("update files_connections set host_key_algorithm = $3, host_key_fingerprint = $4, changed_at = $5 where user_id = $1 and id = $2", ct, person, id, algorithm, fingerprint, now) == 1;

    public static async Task<bool> RemoveAsync(NpgsqlDataSource db, Guid person, Guid id, CancellationToken ct) =>
        await db.ExecAsync("delete from files_connections where user_id = $1 and id = $2", ct, person, id) == 1;
}
