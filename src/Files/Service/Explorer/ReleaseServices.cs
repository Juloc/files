using Base.Core;
using Base.Service;

namespace Files.Explorer;

// Releasing for the AI is a person's act (decision 93): these are no tools, and they refuse a caller that did not come in a browser (a token, the hub's approval, a rule).

/// <summary>The person's own releases, for the menu of a folder and the list in the settings. A release of Google Drive made for another account than the connected one is not listed (it counts for nothing).</summary>
[NoTool("what is released for the AI is the person's own decision")]
public sealed class ReadAiReleases(AiReleases releases, Files.Drive.DrivePlace drive, PlaceAccess access) : Service<None, IReadOnlyList<AiRelease>>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<IReadOnlyList<AiRelease>>> Run(Call<None> c)
    {
        if (c.Caller.Via != Via.Browser) return FileErrors.Of("ai_person_only");
        var rows = await releases.ListAsync(c.UserId, c.Ct);
        access.DropReplaced(c.UserId, rows);
        if (rows.Any(r => r.Place == FilePlaces.DriveId))
        {
            var account = await drive.AccountAsync(c.UserId, c.Ct);
            rows.RemoveAll(r => r.Place == FilePlaces.DriveId && (account is null || r.Account != account));
        }
        return rows;
    }
}

/// <summary>Releases a folder of one of the person's places (or the whole place, "/") for the AI, or ends exactly that release. A root place is never released. Both stand in the history.</summary>
[NoTool("an AI never releases anything for itself")]
public sealed class SetAiRelease(PlaceAccess access, AiReleases releases, Files.Drive.DrivePlace drive) : Service<AiReleaseInput, None>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { Danger = Danger.Dangerous };          // it hands out a right (SVC-02)

    protected override Error? Validate(AiReleaseInput i)
    {
        var v = new Validator();
        if (string.IsNullOrEmpty(i.Place) || i.Place.Length > 64) v.Fail("place", Validator.NotValid);
        if (RemotePath.Normalize(i.Path, null) is null) v.Fail("path", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<AiReleaseInput> c)
    {
        if (c.Caller.Via != Via.Browser) return FileErrors.Of("ai_person_only");
        if (!access.Within(c.UserId, "write", 120)) return FileErrors.Of("rate_limited");
        var path = RemotePath.Normalize(c.In.Path, null)!;
        var place = (await access.PlacesAsync(c.UserId, c.Ct)).FirstOrDefault(p => p.Id == c.In.Place);
        if (!c.In.Released)
        {
            // ending needs no place: a release of a place that is gone is ended too
            if (await releases.RemoveAsync(c.UserId, c.In.Place!, path, c.Ct))
                await access.AuditAsync(c.UserId, place ?? new FilePlace(c.In.Place!, c.In.Place!), "ai_end", path, "ok");
            return new None();
        }
        if (place is null) return FileErrors.Of("connection_not_found");
        if (place.Root) return FileErrors.Of("root_never_ai");
        var account = place.Id == FilePlaces.DriveId ? await drive.AccountAsync(c.UserId, c.Ct) : null;
        // a folder of an own place is bound to the folder that is there now, so there has to be one
        var folder = access.FolderOf(c.UserId, place.Id, path);
        if (folder is null && FilePlaces.IsLocal(place.Id) && path != "/") return FileErrors.Of("not_found");
        if (!await releases.AddAsync(c.UserId, place.Id, path, account, folder, c.Ct)) return FileErrors.Of("too_many_releases");
        await access.AuditAsync(c.UserId, place, "ai_release", path, "ok");
        return new None();
    }
}

/// <summary>
/// "Without asking" for one release of a machine or the NAS (decision 105): the AI then makes, renames, copies and moves there without the person's yes. Only the person switches it, in the browser; it stands in the history.
/// </summary>
[NoTool("an AI never frees itself from asking")]
public sealed class SetAiNoAsk(PlaceAccess access, AiReleases releases) : Service<AiNoAskInput, None>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { Danger = Danger.Dangerous };          // it hands out a right (SVC-02)

    protected override async ValueTask<Result<None>> Run(Call<AiNoAskInput> c)
    {
        if (c.Caller.Via != Via.Browser) return FileErrors.Of("ai_person_only");
        if (!access.Within(c.UserId, "write", 120)) return FileErrors.Of("rate_limited");
        if (!PlaceAccess.IsMachine(c.In.Place) || c.In.Place!.Length > 64 || RemotePath.Normalize(c.In.Path, null) is not { } path) return FileErrors.Of("invalid_request");
        if (!await releases.SetNoAskAsync(c.UserId, c.In.Place, path, c.In.NoAsk, c.Ct)) return FileErrors.Of("not_found");
        var place = (await access.PlacesAsync(c.UserId, c.Ct)).FirstOrDefault(p => p.Id == c.In.Place) ?? new FilePlace(c.In.Place, c.In.Place);
        await access.AuditAsync(c.UserId, place, c.In.NoAsk ? "ai_noask_on" : "ai_noask_off", path, "ok");
        return new None();
    }
}
