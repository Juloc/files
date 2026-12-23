using System.Collections.Concurrent;
using Base.Accounts;
using Base.Data;
using Base.Service;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Files.Explorer;

/// <summary>
/// "My files" of a person who is deleted (decisions 66 and 121; the owner's words "both, as in Windows"): base's delete dialog asks the administrator. <c>keep</c> moves the folder into Shared under "Frühere Personen/&lt;name&gt;", <c>delete</c> removes it for good.
/// A person without files is not asked about. The folder is touched only after the delete, only when no such person exists any more, and never when it is a link; the history of the administrator gets its line before and after.
/// </summary>
public sealed class FormerPeople(LocalRoots roots, PlaceAccess access, NpgsqlDataSource db, ILogger<FormerPeople> log) : IPersonDeleting
{
    public const string Keep = "keep", Delete = "delete", Folder = "Frühere Personen";
    private static readonly FilePlace Shared = new(FilePlaces.SharedId, PlaceAccess.SharedName);

    /// <summary>Who is being deleted by whom: asked while the person is still there, needed when they are gone.</summary>
    private readonly ConcurrentDictionary<Guid, (string Name, Guid Admin)> _going = new();

    public IReadOnlyList<PersonDeleteChoice> Choices(Guid personId) =>
        HasFiles(personId) ? [new(Keep, "files.person.keep", IsDefault: true), new(Delete, "files.person.delete")] : [];

    private bool HasFiles(Guid person)
    {
        var folder = new DirectoryInfo(roots.FolderOf(FilePlaces.MineId, person));
        return folder.Exists && folder.LinkTarget is null && folder.EnumerateFileSystemInfos().Any();
    }

    public async ValueTask<string?> VetoAsync(Guid personId, Caller admin, CancellationToken ct)
    {
        var name = (await db.QueryAsync("select name from users where id = $1", static r => r.GetString(0), ct, personId)).FirstOrDefault();
        _going[personId] = (name ?? "", admin.UserId);
        return null;
    }

    public async Task OnDeletedAsync(Guid personId, string chosenKey, CancellationToken ct)
    {
        _going.TryRemove(personId, out var who);
        if (!HasFiles(personId) || (await db.QueryAsync("select 1 from users where id = $1", static r => r.GetInt32(0), ct, personId)).Count > 0) return;
        var name = RemotePath.SafeSegment(who.Name ?? "") && !who.Name!.StartsWith('.') ? who.Name! : personId.ToString("N")[..8];
        var (action, path) = chosenKey == Delete ? ("former_delete", name) : ("former_keep", "/" + Folder + "/" + name);
        // fail closed as every change (decision 9): what cannot be written down is not done, and the folder stays where it is
        if (who.Admin != Guid.Empty && await access.StartedAsync(who.Admin, Shared, action, path) is { } stopped) { log.LogError("The files of a deleted person were left as they are: {Code}", stopped.Code); return; }
        try
        {
            var folder = roots.FolderOf(FilePlaces.MineId, personId);
            if (chosenKey == Delete) Directory.Delete(folder, recursive: true);          // a link inside goes as the link it is
            else
            {
                roots.Shared.MakeDirectories(Folder);
                for (var n = 1; ; n++)
                {
                    try { roots.Shared.MoveIn(folder, $"{Folder}/{(n == 1 ? name : Trash.TrashBin.Numbered(name, n, isDir: true))}"); break; }
                    catch (RemoteFileException e) when (e.Error == RemoteFileError.Exists && n < 100) { /* the name is taken: the next one */ }
                }
            }
            if (who.Admin != Guid.Empty) await access.AuditAsync(who.Admin, Shared, action, path, "ok");
        }
        catch (Exception e) when (e is RemoteFileException or IOException or UnauthorizedAccessException)
        {
            log.LogError("The files of a deleted person could not be moved or removed ({Type}); they stay where they are.", e.GetType().Name);
            if (who.Admin != Guid.Empty) await access.AuditAsync(who.Admin, Shared, action, path, "failed", FileErrors.Code(e));
        }
    }
}
