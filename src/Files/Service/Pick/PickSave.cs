using Base.Accounts;
using Base.Core;
using Base.Service;
using Files.Explorer;
using Microsoft.AspNetCore.Http;
using Npgsql;

namespace Files.Pick;

/// <summary>What the door hands the service: the connection and app of the key that passed, the slot, the subject, the bytes and the length the request announced (null when it did not).</summary>
public sealed record StoreInput(Guid Connection, string App, string? Slot, string? Sub, Stream Body, long? Length);

/// <summary>Where the file went: the place, the path and the name it got (it may differ from the name asked for).</summary>
public sealed record SavedView(string Place, string Path, string Name);

/// <summary>
/// <c>PUT /api/files/v1/save/{slot}</c> (decision 74): the consumer's server puts the bytes of one file where the person chose. The slot is taken in one statement and used up (<see cref="PickStore.TakeSlotAsync"/>), a wrong app, subject or time is the same <c>not_found</c>. The body may not
/// be larger than the size the slot announced (a longer <c>Content-Length</c> is <c>too_large</c> before a byte is read, a longer stream stops at the limit and leaves nothing behind) nor larger than the setting <c>files.max_mb</c>. The folder is made when it is missing (one level: the
/// suggested "Aus {app}" or the person's new folder; its parent must be there), a machine only when the person lets Files write there (decision 139). A name that exists gets " (2)", " (3)" ... before its extension and nothing is overwritten. The bytes go under a temporary name and are renamed when all arrived,
/// as an upload does. The history gets "started" before and the result after, with the app's name ("saved from {app}"). A root place is never written.
/// </summary>
public sealed class StoreSave(PlaceAccess access, HubPeople hub, NpgsqlDataSource db, TimeProvider clock) : Service<StoreInput, SavedView>
{
    public const int MaxTries = 99;

    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    /// <summary>"Name (2).ext": the number goes before the last extension of a name that has a stem (a dot file has none).</summary>
    public static string Numbered(string name, int n)
    {
        var dot = name.LastIndexOf('.');
        return dot > 0 ? $"{name[..dot]} ({n}){name[dot..]}" : $"{name} ({n})";
    }

    protected override async ValueTask<Result<SavedView>> Run(Call<StoreInput> c)
    {
        if (await PickStore.TakeSlotAsync(db, c.In.Slot, c.In.Connection, c.In.App, c.In.Sub, clock.GetUtcNow(), c.Ct) is not { } slot) return FileErrors.Of("not_found");
        // the person who chose the folder must still be there and active when the bytes move
        if (await hub.SubOfAsync(slot.UserId, c.Ct) != slot.Sub) return FileErrors.Of("not_found");
        if (c.In.Length is { } announced && announced > slot.MaxBytes) return FileErrors.Of("too_large");
        if (!access.Enter(slot.UserId, "transfer", PlaceAccess.MaxStreams)) return FileErrors.Of("busy");
        string? target = null;
        OpenedPlace? opened = null;
        try
        {
            try { opened = await access.OpenOnBehalfAsync(slot.UserId, slot.Place, null, null, c.Ct); }
            catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
            var place = opened.Place;
            var session = opened.Session;
            if (place.Root) return FileErrors.Of("save_place");
            var config = await access.Settings.ReadAsync(c.Ct);
            if (await access.WriteGateAsync(slot.UserId, place, "keep", slot.Folder) is { } denied) return denied;
            if (!RemotePath.ValidName(slot.Name) || RemotePath.Normalize(slot.Folder, null) is not { } folder) return FileErrors.Of("invalid_name");
            try
            {
                var there = await session.StatAsync(folder, follow: true, c.Ct);
                if (there is null)
                {
                    // one level: the parent must be a folder that is there
                    var parent = await session.StatAsync(RemotePath.Parent(folder), follow: true, c.Ct);
                    if (parent is not { Kind: RemoteKind.Directory } || !RemotePath.ValidName(RemotePath.NameOf(folder))) return FileErrors.Of("not_found");
                    if (await access.StartedAsync(slot.UserId, place, "mkdir", folder, 1, Changes.Level(place)) is { } stoppedFolder) return stoppedFolder;
                    await session.CreateDirectoryAsync(folder, c.Ct);
                    await access.AuditAsync(slot.UserId, place, "mkdir", folder, "ok", slot.App, 1);
                }
                else if (there.Kind != RemoteKind.Directory) return FileErrors.Of("not_a_directory");

                var limit = Math.Min(slot.MaxBytes, config.MaxBytes);
                for (var n = 1; n <= MaxTries; n++)
                {
                    var name = n == 1 ? slot.Name : Numbered(slot.Name, n);
                    if (!RemotePath.ValidName(name)) return FileErrors.Of("invalid_name");
                    target = RemotePath.Join(folder, name);
                    if (await session.StatAsync(target, follow: false, c.Ct) is not null) continue;
                    if (await access.StartedAsync(slot.UserId, place, "keep", target, 1, slot.App) is { } stopped) return stopped;
                    var read = false;
                    try
                    {
                        await FileTransfer.WriteAtomicAsync(session, target, c.In.Body, overwrite: false, limit, FileLimits.Default.BufferSize, _ => read = true, c.Ct);
                    }
                    catch (RemoteFileException ex) when (ex.Error == RemoteFileError.Exists && !read) { continue; }          // somebody was faster before a byte was read: the next number. After that the bytes are gone (a second try would save an empty file): it is `exists`, and the app sends them again
                    await access.AuditAsync(slot.UserId, place, "keep", target, "ok", slot.App, 1);
                    return new SavedView(place.Id, target, name);
                }
                return FileErrors.Of("exists");
            }
            catch (BadHttpRequestException) { await access.AuditAsync(slot.UserId, place, "keep", target ?? slot.Folder, "failed", "too_large"); return FileErrors.Of("too_large"); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                await access.AuditAsync(slot.UserId, place, "keep", target ?? slot.Folder, "failed", FileErrors.Code(e));
                return FileErrors.Of(e);
            }
        }
        finally
        {
            access.Leave(slot.UserId, "transfer");
            if (opened is not null) await opened.Session.DisposeAsync();
        }
    }
}
