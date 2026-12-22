using Base.Core;
using Base.Service;

namespace Files.Explorer;

/// <summary>
/// The places of the explorer for this person and the settings that decide what they may do. An Execute service: the places of the hosts come from <see cref="IHostFiles"/>, which may read the state of an agent (it owns its connections); one trip of ours for the
/// settings. Any signed-in person: what a person may do in a place is the place's and the switch's (as in the old JulOS, where every session could use the Files app).
/// </summary>
[NoTool("the explorer is the person's own window on machines, not a tool (decision 9)")]
public sealed class ReadPlaces(PlaceAccess access, Files.Nas.NasPlaces nas) : Service<None, PlacesView>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<PlacesView>> Run(Call<None> c) =>
        new PlacesView(await nas.MarkAsync(c.UserId, await access.PlacesAsync(c.UserId, c.Ct), c.Ct), await access.Settings.ReadAsync(c.Ct));
}

/// <summary>
/// A folder of a place: the entries, folders (and links to folders) first (before them Drive's "Shared with me"), then by name in natural order. At most 10 000 entries (the place lists in its own order, so a rest is missing at random: generous, and the page says so). A path that is a file is
/// <c>not_a_directory</c>. Counted per person and minute (240). A failure is written to the history (the old JulOS did); a listing is not.
/// </summary>
[NoTool("the explorer is the person's own window on machines, not a tool (decision 9)")]
public sealed class ListFolder(PlaceAccess access) : Service<ListInput, FolderView>
{
    private const int ListLimit = 10_000;

    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<FolderView>> Run(Call<ListInput> c)
    {
        if (!access.Within(c.UserId, "list", 240)) return FileErrors.Of("rate_limited");
        OpenedPlace opened;
        try { opened = await access.OpenAsync(c.UserId, c.In.Place, LogonOf(c.In), c.In.AcceptHostKey, c.Ct); }
        catch (Exception e) when (e is not OperationCanceledException) { await Failed(c, new FilePlace(c.In.Place ?? "", c.In.Place ?? ""), e); return FileErrors.Of(e); }
        await using var session = opened.Session;
        try
        {
            var dir = RemotePath.Normalize(c.In.Path, session.HomeDirectory);
            if (dir is null) return FileErrors.Of("invalid_path");
            RemoteListing listing;
            try { listing = await session.ListAsync(dir, ListLimit, c.Ct); }
            catch (RemoteFileException ex) when (ex.Error == RemoteFileError.NotFound)
            {
                // a place says "not found" for a file; for the page it is a path that is no folder
                if (await session.StatAsync(dir, follow: true, c.Ct) is { Kind: not RemoteKind.Directory }) throw new RemoteFileException(RemoteFileError.NotADirectory, "This is not a folder.");
                throw;
            }
            var sorted = listing.Entries.OrderBy(e => Files.Drive.DriveShared.NameKey(opened.Place.Id, e.Path) is null ? 1 : 0).ThenBy(e => e.IsOpenable ? 0 : 1).ThenBy(e => e.Name, Comparer<string>.Create(RemotePath.NaturalCompare)).ToList();
            var config = await access.Settings.ReadAsync(c.Ct);
            var local = FilePlaces.IsLocal(opened.Place.Id);
            return new FolderView(opened.Place, dir, sorted, listing.Truncated, listing.Hidden, local, local || (config.Write && !FilePlaces.IsReadOnly(opened.Place.Id)), local, config);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await Failed(c, opened.Place, e);
            return FileErrors.Of(e);
        }
    }

    /// <summary>What the person typed, or null when nothing was typed (the remembered logon is then used).</summary>
    private static PlaceLogon? LogonOf(ListInput i) =>
        string.IsNullOrEmpty(i.Login) && string.IsNullOrEmpty(i.Password) ? null : new PlaceLogon(string.IsNullOrEmpty(i.Login) ? null : i.Login, string.IsNullOrEmpty(i.Password) ? null : i.Password, i.Remember);

    private Task Failed(Call<ListInput> c, FilePlace place, Exception e) => access.AuditAsync(c.UserId, place, "list", c.In.Path, "failed", FileErrors.Code(e));
}

/// <summary>One entry of a place (what "lstat" says: a link is a link): for the page of one file or folder. A path that is not there is <c>not_found</c>. Counted with the listings (240 per minute).</summary>
[NoTool("the explorer is the person's own window on machines, not a tool (decision 9)")]
public sealed class ReadEntry(PlaceAccess access) : Service<FileInput, EntryView>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<EntryView>> Run(Call<FileInput> c)
    {
        if (!access.Within(c.UserId, "list", 240)) return FileErrors.Of("rate_limited");
        OpenedPlace opened;
        try { opened = await access.OpenAsync(c.UserId, c.In.Place, null, null, c.Ct); }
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
[NoTool("the explorer is the person's own window on machines, not a tool (decision 9)")]
public sealed class SearchFiles(PlaceAccess access) : Service<SearchInput, SearchView>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<SearchView>> Run(Call<SearchInput> c)
    {
        if (!access.Within(c.UserId, "search", 30)) return FileErrors.Of("rate_limited");
        if (!FilePlaces.IsLocal(c.In.Place)) return FileErrors.Of("search_place");
        try
        {
            var opened = await access.OpenAsync(c.UserId, c.In.Place, null, null, c.Ct);
            var dir = RemotePath.Normalize(c.In.Path, "/");
            if (dir is null) return FileErrors.Of("invalid_path");
            var found = ((LocalFiles)opened.Session).Search(dir, c.In.Query, c.Ct);
            if (found is null) return FileErrors.Of("invalid_request");           // an empty or too long text, or a folder that is not there
            var results = found.Results.Select(i => new RemoteEntry(i.Name, "/" + i.Path, i.IsDirectory ? RemoteKind.Directory : RemoteKind.File, i.Size ?? 0, i.Modified, "")).ToList();
            return new SearchView(opened.Place, dir, (c.In.Query ?? "").Trim(), results, found.Truncated);
        }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
    }
}

/// <summary>
/// The text of a file: at most 1 MiB, only text (UTF-8, no NUL byte); the answer holds the text as a value and the page writes it as text, never as markup (SEC-05). On a ROOT place the read needs the ticket of <see cref="IssueRootTicket"/> and writes
/// <c>started</c> and then the result to the history (fail-closed). Counted per person and minute (120).
/// </summary>
[NoTool("the explorer is the person's own window on machines, not a tool (decision 9)")]
public sealed class ReadFileText(PlaceAccess access, RootTickets tickets) : Service<FileInput, TextView>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<TextView>> Run(Call<FileInput> c)
    {
        if (!access.Within(c.UserId, "text", 120)) return FileErrors.Of("rate_limited");
        OpenedPlace opened;
        try { opened = await access.OpenAsync(c.UserId, c.In.Place, null, null, c.Ct); }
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
            return new TextView(place, file, preview.Text, preview.Truncated, preview.Size);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await access.AuditAsync(c.UserId, place, "text", file, "failed", FileErrors.Code(e));
            return FileErrors.Of(e);
        }
    }
}

/// <summary>The history of the person's own explorer, newest first (at most 200).</summary>
[NoTool("the explorer is the person's own window on machines, not a tool (decision 9)")]
public sealed class ReadFilesAudit : Service<AuditInput, IReadOnlyList<FileAuditEntry>>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<IReadOnlyList<FileAuditEntry>>> Run(Call<AuditInput> c) =>
        await c.Sql.QueryAsync(FileAudit.ListSql, FileAudit.Read, c.Ct, c.UserId, Math.Clamp(c.In.Limit, 1, 200));
}
