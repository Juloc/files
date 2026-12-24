using Base.Data;
using Npgsql;

namespace Files.Connections;

/// <summary>
/// The machine connections (table <c>files_connections</c>, migration 006). Every statement names the person (DATA-03): a connection of another person is a connection that is not there. No statement touches a secret; there is no column for one.
/// </summary>
public static class ConnectionStore
{
    public const int MaxPerPerson = 50;

    private const string Columns = "id, name, host_id, address, port, login, auth_kind, host_key_algorithm, host_key_fingerprint, created_at, changed_at, address_typed, read_only";

    private static ConnectionView Read(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3), r.GetInt32(4), r.GetString(5), r.GetString(6), r.TextOrNull(7), r.TextOrNull(8), r.GetFieldValue<DateTimeOffset>(9), r.GetFieldValue<DateTimeOffset>(10), r.GetBoolean(11), r.GetBoolean(12));

    public static Task<List<ConnectionView>> ListAsync(NpgsqlDataSource db, Guid person, CancellationToken ct) =>
        db.QueryAsync($"select {Columns} from files_connections where user_id = $1 order by name, id limit {2 * MaxPerPerson}", Read, ct, person);

    public static async Task<ConnectionView?> FindAsync(NpgsqlDataSource db, Guid person, Guid id, CancellationToken ct) =>
        (await db.QueryAsync($"select {Columns} from files_connections where user_id = $1 and id = $2", Read, ct, person, id)).FirstOrDefault();

    /// <summary>Makes the row unless the person has <see cref="MaxPerPerson"/> rows of the same mode already (own machines, or JulOS hosts: rows of the other mode do not count, A2-2); null then.</summary>
    public static async Task<ConnectionView?> AddAsync(NpgsqlDataSource db, Guid person, Guid id, string name, Guid? host, string address, int port, string login, string authKind, DateTimeOffset now, CancellationToken ct) =>
        (await db.QueryAsync($"""
            insert into files_connections (id, user_id, name, host_id, address, port, login, auth_kind, created_at, changed_at)
            select $1, $2, $3, $4, $5, $6, $7, $8, $9, $9
            where (select count(*) from files_connections where user_id = $2 and (host_id is null) = ($4::uuid is null)) < $10
            returning {Columns}
            """, Read, ct, id, person, name, host, address, port, login, authKind, now, MaxPerPerson)).FirstOrDefault();

    /// <summary>
    /// Makes the row of a JulOS host at its first logon (decision 69), once per person and host: null when the person has one for this host already (a second logon at the same moment) or has <see cref="MaxPerPerson"/> JulOS rows.
    /// </summary>
    public static async Task<ConnectionView?> AddForHostAsync(NpgsqlDataSource db, Guid person, Guid id, string name, Guid host, string address, int port, string login, DateTimeOffset now, CancellationToken ct, bool typed = false) =>
        (await db.QueryAsync($"""
            insert into files_connections (id, user_id, name, host_id, address, port, login, auth_kind, created_at, changed_at, address_typed)
            select $1, $2, $3, $4, $5, $6, $7, 'password', $8, $8, $10
            where (select count(*) from files_connections where user_id = $2 and host_id is not null) < $9
              and not exists (select 1 from files_connections where user_id = $2 and host_id = $4)
            returning {Columns}
            """, Read, ct, id, person, name, host, address, port, login, now, MaxPerPerson, typed)).FirstOrDefault();

    /// <summary>The address the person typed for a JulOS host, after a logon there worked (decision 137). The key of the machine at the old address goes with it.</summary>
    public static async Task<bool> SetAddressAsync(NpgsqlDataSource db, Guid person, Guid id, string address, int port, DateTimeOffset now, CancellationToken ct) =>
        await db.ExecAsync("update files_connections set address = $3, port = $4, address_typed = true, host_key_algorithm = null, host_key_fingerprint = null, changed_at = $5 where user_id = $1 and id = $2 and host_id is not null", ct, person, id, address, port, now) == 1;

    /// <summary>The login of a row, after a logon with another one (or the first one of an own machine).</summary>
    public static async Task<bool> SetLoginAsync(NpgsqlDataSource db, Guid person, Guid id, string login, DateTimeOffset now, CancellationToken ct) =>
        await db.ExecAsync("update files_connections set login = $3, changed_at = $4 where user_id = $1 and id = $2", ct, person, id, login, now) == 1;

    /// <summary>The key of the machine the person confirmed (decision 7): for the engine, after the person said yes. False when the person has no such connection.</summary>
    public static async Task<bool> SetHostKeyAsync(NpgsqlDataSource db, Guid person, Guid id, string algorithm, string fingerprint, DateTimeOffset now, CancellationToken ct) =>
        await db.ExecAsync("update files_connections set host_key_algorithm = $3, host_key_fingerprint = $4, changed_at = $5 where user_id = $1 and id = $2", ct, person, id, algorithm, fingerprint, now) == 1;

    /// <summary>Whether Files may only read at this machine (decision 139).</summary>
    public static async Task<bool> SetReadOnlyAsync(NpgsqlDataSource db, Guid person, Guid id, bool readOnly, DateTimeOffset now, CancellationToken ct) =>
        await db.ExecAsync("update files_connections set read_only = $3, changed_at = $4 where user_id = $1 and id = $2", ct, person, id, readOnly, now) == 1;

    public static async Task<bool> RemoveAsync(NpgsqlDataSource db, Guid person, Guid id, CancellationToken ct) =>
        await db.ExecAsync("delete from files_connections where user_id = $1 and id = $2", ct, person, id) == 1;
}
