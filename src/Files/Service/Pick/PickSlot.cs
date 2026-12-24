using Base.Accounts;
using Base.Core;
using Base.Service;
using Files.Explorer;
using Npgsql;

namespace Files.Pick;

/// <summary>What the person chose on the save page: the place and the folder they stood in, which row (<c>here</c>, <c>suggest</c> or <c>new</c>), the name of the file, the names of the suggested and of the new folder, and the size the app announced.</summary>
public sealed record SlotInput(string? App, string? Place, string? Path, string? Dest, string? Name, string? NewDir, string? Suggest, long Size);

/// <summary>
/// "Hier speichern" of the save page (decision 74): one slot for one file. The place may not be a root place, a machine only when the person lets Files write there (decision 139) (the same gate as every change), the announced size may not be over <c>files.max_mb</c>, the name must be a name. The folder is the
/// one the person stands in (<c>here</c>, it must be there), a new one inside it (<c>new</c>) or the suggested "Aus {app}" in My files (<c>suggest</c>, only at the top of My files): a folder that is not there is made when the bytes arrive, not now, so cancelling leaves nothing behind. The slot binds
/// person, subject, app, place, folder, name and the announced size and lives ten minutes (<see cref="PickStore"/>). Counted per person and minute (30).
/// </summary>
[NoTool("a slot lets another app put a file into Files: a step the person takes in the save window")]
public sealed class MakeSlot(PlaceAccess access, PickApps apps, HubPeople hub, NpgsqlDataSource db, TimeProvider clock) : Service<SlotInput, string>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<string>> Run(Call<SlotInput> c)
    {
        if (!access.Within(c.UserId, "pick", 30)) return FileErrors.Of("rate_limited");
        if (await apps.FindAsync(c.In.App, PickScopes.Save, c.Ct) is not { } app) return FileErrors.Of("pick_not_connected");
        if (await hub.SubOfAsync(c.UserId, c.Ct) is not { Length: > 0 } sub) return FileErrors.Of("pick_no_subject");          // a slot is bound to the hub subject
        if (!RemotePath.ValidName(c.In.Name) || c.In.Size < 0) return FileErrors.Of("invalid_name");
        OpenedPlace opened;
        try { opened = await access.OpenAsync(c.UserId, c.In.Place, null, null, c.Ct); }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        await using var session = opened.Session;
        var place = opened.Place;
        if (place.Root) return FileErrors.Of("save_place");
        try
        {
            var config = await access.Settings.ReadAsync(c.Ct);
            if (await access.WriteGateAsync(c.UserId, place, "keep", c.In.Path) is { } denied) return denied;
            if (c.In.Size > config.MaxBytes) return FileErrors.Of("too_large");
            var here = RemotePath.Normalize(string.IsNullOrEmpty(c.In.Path) ? "/" : c.In.Path, null);
            if (here is null) return FileErrors.Of("invalid_path");
            if (here != "/" && await session.StatAsync(here, follow: true, c.Ct) is not { Kind: RemoteKind.Directory }) return FileErrors.Of("not_found");
            string folder;
            switch (c.In.Dest)
            {
                case "suggest":
                    if (place.Id != FilePlaces.MineId || here != "/" || !RemotePath.ValidName(c.In.Suggest)) return FileErrors.Of("invalid_request");
                    folder = RemotePath.Join("/", c.In.Suggest!);
                    break;
                case "new":
                    if (!RemotePath.ValidName(c.In.NewDir)) return FileErrors.Of("invalid_name");
                    folder = RemotePath.Join(here, c.In.NewDir!);
                    break;
                case "here":
                    folder = here;
                    break;
                default:
                    return FileErrors.Of("invalid_request");
            }
            if (folder != here && await session.StatAsync(folder, follow: true, c.Ct) is { Kind: not RemoteKind.Directory }) return FileErrors.Of("not_a_directory");
            var token = await PickStore.AddSlotAsync(db, c.UserId, sub, app, place.Id, folder, c.In.Name!, c.In.Size, clock.GetUtcNow(), c.Ct);
            return token is null ? FileErrors.Of("busy") : token;
        }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
    }
}
