using System.Text;
using Base.Data;
using Base.Core;
using Base.Service;
using Base.Ui;
using Files.Explorer;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Files.People;

/// <summary>
/// The folders of persons who no longer exist (decision 66, until base offers a hook in its delete dialog): <c>people/&lt;id&gt;</c> under BASE_DATA whose id is no person of the base any more. The administrator may keep one (it moves into
/// <c>shared/&lt;Former people&gt;/&lt;short id&gt;</c>, a name that cannot clash) or delete it for good. Every step refuses an id that is no guid, an id of a LIVING person (their folder is never touched here), a folder that is not there and a folder that is a link.
/// The history (<c>files_audit</c>) gets "started" before the step (fail-closed) and the result after. Never a name of a file, only the short id.
/// </summary>
public sealed class FormerPeople(LocalRoots roots, NpgsqlDataSource db, FileAudit audit, TextCatalog texts, ILogger<FormerPeople> log)
{
    public const string FolderKey = "files.former_people";

    private string PeopleRoot => Path.Combine(roots.DataDirectory, "people");

    public static string Short(Guid id) => id.ToString("N")[..8];

    /// <summary>The folders under people/ whose name is a guid of no living person, with size and file count; ordered by id.</summary>
    public async Task<List<FormerPersonView>> ListAsync(CancellationToken ct)
    {
        var found = new List<Guid>();
        if (Directory.Exists(PeopleRoot))
            foreach (var dir in new DirectoryInfo(PeopleRoot).EnumerateDirectories())
                if (!dir.Attributes.HasFlag(FileAttributes.ReparsePoint) && dir.Name.Length == 32 && Guid.TryParseExact(dir.Name, "N", out var id)) found.Add(id);
        if (found.Count == 0) return [];
        var alive = (await db.QueryAsync("select id from users where id = any($1)", r => r.GetGuid(0), ct, found.ToArray())).ToHashSet();
        var list = new List<FormerPersonView>();
        foreach (var id in found.Where(i => !alive.Contains(i)).OrderBy(i => i))
        {
            var (bytes, files) = await Task.Run(() => FolderSize.MeasureWithFiles(roots.FolderOf(FilePlaces.MineId, id), ct), ct);
            list.Add(new FormerPersonView(id, bytes, files));
        }
        return list;
    }

    /// <summary>Checks the id and the folder; the folder's path or the error.</summary>
    private async Task<(string? Folder, Guid Id, Error? Error)> ResolveAsync(string? text, CancellationToken ct)
    {
        if (text is null || text.Length is not (32 or 36) || !Guid.TryParse(text, out var id)) return (null, default, FileErrors.Of("invalid_request"));
        if (await db.ScalarAsync<bool>("select exists (select 1 from users where id = $1)", ct, id)) return (null, id, FileErrors.Of("person_alive"));
        var folder = roots.FolderOf(FilePlaces.MineId, id);
        var info = new DirectoryInfo(folder);
        if (!info.Exists) return (null, id, FileErrors.Of("not_found"));       // first: Attributes of a missing folder is -1, which reads as every flag
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return (null, id, FileErrors.Of("invalid_path"));
        return (folder, id, null);
    }

    private static readonly FilePlace Shared = new(FilePlaces.SharedId, PlaceAccess.SharedName);

    private async Task<Error?> StartedAsync(Guid actor, string action, Guid id)
    {
        try { await audit.AddAsync(actor, Shared.Id, Shared.Name, action, "people/" + Short(id), "started"); return null; }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { log.LogError("The history of the files was not written ({Type}): {Action} was not done", e.GetType().Name, action); return FileErrors.Of("audit_failed"); }
    }

    private async Task DoneAsync(Guid actor, string action, Guid id, string result, string? detail = null)
    {
        try { await audit.AddAsync(actor, Shared.Id, Shared.Name, action, "people/" + Short(id), result, detail); }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { log.LogError("The history of the files could not be written ({Type}), action {Action}", e.GetType().Name, action); }
    }

    /// <summary>Moves the folder into <c>shared/&lt;name of the key&gt;/&lt;short id&gt;</c> (the whole id when the short one is taken); the path inside Shared.</summary>
    public async Task<Result<string>> KeepAsync(Guid actor, string? idText, string? language, CancellationToken ct)
    {
        var (folder, id, error) = await ResolveAsync(idText, ct);
        if (error is not null) return error;
        var name = Encoding.UTF8.GetString(texts.For(language).Get(FolderKey));
        if (await StartedAsync(actor, "former_keep", id) is { } stop) return stop;
        try
        {
            var parent = Path.Combine(roots.FolderOf(FilePlaces.SharedId, actor), name);
            var parentInfo = new DirectoryInfo(parent);
            if (parentInfo.Exists && parentInfo.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("link");
            Directory.CreateDirectory(parent);
            var target = Path.Combine(parent, Short(id));
            if (Directory.Exists(target) || File.Exists(target)) target = Path.Combine(parent, id.ToString("N"));
            if (Directory.Exists(target) || File.Exists(target)) { await DoneAsync(actor, "former_keep", id, "failed", "exists"); return FileErrors.Of("exists"); }
            Directory.Move(folder!, target);
            await DoneAsync(actor, "former_keep", id, "ok");
            return "/" + name + "/" + Path.GetFileName(target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogError("A former person's folder could not be kept ({Type})", e.GetType().Name);
            await DoneAsync(actor, "former_keep", id, "failed");
            return FileErrors.Of("failed");
        }
    }

    /// <summary>Removes the folder for good.</summary>
    public async Task<Result<None>> DeleteAsync(Guid actor, string? idText, CancellationToken ct)
    {
        var (folder, id, error) = await ResolveAsync(idText, ct);
        if (error is not null) return error;
        if (await StartedAsync(actor, "former_delete", id) is { } stop) return stop;
        try { Directory.Delete(folder!, recursive: true); }       // a link inside goes as a link, its target stays
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogError("A former person's folder could not be deleted ({Type})", e.GetType().Name);
            await DoneAsync(actor, "former_delete", id, "failed");
            return FileErrors.Of("failed");
        }
        await DoneAsync(actor, "former_delete", id, "ok");
        return new None();
    }
}
