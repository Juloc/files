using Base.Data;
using Files.Explorer;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Files.Tools;

/// <summary>
/// The fingerprints of what an AI's copy or move made (table <c>files_ai_marks</c>, decision 98). Before the job the shape of every source is taken (names, kinds and sizes); after it an entry gets its mark (<see cref="AiVersion"/>) only when what
/// arrived has that shape. An entry without a mark is never taken back.
/// </summary>
public sealed class AiMarks(NpgsqlDataSource db, TimeProvider clock, ILogger<AiMarks> log)
{
    /// <summary>The shape of each source, by the path it is going to arrive at.</summary>
    public static async Task<Dictionary<string, string>> ShapesAsync(IFileSession source, IReadOnlyList<string> paths, string dir, CancellationToken ct)
    {
        var shapes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in paths)
            if (await TryAsync(() => AiVersion.ShapeAsync(source, path, ct)) is { } shape) shapes[RemotePath.Join(dir, RemotePath.NameOf(path))] = shape;
        return shapes;
    }

    /// <summary>Stores the marks of what arrived as it was going to.</summary>
    public async Task KeepAsync(Guid person, Guid job, IFileSession target, IReadOnlyDictionary<string, string> shapes, CancellationToken ct)
    {
        foreach (var (path, shape) in shapes)
        {
            if (await TryAsync(() => AiVersion.ShapeAsync(target, path, ct)) != shape) continue;
            if (await TryAsync(() => AiVersion.MarkAsync(target, path, ct)) is not { } mark) continue;
            // a mark that cannot be stored never fails the job that already did its work: that entry is just not taken back
            try { await db.ExecAsync("insert into files_ai_marks (job_id, user_id, path, mark, created_at) values ($1, $2, $3, $4, $5) on conflict (job_id, path) do nothing", ct, job, person, path, mark, clock.GetUtcNow()); }
            catch (NpgsqlException e) { log.LogError("The mark of a copy or move could not be stored ({Type})", e.GetType().Name); }
        }
    }

    /// <summary>The marks of one job of this person, by path.</summary>
    public async Task<Dictionary<string, string>> OfJobAsync(Guid person, Guid job, CancellationToken ct) =>
        (await db.QueryAsync("select path, mark from files_ai_marks where job_id = $1 and user_id = $2", static r => (Path: r.GetString(0), Mark: r.GetString(1)), ct, job, person))
        .ToDictionary(x => x.Path, x => x.Mark, StringComparer.Ordinal);

    /// <summary>What cannot be looked at (too large a tree, gone, refused) has no fingerprint; that only means it is not taken back.</summary>
    private static async Task<string?> TryAsync(Func<Task<string?>> look)
    {
        try { return await look(); }
        catch (Exception e) when (e is FileRuleException or RemoteFileException or PlaceProblem) { return null; }
    }
}
