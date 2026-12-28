using Base.Data;
using Npgsql;

namespace Files.Dav;

/// <summary>The stored name of a person's inbox folder (<c>files_drive_inbox</c>).</summary>
public sealed class InboxStore(NpgsqlDataSource db)
{
    public async Task<string?> ReadAsync(Guid person, CancellationToken ct) =>
        (await db.QueryAsync("select name from files_drive_inbox where user_id = $1", static r => r.GetString(0), ct, person)).FirstOrDefault();

    public Task SaveAsync(Guid person, string name, CancellationToken ct) =>
        db.ExecAsync("insert into files_drive_inbox (user_id, name) values ($1, $2) on conflict (user_id) do update set name = excluded.name", ct, person, name);
}
