using System.Collections.Concurrent;
using Base.Accounts;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web.Notifications;
using Files.Trash;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Files.Explorer;

/// <summary>
/// "My files" and the own recycle bin of a person who is deleted (decisions 66 and 121; the owner's words "both, as in Windows", which is keep or delete): base's delete dialog asks the administrator. <c>keep</c> gives them to that administrator alone (a careful default until the owner says who shall see them, <see cref="KeptIn"/>): into their own files under
/// "Frühere Personen/&lt;name&gt;", what was in the bin in a folder "Papierkorb" of it. <c>delete</c> removes both for good. A person without files is not asked about. It is done only after the delete, only when no such person exists any more, and never through a link;
/// the history of the administrator gets its line before and after, and what did not work is told them as a notification, because nobody could see it otherwise.
/// </summary>
public sealed class FormerPeople(LocalRoots roots, TrashBin bin, PlaceAccess access, NpgsqlDataSource db, Notifier notifier, TextCatalog texts, ILogger<FormerPeople> log) : IPersonDeleting
{
    public const string Keep = "keep", Delete = "delete", Folder = "Frühere Personen", BinFolder = "Papierkorb", Kind = "files.former";

    /// <summary>
    /// Where kept files go, the ONE switch: <see cref="FilePlaces.MineId"/>, the files of the administrator who deletes, or <see cref="FilePlaces.SharedId"/>, where everybody sees them. With the other place the words <c>files.person.keep</c> change, too.
    /// </summary>
    public static readonly string KeptIn = FilePlaces.MineId;

    private static readonly FilePlace Target = KeptIn == FilePlaces.SharedId ? new(FilePlaces.SharedId, PlaceAccess.SharedName) : new(FilePlaces.MineId, PlaceAccess.MineName);

    /// <summary>Who is being deleted by whom: asked while the person is still there, needed when they are gone.</summary>
    private readonly ConcurrentDictionary<Guid, (string Name, Guid Admin, string Language)> _going = new();

    public IReadOnlyList<PersonDeleteChoice> Choices(Guid personId) =>
        HasFiles(personId) || bin.HasOwn(personId) ? [new(Keep, "files.person.keep", IsDefault: true), new(Delete, "files.person.delete")] : [];

    private bool HasFiles(Guid person)
    {
        var folder = new DirectoryInfo(roots.FolderOf(FilePlaces.MineId, person));
        return folder.Exists && folder.LinkTarget is null && folder.EnumerateFileSystemInfos().Any();
    }

    public async ValueTask<string?> VetoAsync(Guid personId, Caller admin, CancellationToken ct)
    {
        var name = (await db.QueryAsync("select name from users where id = $1", static r => r.GetString(0), ct, personId)).FirstOrDefault();
        _going[personId] = (name ?? "", admin.UserId, admin.Language);
        return null;
    }

    public async Task OnDeletedAsync(Guid personId, string chosenKey, CancellationToken ct)
    {
        if (!_going.TryRemove(personId, out var who) || who.Admin == Guid.Empty) { log.LogError("The files of a deleted person were left as they are: it is not known who deleted them."); return; }
        if ((await db.QueryAsync("select 1 from users where id = $1", static r => r.GetInt32(0), ct, personId)).Count > 0) return;
        var name = RemotePath.SafeSegment(who.Name) && !who.Name.StartsWith('.') ? who.Name : personId.ToString("N")[..8];
        var (action, path) = chosenKey == Delete ? ("former_delete", name) : ("former_keep", "/" + Folder + "/" + name);
        // fail closed as every change (decision 9): what cannot be written down is not done, and the files stay where they are
        if (await access.StartedAsync(who.Admin, Target, action, path) is { } stopped) { await TellAsync(who, personId, name, stopped.Code, ct); return; }
        string? problem = null;
        try { problem = chosenKey == Delete ? await RemoveAsync(personId, ct) : await GiveAsync(personId, who.Admin, name, ct); }
        catch (Exception e) when (e is RemoteFileException or FileRuleException or IOException or UnauthorizedAccessException) { problem = FileErrors.Code(e); }
        await access.AuditAsync(who.Admin, Target, action, path, problem is null ? "ok" : "failed", problem);
        if (problem is not null) await TellAsync(who, personId, name, problem, ct);
    }

    private async Task<string?> RemoveAsync(Guid person, CancellationToken ct)
    {
        if (HasFiles(person)) Directory.Delete(roots.FolderOf(FilePlaces.MineId, person), recursive: true);          // a link inside goes as the link it is
        var (purged, tried) = await bin.PurgeAllAsync(person, FilePlaces.MineId, ct);
        return purged < tried ? "failed" : null;
    }

    /// <summary>The folder with a name that is free, in a folder that is free too: a file may already be called "Frühere Personen".</summary>
    private async Task<string?> GiveAsync(Guid person, Guid admin, string name, CancellationToken ct)
    {
        var to = KeptIn == FilePlaces.SharedId ? roots.Shared : roots.Mine(admin);
        var parent = Folder;
        for (var n = 2; ; n++)
        {
            try { to.MakeDirectories(parent); break; }
            catch (RemoteFileException e) when (e.Error == RemoteFileError.Exists && n < 100) { parent = TrashBin.Numbered(Folder, n, isDir: true); }
        }
        var target = "";
        for (var n = 1; ; n++)
        {
            target = parent + "/" + (n == 1 ? name : TrashBin.Numbered(name, n, isDir: true));
            try
            {
                if (HasFiles(person)) to.MoveIn(roots.FolderOf(FilePlaces.MineId, person), target);
                else to.MakeDirectory(target);
                break;
            }
            catch (RemoteFileException e) when (e.Error == RemoteFileError.Exists && n < 100) { /* the name is taken: the next one */ }
        }
        if (!bin.HasOwn(person)) return null;
        var binFolder = to.Lstat(target + "/" + BinFolder) is null ? BinFolder : TrashBin.Numbered(BinFolder, 2, isDir: true);
        return await bin.HandOverAsync(person, to, target + "/" + binFolder, ct) > 0 ? "failed" : null;
    }

    private async Task TellAsync((string Name, Guid Admin, string Language) who, Guid person, string name, string code, CancellationToken ct)
    {
        log.LogError("The files of a deleted person could not be moved or removed ({Code}); what is left stays where it is.", code);
        var words = texts.For(who.Language);
        string Plain(string key) => System.Net.WebUtility.HtmlDecode(System.Text.Encoding.UTF8.GetString(words.Get(key)));
        try
        {
            await notifier.SendAsync(who.Admin, new NotificationDraft(Kind, Plain("files.former.title"), Plain("files.former.text").Replace("{name}", name.Length > 60 ? name[..60] : name, StringComparison.Ordinal).Replace("{folder}", "people/" + person.ToString("N"), StringComparison.Ordinal),
                "/files/history", "danger", "former-" + person.ToString("N")), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogError("The administrator could not be told ({Type})", e.GetType().Name); }
    }
}
