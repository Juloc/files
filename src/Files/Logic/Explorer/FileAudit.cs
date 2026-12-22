using Base.Data;
using Npgsql;

namespace Files.Explorer;

public sealed record FileAuditEntry(long Id, DateTimeOffset At, string Place, string Action, string? Path, string Result, string? Detail, int? Items);

/// <summary>
/// The history of the explorer (table <c>files_audit</c>, migration 010; docs/FILES.md of the old JulOS): every changing step and every failure with the person, the place, the action, the path (shortened), the result and the time. Never a content, never a
/// password; only paths, counts and short codes. The newest <see cref="KeepPerUser"/> entries of a person are kept. A change writes <c>started</c> BEFORE it acts and does nothing when that cannot be written (fail-closed); the result follows as its own entry.
/// The store owns its connection (the explorer's services are Execute services: a transfer must not hold a transaction).
/// </summary>
public sealed class FileAudit(NpgsqlDataSource db, TimeProvider time)
{
    public const int KeepPerUser = 2000, MaxPath = 300;

    public async Task AddAsync(Guid userId, string placeId, string place, string action, string? path, string result, string? detail = null, int? items = null, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using (var ins = conn.Cmd(null, "insert into files_audit (at, user_id, place_id, place_name, action, path, result, detail, items) values ($1, $2, $3, $4, $5, $6, $7, $8, $9)",
            time.GetUtcNow(), userId, Cut(placeId, 64)!, Cut(place, 120)!, Cut(action, 24)!, CutPath(path), Cut(result, 16)!, Cut(detail, 60), items))
            await ins.ExecuteNonQueryAsync(ct);
        await using var prune = conn.Cmd(null, "delete from files_audit where user_id = $1 and id < coalesce((select min(id) from (select id from files_audit where user_id = $1 order by id desc limit $2) k), 0)", userId, KeepPerUser);
        await prune.ExecuteNonQueryAsync(ct);
    }

    private static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];

    /// <summary>A long path keeps its end (the name), "…" stands in front. Control characters become spaces (a line of the history stays a line).</summary>
    public static string? CutPath(string? p)
    {
        if (p is null) return null;
        p = new string(p.Select(c => char.IsControl(c) ? ' ' : c).ToArray());
        return p.Length <= MaxPath ? p : "…" + p[^(MaxPath - 1)..];
    }

    public const string ListSql = "select id, at, place_name, action, path, result, detail, items from files_audit where user_id = $1 order by id desc limit $2 offset $3";

    /// <summary>The same lines with the id of their place, for what the AI may be told (decision 93).</summary>
    public const string PlacedSql = "select id, at, place_name, action, path, result, detail, items, place_id from files_audit where user_id = $1 order by id desc limit $2";

    public static (string PlaceId, FileAuditEntry Entry) ReadPlaced(NpgsqlDataReader r) => (r.GetString(8), Read(r));

    public static FileAuditEntry Read(NpgsqlDataReader r) =>
        new(r.GetInt64(0), r.GetFieldValue<DateTimeOffset>(1), r.GetString(2), r.GetString(3), r.TextOrNull(4), r.GetString(5), r.TextOrNull(6), r.IsDBNull(7) ? null : r.GetInt32(7));
}
