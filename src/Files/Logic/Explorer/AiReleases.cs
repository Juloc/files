using Base.Data;
using Npgsql;
using Microsoft.Extensions.Logging;

namespace Files.Explorer;

/// <summary>
/// The releases of one person as a call through the tool door sees them (decision 93), and the one comparison: a path is released when it lies at or below a released folder of that place, segment by segment on the cleaned path ("/Fotos" does not release
/// "/Fotos2"). What the links of a path lead to is checked by <see cref="ReleasedSession"/>.
/// </summary>
public sealed class ReleaseSet(IReadOnlyList<AiRelease> rows)
{
    public bool Any => rows.Count > 0;

    /// <summary>Whether this release, for this place and folder, is one of the set.</summary>
    public bool Holds(AiRelease release) => rows.Any(r => r.Place == release.Place && r.Path == release.Path);

    /// <summary>Something of this place is released.</summary>
    public bool On(string? placeId) => rows.Any(r => r.Place == placeId);

    public bool Whole(string? placeId) => rows.Any(r => r.Place == placeId && r.Path == "/");

    /// <summary>The path lies in a release with "without asking" (decision 105).</summary>
    public bool Unasked(string? placeId, string? path) => RemotePath.Normalize(path, null) is { } clean && rows.Any(r => r.Place == placeId && r.NoAsk && RemotePath.IsInside(r.Path, clean));

    /// <summary>The highest folder at or above <paramref name="path"/> (cleaned) that is released with "without asking"; null when none is.</summary>
    public string? UnaskedRootOf(string placeId, string path) => rows.Where(r => r.Place == placeId && r.NoAsk && RemotePath.IsInside(r.Path, path)).Select(r => r.Path).OrderBy(p => p.Length).FirstOrDefault();

    /// <summary>The releases written at or below <paramref name="path"/>: where nothing stands, they are of a folder that is gone.</summary>
    public IReadOnlyList<AiRelease> At(string placeId, string path) => rows.Where(r => r.Place == placeId && RemotePath.IsInside(path, r.Path)).ToList();

    public bool Covers(string? placeId, string? path) => RemotePath.Normalize(path, null) is { } clean && rows.Any(r => r.Place == placeId && RemotePath.IsInside(r.Path, clean));

    public IReadOnlyList<string> Folders(string placeId) => rows.Where(r => r.Place == placeId).Select(r => r.Path).Order(StringComparer.Ordinal).ToList();

    /// <summary>The highest released folder at or above <paramref name="path"/> (cleaned), null when none is.</summary>
    public string? RootOf(string placeId, string path) => rows.Where(r => r.Place == placeId && RemotePath.IsInside(r.Path, path)).Select(r => r.Path).OrderBy(p => p.Length).FirstOrDefault();

    /// <summary>For a folder above a release: the names in it that lead to one, and nothing else.</summary>
    public IReadOnlyList<string> NamesBelow(string placeId, string dir)
    {
        var skip = dir == "/" ? 1 : dir.Length + 1;
        return rows.Where(r => r.Place == placeId && r.Path != dir && RemotePath.IsInside(dir, r.Path)).Select(r => r.Path[skip..].Split('/')[0]).Distinct().Order(StringComparer.Ordinal).ToList();
    }
}

/// <summary>
/// The table <c>files_ai_releases</c> (decision 93). A person's releases are read and changed by their own id only; a release follows the folder that is renamed or moved and ends with the one that is deleted (<c>owner</c> null: of everybody, for Shared;
/// an own folder and a machine are the acting person's alone, decision 100). A failure to follow is logged: it never stops the file operation that already happened.
/// </summary>
public sealed class AiReleases(NpgsqlDataSource db, TimeProvider clock, ILogger<AiReleases> log)
{
    public const int MaxPerPerson = 200;

    /// <summary>Nothing for a person who is not active: a blocked person's releases count for nothing, also for a job that is running (decision 97).</summary>
    public Task<List<AiRelease>> ListAsync(Guid person, CancellationToken ct) =>
        db.QueryAsync("select place_id, path, account, folder_id, no_ask from files_ai_releases r join users u on u.id = r.user_id and u.state = 'active' and u.hub_ended_at is null where r.user_id = $1 order by place_id, path",
            static r => new AiRelease(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetBoolean(4)), ct, person);

    /// <summary>False when the person has the most releases there may be.</summary>
    public async Task<bool> AddAsync(Guid person, string placeId, string path, string? account, string? folder, CancellationToken ct)
    {
        if (await db.ScalarAsync<long>("select count(*) from files_ai_releases where user_id = $1", ct, person) >= MaxPerPerson) return false;
        await db.ExecAsync("insert into files_ai_releases (user_id, place_id, path, account, created_at, folder_id) values ($1, $2, $3, $4, $5, $6) on conflict (user_id, place_id, path) do update set account = $4, folder_id = $6", ct,
            person, placeId, path, account, clock.GetUtcNow(), folder);
        return true;
    }

    public async Task<bool> RemoveAsync(Guid person, string placeId, string path, CancellationToken ct) =>
        await db.ExecAsync("delete from files_ai_releases where user_id = $1 and place_id = $2 and path = $3", ct, person, placeId, path) > 0;

    /// <summary>"Without asking" of exactly that release of this person; false when there is none.</summary>
    public async Task<bool> SetNoAskAsync(Guid person, string placeId, string path, bool noAsk, CancellationToken ct) =>
        await db.ExecAsync("update files_ai_releases set no_ask = $4 where user_id = $1 and place_id = $2 and path = $3", ct, person, placeId, path, noAsk) > 0;

    /// <summary>Everything a person released of one place: the machine is removed, Google Drive disconnected.</summary>
    public Task EndPlaceAsync(Guid person, string placeId, CancellationToken ct) => db.ExecAsync("delete from files_ai_releases where user_id = $1 and place_id = $2", ct, person, placeId);

    private static string Below(string path) => path.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").TrimEnd('/') + "/%";

    /// <summary>A folder is gone: the releases at and below it end.</summary>
    public async Task EndUnderAsync(string placeId, string path, Guid? owner)
    {
        try { await db.ExecAsync("delete from files_ai_releases where place_id = $1 and (path = $2 or path like $3 escape '\\') and ($4::uuid is null or user_id = $4)", CancellationToken.None, placeId, path, Below(path), owner); }
        catch (NpgsqlException e) { log.LogError("The releases for the AI could not be ended after a delete ({Type})", e.GetType().Name); }
    }

    /// <summary>A folder was renamed or moved: its releases go with it.</summary>
    public async Task FollowAsync(string placeId, string from, string to, Guid? owner)
    {
        if (from == "/") return;
        try
        {
            await db.ExecAsync("""
                with moved as (
                    delete from files_ai_releases where place_id = $1 and (path = $2 or path like $3 escape '\') and ($4::uuid is null or user_id = $4)
                    returning user_id, path, account, created_at, folder_id, no_ask)
                insert into files_ai_releases (user_id, place_id, path, account, created_at, folder_id, no_ask)
                select user_id, $1, $5 || substr(path, length($2) + 1), account, created_at, folder_id, no_ask from moved
                on conflict (user_id, place_id, path) do update set account = excluded.account, folder_id = excluded.folder_id, no_ask = excluded.no_ask
                """, CancellationToken.None, placeId, from, Below(from), owner, to);
        }
        catch (NpgsqlException e) { log.LogError("The releases for the AI did not follow a rename ({Type})", e.GetType().Name); }
    }
}
