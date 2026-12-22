using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Core;
using Base.Data;
using Base.Service;
using Files.Explorer;

namespace Files.Tools;

/// <summary>
/// The undo rows of the AI's changes (table <c>files_ai_undo</c>, decision 92) and the small steps every write tool shares. A row is written and taken inside the caller's transaction, so it stands exactly when the call stands, and two presses of
/// "Undo" cannot both take it. Only the person's own rows are ever read (DATA-03).
/// </summary>
public static class AiUndo
{
    public const int KeepPerPerson = 500;

    public static async Task<Guid> AddAsync(SqlTx tx, Guid person, string kind, UndoData data, DateTimeOffset now, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        await tx.ExecAsync("insert into files_ai_undo (id, user_id, kind, data, created_at) values ($1, $2, $3, $4::jsonb, $5)", ct, id, person, kind, JsonSerializer.Serialize(data, JsonSerializerOptions.Web), now);
        await tx.ExecAsync("delete from files_ai_undo where user_id = $1 and id not in (select id from files_ai_undo where user_id = $1 order by created_at desc, id limit $2)", ct, person, KeepPerPerson);
        // the marks of a job go with its undo row; a young one may belong to a row that is not committed yet
        await tx.ExecAsync("delete from files_ai_marks where user_id = $1 and created_at < $2 and job_id::text not in (select data->>'job' from files_ai_undo where user_id = $1 and data->>'job' is not null)", ct, person, now.AddDays(-1));
        return id;
    }

    /// <summary>Takes the row of one change of this person (gone when the transaction commits); null when there is none.</summary>
    public static async Task<(string Kind, UndoData Data)?> TakeAsync(SqlTx tx, Guid person, Guid id, CancellationToken ct)
    {
        var rows = await tx.QueryAsync("delete from files_ai_undo where id = $1 and user_id = $2 returning kind, data::text", static r => (r.GetString(0), r.GetString(1)), ct, id, person);
        return rows.Count == 1 ? (rows[0].Item1, JsonSerializer.Deserialize<UndoData>(rows[0].Item2, JsonSerializerOptions.Web)!) : null;
    }

    /// <summary>Records what a tool changed for the person's page "what my AI did"; nothing for a call that is not recorded. The id is cut to what the base takes, keeping the end.</summary>
    public static void Note<T>(Call<T> c, string kind, string entity, string id, JsonObject? before, JsonObject? after)
    {
        if (!c.Recording) return;
        c.Changed(kind, entity, id.Length <= 100 ? id : id[^100..], before, after);
    }

    /// <summary>The bytes of a file, or null when it is longer than <paramref name="max"/>.</summary>
    public static async Task<byte[]?> BytesAsync(IFileSession s, string path, long max, CancellationToken ct)
    {
        await using var from = await s.OpenReadAsync(path, ct);
        var into = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int n;
        while ((n = await from.ReadAsync(buffer, ct)) > 0)
        {
            if (into.Length + n > max) return null;
            into.Write(buffer, 0, n);
        }
        return into.ToArray();
    }
}
