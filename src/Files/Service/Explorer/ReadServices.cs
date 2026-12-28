using Base.Data;
using Base.Core;
using Base.Service;

namespace Files.Explorer;

/// <summary>
/// The places of the explorer for this person and the settings that decide what they may do. An Execute service: the places of the hosts come from <see cref="IHostFiles"/>, which may read the state of an agent (it owns its connections); one trip of ours for the
/// settings. Any signed-in person: what a person may do in a place is the place's and the switch's (as in the old JulOS, where every session could use the Files app).
/// </summary>
[NoTool("the AI's tool is Files.Tools.ReadPlaces, which tells only what is released (decision 93)")]
public sealed class ReadPlaces(PlaceAccess access, Files.Nas.NasPlaces nas) : Service<None, PlacesView>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<PlacesView>> Run(Call<None> c) =>
        new PlacesView(await nas.MarkAsync(c.UserId, await access.PlacesAsync(c.UserId, c.Ct), c.Ct), await access.Settings.ReadAsync(c.Ct));
}

/// <summary>
/// A folder of a place: the entries, folders (and links to folders) first (before them Drive's "Shared with me"), then by name in natural order. At most <see cref="FileBrowser.MaxEntries"/> entries (the place lists in its own order, so a rest is missing at random: generous, and the page says so). A path that is a file is
/// <c>not_a_directory</c>. Counted per person and minute (240). A failure is written to the history (the old JulOS did); a listing is not.
/// </summary>
[Tool(Main = true)]
public sealed class ListFolder(PlaceAccess access, Npgsql.NpgsqlDataSource db, UsageCache? usage = null) : Service<ListInput, FolderView>
{
    internal const int ListLimit = FileBrowser.MaxEntries;

    /// <summary>How many entries a folder shows while the rest is read: more than the tallest window holds.</summary>
    internal const int HeadCount = 200;

    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ForeignText = true, GoesOut = false, ReadsOnly = true };          // "host key" is the person's own step: no address of the caller's

    protected override async ValueTask<Result<FolderView>> Run(Call<ListInput> c) => await ForAsync(c.Caller, c.In, c.Ct);

    /// <summary>The same listing for the explorer's own opening of a folder (<see cref="OpenFolder"/>), which may end it earlier.</summary>
    internal async Task<Result<FolderView>> ForAsync(Caller caller, ListInput i, CancellationToken ct, bool head = false)
    {
        using var person = PlaceAccess.PersonWrites(caller);
        if (!access.Within(caller, "list", 240)) return FileErrors.Of("rate_limited");
        OpenedPlace opened;
        try { opened = await access.OpenForAsync(caller, i.Place, LogonOf(i), i.AcceptHostKey, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { await Failed(caller.UserId, i, new FilePlace(i.Place ?? "", i.Place ?? ""), e); return FileErrors.Of(e); }
        await using var session = opened.Session;
        try
        {
            if (LogonOf(i) is not null) usage?.Forget(caller.UserId, i.Place ?? "");          // the logon just worked: the start page asks for the space again instead of saying "log on" for a minute
            var dir = RemotePath.Normalize(i.Path, session.HomeDirectory);
            if (dir is null) return FileErrors.Of("invalid_path");
            RemoteListing listing;
            try { listing = head ? await session.ListHeadAsync(dir, HeadCount, ct) : await session.ListAsync(dir, ListLimit, ct); }
            catch (RemoteFileException ex) when (ex.Error == RemoteFileError.NotFound)
            {
                // a place says "not found" for a file; for the page it is a path that is no folder
                if (await session.StatAsync(dir, follow: true, ct) is { Kind: not RemoteKind.Directory }) throw new RemoteFileException(RemoteFileError.NotADirectory, "This is not a folder.");
                throw;
            }
            var sorted = listing.Entries.OrderBy(e => Files.Drive.DriveShared.NameKey(opened.Place.Id, e.Path) is null ? 1 : 0).ThenBy(e => e.IsOpenable ? 0 : 1).ThenBy(e => e.Name, Comparer<string>.Create(RemotePath.NaturalCompare)).ToList();
            var config = await access.Settings.ReadAsync(ct);
            var local = FilePlaces.IsLocal(opened.Place.Id);
            var (page, next) = PlaceAccess.IsAi(caller) ? Files.Tools.AiAnswer.Page(sorted, i.From) : (sorted, null);
            return new FolderView(opened.Place, dir, page, listing.Truncated && !head, listing.Hidden, local, PlaceAccess.Refusal(opened.Place) is null, local, config, next, Partial: listing.Truncated && head) { People = local && !PlaceAccess.IsAi(caller) ? await PeopleOf(page, opened.Place.Id, caller.UserId, ct) : new Dictionary<Guid, string>() };
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await Failed(caller.UserId, i, opened.Place, e);
            return FileErrors.Of(e);
        }
    }

    /// <summary>
    /// The names behind the ids of a list, in one question: the person's own, and those of the people of their own groups (base's <c>person_peers</c>, decision 906; the owner, 13 Dec: names only within the own group). Anybody else's file has no name.
    /// In "My files" the person's own name says nothing and is left out.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, string>> PeopleOf(IReadOnlyList<RemoteEntry> entries, string place, Guid self, CancellationToken ct)
    {
        var ids = entries.SelectMany(e => new[] { e.MadeBy, e.ChangedBy }).OfType<Guid>().Distinct().Where(id => place != FilePlaces.MineId || id != self).ToArray();
        if (ids.Length == 0) return new Dictionary<Guid, string>();
        return (await db.QueryAsync("select u.id, u.name from users u where u.id = any($1) and (u.id = $2 or exists (select 1 from person_peers p where p.person_id = $2 and p.peer_id = u.id))",
            static r => (Id: r.GetGuid(0), Name: r.GetString(1)), ct, ids, self)).ToDictionary(p => p.Id, p => p.Name);
    }

    /// <summary>What the person typed, or null when nothing was typed (the remembered logon is then used).</summary>
    private static PlaceLogon? LogonOf(ListInput i) =>
        string.IsNullOrEmpty(i.Login) && string.IsNullOrEmpty(i.Password) ? null : new PlaceLogon(string.IsNullOrEmpty(i.Login) ? null : i.Login, string.IsNullOrEmpty(i.Password) ? null : i.Password, i.Remember, string.IsNullOrWhiteSpace(i.Address) ? null : i.Address.Trim(), i.ReadOnly);

    private Task Failed(Guid user, ListInput i, FilePlace place, Exception e) => access.AuditAsync(user, place, "list", i.Path, "failed", FileErrors.Code(e));
}

/// <summary>
/// The explorer opens a folder (decision 112). The page is written by the server first and taken over by the script, which asks for the same folder at once: the listing the page already has is handed to it (<see cref="LastListing"/>, once), so a folder with
/// thousands of entries on a slow machine is read one time. <see cref="OpenInput.Page"/>: the page waits only <see cref="PageWait"/> for a place; then it goes out without the list (<c>slow</c>) and the script reads on. The page and the script's first question take the first entries only (decision 118); the script then asks for all of them.
/// </summary>
[NoTool("the explorer's own opening of a folder; the AI's tool is ListFolder")]
public sealed class OpenFolder(ListFolder list, LastListing last) : Service<OpenInput, FolderView>
{
    public static readonly TimeSpan PageWait = TimeSpan.FromSeconds(1.5);

    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<FolderView>> Run(Call<OpenInput> c)
    {
        var folder = new ListInput(c.In.Place, c.In.Path);
        // the kept list was read for the browser: a drive key opens for itself, so the two places hold for it too
        if (!c.In.Page) return !PlaceAccess.ByDriveKey(c.Caller) && last.Take(c.UserId, c.In.Place, c.In.Path) is { } kept ? kept : await list.ForAsync(c.Caller, folder, c.Ct, c.In.Head);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(c.Ct);
        limit.CancelAfter(PageWait);
        try
        {
            var opened = await list.ForAsync(c.Caller, folder, limit.Token, head: true);
            if (opened.Ok) last.Keep(c.UserId, opened.Value);
            return opened;
        }
        catch (OperationCanceledException) when (!c.Ct.IsCancellationRequested) { return FileErrors.Of("slow"); }
    }
}

/// <summary>The listing the explorer's page was written with, kept for the script that takes the page over a moment later (decision 112): in memory, the latest of each person only, given out once and for <see cref="Kept"/> at most.</summary>
public sealed class LastListing(TimeProvider clock)
{
    public static readonly TimeSpan Kept = TimeSpan.FromSeconds(20);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, (DateTimeOffset At, FolderView View)> _last = new();

    public void Keep(Guid person, FolderView view)
    {
        var now = clock.GetUtcNow();
        foreach (var (who, old) in _last) if (now - old.At >= Kept) _last.TryRemove(who, out _);
        _last[person] = (now, view);
    }

    public FolderView? Take(Guid person, string? place, string? path) =>
        _last.TryGetValue(person, out var kept) && kept.View.Place.Id == place && kept.View.Path == RemotePath.Normalize(path, null) && _last.TryRemove(person, out kept) && clock.GetUtcNow() - kept.At < Kept ? kept.View : null;
}

/// <summary>One entry of a place (what "lstat" says: a link is a link): for the page of one file or folder. A path that is not there is <c>not_found</c>. Counted with the listings (240 per minute).</summary>
[Tool(Main = true)]
public sealed class ReadEntry(PlaceAccess access) : Service<FileInput, EntryView>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ForeignText = true, ReadsOnly = true };

    protected override async ValueTask<Result<EntryView>> Run(Call<FileInput> c)
    {
        using var person = PlaceAccess.PersonWrites(c.Caller);
        if (!access.Within(c.Caller, "list", 240)) return FileErrors.Of("rate_limited");
        OpenedPlace opened;
        try { opened = await access.OpenForAsync(c.Caller, c.In.Place, null, null, c.Ct); }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        await using var session = opened.Session;
        try
        {
            var path = RemotePath.Normalize(c.In.Path, null);
            if (path is null) return FileErrors.Of("invalid_path");
            var entry = path == "/" ? new RemoteEntry("/", "/", RemoteKind.Directory, 0, DateTimeOffset.UnixEpoch, "") : await session.StatAsync(path, follow: false, c.Ct);
            if (entry is null) return FileErrors.Of("not_found");
            if (entry.Kind == RemoteKind.Link && await session.StatAsync(path, follow: true, c.Ct) is { } target) entry = entry with { Resolved = target.Kind };
            return new EntryView(opened.Place, entry, await access.Settings.ReadAsync(c.Ct));
        }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
    }
}

/// <summary>A name search below a folder of a LOCAL place (the app's own storage: the one kind of place that has it): a piece of a name, case does not matter, at most 200 hits; links are not followed. Counted per person and minute (30).</summary>
[Tool(Main = true)]
public sealed class SearchFiles(PlaceAccess access) : Service<SearchInput, SearchView>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ForeignText = true, ReadsOnly = true };

    protected override async ValueTask<Result<SearchView>> Run(Call<SearchInput> c)
    {
        if (!access.Within(c.UserId, "search", 30)) return FileErrors.Of("rate_limited");
        // the AI searches the own places only (its tool says so); Drive has no folders on a machine to walk through
        if (!FilePlaces.IsLocal(c.In.Place) && (PlaceAccess.IsAi(c.Caller) || !PlaceAccess.IsMachine(c.In.Place))) return FileErrors.Of("search_place");
        try
        {
            var opened = await access.OpenForAsync(c.Caller, c.In.Place, null, null, c.Ct);
            await using var session = opened.Session;
            var dir = RemotePath.Normalize(c.In.Path, "/");
            if (dir is null) return FileErrors.Of("invalid_path");
            if (session is not ILocalFiles)
                return await RemoteSearch.FindAsync(session, dir, c.In.Query, RemoteSearch.Budget, c.Ct) is { } hits ? new SearchView(opened.Place, dir, c.In.Query!.Trim(), hits.Results, hits.Truncated) : FileErrors.Of("invalid_request");
            var found = ((ILocalFiles)opened.Session).Search(dir, c.In.Query, c.Ct);
            if (found is null) return FileErrors.Of("invalid_request");           // an empty or too long text, or a folder that is not there
            var results = found.Results.Select(i => new RemoteEntry(i.Name, "/" + i.Path, i.IsDirectory ? RemoteKind.Directory : RemoteKind.File, i.Size ?? 0, i.Modified, "")).ToList();
            var (page, next) = PlaceAccess.IsAi(c.Caller) ? Files.Tools.AiAnswer.Page(results, c.In.From) : (results, null);
            return new SearchView(opened.Place, dir, (c.In.Query ?? "").Trim(), page, found.Truncated, next);
        }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
    }
}

/// <summary>
/// The text of a file: at most 1 MiB, only text (UTF-8, no NUL byte); the answer holds the text as a value and the page writes it as text, never as markup (SEC-05). On a ROOT place the read needs the ticket of <see cref="IssueRootTicket"/> and writes
/// <c>started</c> and then the result to the history (fail-closed). Counted per person and minute (120).
/// </summary>
[Tool(Main = true)]
public sealed class ReadFileText(PlaceAccess access, RootTickets tickets) : Service<FileInput, TextView>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ForeignText = true, ReadsOnly = true };

    protected override async ValueTask<Result<TextView>> Run(Call<FileInput> c)
    {
        using var person = PlaceAccess.PersonWrites(c.Caller);
        if (!access.Within(c.UserId, "text", 120)) return FileErrors.Of("rate_limited");
        OpenedPlace opened;
        try { opened = await access.OpenForAsync(c.Caller, c.In.Place, null, null, c.Ct); }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        await using var session = opened.Session;
        var place = opened.Place;
        var file = RemotePath.Normalize(c.In.Path, null);
        if (file is null || file == "/") return FileErrors.Of("invalid_path");
        try
        {
            // root reads everything: looking at a file needs its ticket too and stands in the history (started, then the result)
            if (place.Root)
            {
                if (!tickets.Take(c.UserId, c.In.Ticket, RootTickets.Canon(place.Id, RootActions.Text, file)))
                { await access.AuditAsync(c.UserId, place, "text", file, "denied", "root_ticket"); return FileErrors.Of("root_ticket"); }
                if (await access.StartedAsync(c.UserId, place, "text", file, 1, "root") is { } stopped) return stopped;
            }
            var preview = await FileTransfer.ReadTextAsync(session, file, FileLimits.Default, c.Ct);
            if (place.Root) await access.AuditAsync(c.UserId, place, "text", file, "ok", null, 1);
            // the version stands for the whole content: none for a text that was cut, so nothing is saved over what was not read
            var version = preview.Truncated ? null : Files.Tools.AiAnswer.VersionOf(System.Text.Encoding.UTF8.GetBytes(preview.Text));
            var (text, cut) = PlaceAccess.IsAi(c.Caller) ? Files.Tools.AiAnswer.Fit(preview.Text) : (preview.Text, false);
            return new TextView(place, file, text, preview.Truncated || cut, preview.Size, cut ? null : version);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await access.AuditAsync(c.UserId, place, "text", file, "failed", FileErrors.Code(e));
            return FileErrors.Of(e);
        }
    }
}

/// <summary>The history of the person's own explorer, newest first (at most 200).</summary>
[Tool]
public sealed class ReadFilesAudit(PlaceAccess access) : Service<AuditInput, IReadOnlyList<FileAuditEntry>>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session) { ForeignText = true };

    protected override async ValueTask<Result<IReadOnlyList<FileAuditEntry>>> Run(Call<AuditInput> c)
    {
        var limit = Math.Clamp(c.In.Limit, 1, 200);
        if (await access.ReleasedAsync(c.Caller, c.Ct) is not { } released) return await c.Sql.QueryAsync(FileAudit.ListSql, FileAudit.Read, c.Ct, c.UserId, limit, Math.Max(0, c.In.From));
        if (!released.Any) return FileErrors.Of("not_released");
        // the AI is told only of what lies in a released folder (decision 93): all the kept lines are looked at, so a page is never emptied by what it may not see
        var kept = await c.Sql.QueryAsync(FileAudit.PlacedSql, FileAudit.ReadPlaced, c.Ct, c.UserId, 2 * FileAudit.KeepPerUser);
        var seen = kept.Where(l => Released(released, l.PlaceId, l.Entry)).Select(l => l.Entry).Skip(Math.Max(0, c.In.From)).Take(limit).ToList();
        return Files.Tools.AiAnswer.Page(seen, 0).Items.ToList();
    }

    /// <summary>
    /// Whether every path a history line names is released: a path, "path (+n)", "from → new name", "paths → folder". A line about two places, a shortened path and a line without a path (but for a wholly released place) are not told.
    /// </summary>
    internal static bool Released(ReleaseSet set, string placeId, FileAuditEntry line)
    {
        if (line.Path is not { Length: > 0 } text) return set.Whole(placeId);
        if (line.Place.Contains(" → ", StringComparison.Ordinal)) return false;
        var parts = text.Split(" → ");
        var first = System.Text.RegularExpressions.Regex.Replace(parts[0], @" \(\+\d+\)$", "");
        if (!set.Covers(placeId, first)) return false;
        if (parts.Length == 1) return true;
        var second = parts[1].StartsWith('/') ? parts[1] : RemotePath.Join(RemotePath.Parent(first), parts[1]);
        return parts.Length == 2 && set.Covers(placeId, second);
    }
}
