using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web.Files;
using Files.Explorer;
using Npgsql;

namespace Files.Pick;

/// <summary>Which app a page asks for (<c>app=</c>) and the right it needs (<see cref="PickScopes"/>).</summary>
public sealed record AppAsk(string? App, string Scope);

/// <summary>The answer: the one connected app of that name that holds the right, or none (the page then says "not connected" and nobody may frame it).</summary>
public sealed record PickAppView(PickApp? App);

/// <summary>
/// The connected app behind a pick or save page (decision 74). No session is needed to ask (a page that is shown to someone who is not signed in here still says who may frame it and where its messages go); the answer holds the origin of the app and nothing of the person.
/// </summary>
public sealed class FindPickApp(PickApps apps) : Service<AppAsk, PickAppView>
{
    public override ServiceInfo Info => ServiceInfo.Public(Op.Execute);

    protected override async ValueTask<Result<PickAppView>> Run(Call<AppAsk> c) => new PickAppView(await apps.FindAsync(c.In.App, c.In.Scope, c.Ct));
}

/// <summary>What the two windows list: the places of a person who has a hub subject, else nothing (<see cref="Linked"/> false).</summary>
public sealed record PickPlacesView(bool Linked, IReadOnlyList<FilePlace> Places);

/// <summary>The places of the pick and save windows: only for a person with a hub subject, because only they can give a file to another app (contract, after the review). Without one nothing is asked and nothing listed.</summary>
[NoTool("the windows for other apps are steps the person takes")]
public sealed class ReadPickPlaces(PlaceAccess access, Files.Nas.NasPlaces nas, HubPeople hub) : Service<None, PickPlacesView>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<PickPlacesView>> Run(Call<None> c) =>
        await hub.SubOfAsync(c.UserId, c.Ct) is { Length: > 0 }
            ? new PickPlacesView(true, await nas.MarkAsync(c.UserId, await access.PlacesAsync(c.UserId, c.Ct), c.Ct))
            : new PickPlacesView(false, []);
}

/// <summary>What the person ticked on the pick page: the place, the paths, and what the page was asked for (<c>accept</c>, <c>multiple</c>).</summary>
public sealed record GiveInput(string? App, string? Place, string[]? Paths, string? Accept, bool Multiple);

/// <summary>
/// "Anhängen" of the pick page (decision 74): one ticket for each ticked file. The person reads the files as themselves; a root place is never a place to pick from (<c>pick_root</c>); only regular files count (a link, a folder and anything else is <c>not_a_file</c>); the
/// type is what the first bytes say (FILE-02) and must match <c>accept</c>; with <c>multiple=0</c> one file at most, and at most 10 Google documents at once. A person without a hub subject gets none (<c>pick_no_subject</c>). The ticket binds the person, their hub subject, the connected app, the place, path, size and time of the file now, and lives ten minutes
/// (<see cref="PickStore"/>). Nothing is read from the file but its first bytes; nothing goes to the history yet (the line "given" is written when the app redeems the ticket). Counted per person and minute (30).
/// </summary>
[NoTool("a ticket hands a file to another app: a step the person takes in the pick window")]
public sealed class GivePick(PlaceAccess access, PickApps apps, HubPeople hub, NpgsqlDataSource db, TimeProvider clock) : Service<GiveInput, IReadOnlyList<PickedFile>>
{
    public const int MaxFiles = 50, MaxDocuments = 10;

    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<IReadOnlyList<PickedFile>>> Run(Call<GiveInput> c)
    {
        if (!access.Within(c.UserId, "pick", 30)) return FileErrors.Of("rate_limited");
        if (await apps.FindAsync(c.In.App, PickScopes.Pick, c.Ct) is not { } app) return FileErrors.Of("pick_not_connected");
        // a ticket is bound to the hub subject; a person without one gets none (contract, after the review)
        if (await hub.SubOfAsync(c.UserId, c.Ct) is not { Length: > 0 } sub) return FileErrors.Of("pick_no_subject");
        if (c.In.Paths is not { Length: > 0 }) return FileErrors.Of("pick_none");
        if (c.In.Paths.Length > MaxFiles) return FileErrors.Of("pick_too_many");
        if (!c.In.Multiple && c.In.Paths.Length > 1) return FileErrors.Of("pick_too_many");
        var paths = PlaceAccess.NormalizeAll(c.In.Paths);
        if (paths is null || paths.Contains("/")) return FileErrors.Of("invalid_path");
        var accept = PickAccept.Parse(c.In.Accept);
        OpenedPlace opened;
        try { opened = await access.OpenAsync(c.UserId, c.In.Place, null, null, c.Ct); }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        await using var session = opened.Session;
        if (opened.Place.Root) return FileErrors.Of("pick_root");
        try
        {
            var files = new List<(string Place, string Path, long Size, DateTimeOffset Modified, string? FileId)>();
            var types = new List<string>();
            var sizes = new List<long>();
            var chosen = new List<(string Path, RemoteEntry Entry)>();
            foreach (var path in paths)
            {
                var entry = await session.StatAsync(path, follow: false, c.Ct);
                if (entry is null) return FileErrors.Of("not_found");
                if (entry.Kind != RemoteKind.File) return FileErrors.Of("not_a_file");
                chosen.Add((path, entry));
            }
            // a Google document is exported to be looked at (size -1 before): each takes seconds and up to 10 MB
            if (chosen.Count(f => f.Entry.Size < 0) > MaxDocuments) return FileErrors.Of("pick_too_many_documents");
            foreach (var (path, entry) in chosen)
            {
                var (type, size) = await SniffAsync(session, path, entry.Size, c.Ct);
                if (!PickAccept.Allows(accept, entry.Name, type)) return FileErrors.Of("pick_not_accepted");
                files.Add((opened.Place.Id, path, entry.Size, entry.Modified, (session as IStableIds)?.IdOf(path)));
                types.Add(type);
                sizes.Add(size);
            }
            var tokens = await PickStore.AddTicketsAsync(db, c.UserId, sub, app, files, clock.GetUtcNow(), c.Ct);
            if (tokens is null) return FileErrors.Of("busy");
            return files.Select((f, i) => new PickedFile(tokens[i], RemotePath.NameOf(f.Path), sizes[i], types[i])).ToList();
        }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
    }

    /// <summary>The type the first bytes say (FILE-02) and the size the consumer is told; an empty file is the binary type. A Google document (size -1) is exported here, so the consumer hears its real size (decision 78).</summary>
    internal static async Task<(string Type, long Size)> SniffAsync(IFileSession session, string path, long size, CancellationToken ct)
    {
        if (size == 0) return (FileKinds.Binary, 0);
        await using var stream = await session.OpenReadAsync(path, ct);
        if (size < 0) size = stream.Length;
        var head = new byte[FileKinds.HeadBytes];
        var n = 0;
        while (n < head.Length)
        {
            var read = await stream.ReadAsync(head.AsMemory(n), ct);
            if (read == 0) break;
            n += read;
        }
        return (FileKinds.Sniff(head.AsSpan(0, n)), size);
    }
}
