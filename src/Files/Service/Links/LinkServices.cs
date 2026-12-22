using Base.Accounts;
using Base.Core;
using Base.Service;
using Files.Explorer;
using Npgsql;

namespace Files.Links;

/// <summary>
/// Makes a share link for ONE file of the person's own places (decision 32): the person must be able to read it now, it must be a file (a folder is <c>not_a_file</c>), and only the app's own places (My files, Shared) can be shared, because a link
/// is opened by a stranger and must never make the server open a connection to a machine. One, seven or thirty days; at most 20 live links per file. It hands a file to anybody who has the address, so it is a critical step (AUTH-15, decision 72): the form that posts it
/// carries the purpose and without it the page asks "Really?" and changes nothing (the input is checked first). The token is 256 random bits made by the base (<see cref="FileRules.NewToken"/>) and comes back ONCE; only its hash is stored, and the history
/// (<c>files_audit</c>) names the file and the days, never the token (FILE-04).
/// // stopgap until base offers path share links (C-14): the base shares only the files it stores itself, by id.
/// </summary>
[NoTool("a public link hands a file out: the browser's step is confirmed by its button; the AI's tool is Files.Tools.CreateLink, asked each time (decision 92)")]
public sealed class CreateLink(PlaceAccess access, NpgsqlDataSource db, TimeProvider clock) : Service<LinkInput, NewLink>
{
    /// <summary>The purpose of the "Really?" (AUTH-15): the form of the link dialog carries it as <c>_confirms</c>.</summary>
    public const string Purpose = "files.link";

    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { StepUp = Purpose };

    protected override Error? Validate(LinkInput i)
    {
        var v = new Validator();
        if (string.IsNullOrEmpty(i.Place) || i.Place.Length > 64) v.Fail("place", Validator.NotValid);
        if (RemotePath.Normalize(i.Path, null) is not { } p || p == "/") v.Fail("path", Validator.NotValid);
        if (!LinkStore.DaysOk(i.Days)) v.Fail("days", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<NewLink>> Run(Call<LinkInput> c) => await ForAsync(c.Caller, c.In, c.Ct);

    /// <summary>The same step for the browser and for the AI's tool in <c>Files.Tools</c>.</summary>
    internal async Task<Result<NewLink>> ForAsync(Caller caller, LinkInput i, CancellationToken ct, string? version = null)
    {
        var user = caller.UserId;
        if (!access.Within(user, "write", 120)) return FileErrors.Of("rate_limited");
        if (!FilePlaces.IsLocal(i.Place)) return FileErrors.Of("link_place");
        var file = RemotePath.Normalize(i.Path, null)!;
        OpenedPlace opened;
        try { opened = await access.OpenForAsync(caller, i.Place, null, null, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        await using var session = opened.Session;
        var place = opened.Place;
        try
        {
            var entry = await session.StatAsync(file, follow: true, ct);
            if (entry is null) return FileErrors.Of("not_found");
            if (entry.Kind != RemoteKind.File) return FileErrors.Of("not_a_file");
            // what the person approved for the AI: the link below is stored with the size and time of this very look (decision 96)
            if (version is not null && await Files.Tools.AiVersion.OfAsync(session, file, entry, follow: true, ct) != version) return FileErrors.Of("changed");
            if (await access.StartedAsync(user, place, "link", file, 1) is { } stopped) return stopped;
            var now = clock.GetUtcNow();
            var expires = now.AddDays(i.Days);
            var (token, hash) = FileRules.NewToken();
            var id = Guid.NewGuid();
            if (!await LinkStore.AddAsync(db, user, place.Id, file, id, hash, entry.Size, entry.Modified, now, expires, ct))
            {
                await access.AuditAsync(user, place, "link", file, "failed", "too_many_links");
                return FileErrors.Of("too_many_links");
            }
            await access.AuditAsync(user, place, "link", file, "ok", i.Days + "d", 1);
            return new NewLink(id, LinkStore.UrlOf(token), expires);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await access.AuditAsync(user, place, "link", file, "failed", FileErrors.Code(e));
            return FileErrors.Of(e);
        }
    }
}

/// <summary>
/// The live links of the person, newest first: of one file when a path is given (as the link dialog asks), otherwise ALL of the person's links (or those of one place), each with its place, path, expiry and downloads: the list of "my links" (F11). The address is
/// never in the list (only the hash of the token is stored); another person's file and links are never in it.
/// </summary>
[Tool(Main = true)]
public sealed class ListLinks(NpgsqlDataSource db, TimeProvider clock, PlaceAccess access) : Service<LinkQuery, IReadOnlyList<LinkView>>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ForeignText = true, ReadsOnly = true };

    protected override Error? Validate(LinkQuery i)
    {
        var v = new Validator();
        if (i.Place is { Length: > 64 }) v.Fail("place", Validator.NotValid);
        if (!string.IsNullOrEmpty(i.Path))
        {
            if (string.IsNullOrEmpty(i.Place)) v.Fail("place", Validator.NotValid);
            if (RemotePath.Normalize(i.Path, null) is not { } p || p == "/") v.Fail("path", Validator.NotValid);
        }
        return v.Error;
    }

    protected override async ValueTask<Result<IReadOnlyList<LinkView>>> Run(Call<LinkQuery> c)
    {
        var released = await access.ReleasedAsync(c.Caller, c.Ct);
        if (released is not null && (!released.Any || (!string.IsNullOrEmpty(c.In.Place) && !released.On(c.In.Place)) || (!string.IsNullOrEmpty(c.In.Path) && !released.Covers(c.In.Place, c.In.Path)))) return FileErrors.Of("not_released");
        var links = string.IsNullOrEmpty(c.In.Path)
            ? await LinkStore.ListAllAsync(db, c.UserId, string.IsNullOrEmpty(c.In.Place) ? null : c.In.Place, clock.GetUtcNow(), c.Ct)
            : await LinkStore.ListAsync(db, c.UserId, c.In.Place!, RemotePath.Normalize(c.In.Path, null)!, clock.GetUtcNow(), c.Ct);
        return released is null ? links : Files.Tools.AiAnswer.Page(links.Where(l => released.Covers(l.Place, l.Path)).ToList(), c.In.From).Items.ToList();
    }
}

/// <summary>Takes a link of the person back: it stops opening at once, and the history says so (the file, never the token). Another person's link, and one that is not there, are the same <c>not_found</c>.</summary>
[NoTool("the AI's tool is Files.Tools.EndLink (decision 92)")]
public sealed class DeleteLink(PlaceAccess access, NpgsqlDataSource db) : Service<string, None>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override Error? Validate(string id)
    {
        var v = new Validator();
        if (!Guid.TryParse(id, out _)) v.Fail("id", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<string> c) => await ForAsync(c.Caller, c.In, c.Ct);

    /// <summary>The same step for the browser and for the AI's tool in <c>Files.Tools</c>.</summary>
    internal async Task<Result<None>> ForAsync(Caller caller, string i, CancellationToken ct)
    {
        var user = caller.UserId;
        if (!access.Within(user, "write", 120)) return FileErrors.Of("rate_limited");
        if (await access.ReleasedAsync(caller, ct) is { } released)          // decision 93: only a link of a released file
        {
            if (!released.Any) return FileErrors.Of("not_released");
            if (await LinkStore.FindOwnAsync(db, user, Guid.Parse(i), ct) is not { } link) return FileErrors.Of("not_found");
            if (!released.Covers(link.Place, link.Path)) return FileErrors.Of("not_released");
        }
        if (await LinkStore.DeleteAsync(db, user, Guid.Parse(i), ct) is not { } gone) return FileErrors.Of("not_found");
        var place = new FilePlace(gone.Place, gone.Place == FilePlaces.MineId ? PlaceAccess.MineName : PlaceAccess.SharedName);
        await access.AuditAsync(user, place, "unlink", gone.Path, "ok", null, 1);
        return new None();
    }
}
