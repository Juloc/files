using System.Text.Json;
using Base.Core;
using Base.Service;
using Base.Web;
using Files.Trash;

namespace Files.Explorer;

/// <summary>
/// The JSON doors of the explorer's script (decision 16): the places, a folder, a make-folder, rename, delete and copy or move, the progress of a job, the text of a file and its save, and the pins. They hold no rule: each one reads its input, asks the SAME
/// service the server pages ask (through the request's scope, so permission, step-up, what the person allows at a machine, the history and the limits are the services'), and writes the result as JSON or the error as the base's <c>{"error": code}</c>. They share the
/// guard of <see cref="FileDoors"/> (a GET comes from this site, a POST carries the own Origin and <c>X-Base: 1</c>, then the session; SEC-07). A person only ever reaches their own places, jobs and pins, because the services take the person from the session.
/// </summary>
internal static class ExplorerDoors
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The largest body of a post: a list of paths or a few names; the save of a text may carry up to 1 MiB of text (escaped, so twice that).</summary>
    internal const int SmallBody = 256 * 1024, NamesBody = 24 * 1024 * 1024, TextBody = 2 * 1024 * 1024 + 4096;

    public static void MapExplorerDoors(this IEndpointRouteBuilder app)
    {
        app.MapGet(ExplorerPaths.PdfDecoder, ctx => Get(ctx, (_, c) =>
        {
            if (ViewLibraries.Decoder(c.GetRequiredService<Base.Ui.Assets>(), ctx.Request.RouteValues["name"] as string) is not { } at) return Fail(ctx, FileErrors.Of("not_found"));
            ctx.Response.Redirect(at);
            return Task.CompletedTask;
        }));
        app.MapPost(ExplorerPaths.Look, ctx => Post<LookInput>(ctx, 1024, (s, c, i) => FilesLook.Change(i.Key, i.Value) is { } change
            ? Reply(ctx, s.Run(c.GetRequiredService<Base.Web.Settings.SaveSettings>(), new([change]), ctx.RequestAborted), _ => new { ok = true }) : Fail(ctx, FileErrors.Of("invalid_request"))));
        app.MapPost(ExplorerPaths.Zip, ctx => Post<ZipInput>(ctx, NamesBody, (s, c, i) => Reply(ctx, s.Run(c.GetRequiredService<PrepareZip>(), i, ctx.RequestAborted), z => new { ticket = z.Ticket, name = z.Name, files = z.Files, bytes = z.Bytes, left = z.LeftOut })));
        app.MapGet(ExplorerPaths.Zip, ctx => Get(ctx, async (s, c) =>
        {
            var result = Guid.TryParse(Q(ctx, "ticket"), out var ticket) ? await s.Run(c.GetRequiredService<OpenZip>(), ticket, ctx.RequestAborted) : FileErrors.Of("not_found");
            if (!result.Ok) { await Fail(ctx, result.Error!); return; }
            await using var zip = result.Value;
            ctx.Response.ContentType = "application/zip";
            ctx.Response.Headers.ContentDisposition = FilePreview.ContentDisposition(zip.Name);
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            await zip.WriteAsync(ctx.Response.Body, ctx.Abort, ctx.RequestAborted);
        }));
        app.MapGet(ExplorerPaths.Places, ctx => Get(ctx, (s, c) => Reply(ctx, s.Run(c.GetRequiredService<ReadPlaces>(), default, ctx.RequestAborted), Places)));
        // head=1: the first entries, or what the server has just read for the page the script stands in (decisions 112 and 118)
        app.MapGet(ExplorerPaths.List, ctx => Get(ctx, (s, c) => Reply(ctx, Q(ctx, "head") == "1" ? s.Run(c.GetRequiredService<OpenFolder>(), new OpenInput(Q(ctx, "place"), Q(ctx, "path"), Head: true), ctx.RequestAborted)
            : s.Run(c.GetRequiredService<ListFolder>(), new ListInput(Q(ctx, "place"), Q(ctx, "path")), ctx.RequestAborted), Folder)));
        app.MapGet(ExplorerPaths.Search, ctx => Get(ctx, (s, c) => Reply(ctx, s.Run(c.GetRequiredService<SearchFiles>(), new SearchInput(Q(ctx, "place"), Q(ctx, "path"), Q(ctx, "q")), ctx.RequestAborted), Found)));
        app.MapGet(ExplorerPaths.Text, ctx => Get(ctx, (s, c) => Reply(ctx, s.Run(c.GetRequiredService<ReadFileText>(), new FileInput(Q(ctx, "place"), Q(ctx, "path"), Q(ctx, "ticket")), ctx.RequestAborted),
            t => new { text = t.Text, truncated = t.Truncated, size = t.Size, path = t.Path })));
        // without an id: what runs now
        app.MapGet(ExplorerPaths.Job, ctx => Get(ctx, (s, c) => Q(ctx, "id") is null or "" ? Reply(ctx, s.Run(c.GetRequiredService<ReadRunningJobs>(), default, ctx.RequestAborted), all => all) : Guid.TryParse(Q(ctx, "id"), out var id)
            ? Reply(ctx, s.Run(c.GetRequiredService<ReadJob>(), id, ctx.RequestAborted), j => j) : Fail(ctx, FileErrors.Of("job_not_found"))));
        app.MapGet(ExplorerPaths.Pins, ctx => Get(ctx, (s, c) => Reply(ctx, s.Run(c.GetRequiredService<ReadPins>(), default, ctx.RequestAborted), p => p)));
        app.MapGet(ExplorerPaths.Ai, ctx => Get(ctx, (s, c) => Reply(ctx, s.Run(c.GetRequiredService<ReadAiReleases>(), default, ctx.RequestAborted), r => r.Select(x => new { place = x.Place, path = x.Path }))));
        app.MapPost(ExplorerPaths.Ai, ctx => Post<AiReleaseInput>(ctx, SmallBody, (s, c, i) => Reply(ctx, s.Run(c.GetRequiredService<SetAiRelease>(), i, ctx.RequestAborted), _ => new { ok = true })));
        // one machine at a time (decision 69): the usage of the place as the start list gives it, or the JSON null when nothing is known
        app.MapGet(ExplorerPaths.Usage, ctx => Get(ctx, (s, c) => Reply(ctx, s.Run(c.GetRequiredService<ReadPlaceUsage>(), Q(ctx, "place"), ctx.RequestAborted), usage => usage)));
        app.MapGet(ExplorerPaths.Start, ctx => Get(ctx, async (s, c) =>
        {
            var usage = await s.Run(c.GetRequiredService<ReadUsage>(), default, ctx.RequestAborted);
            if (!usage.Ok) { await Fail(ctx, usage.Error!); return; }
            // Google can be connected (a client is set up) and this person has not: the start page offers a tile for it (decision 84)
            var drive = await s.Run(c.GetRequiredService<Files.Drive.ReadDriveState>(), default, ctx.RequestAborted);
            var driveOffer = drive.Ok && drive.Value is { HasClient: true, Connected: false };
            await Reply(ctx, s.Run(c.GetRequiredService<ReadRecent>(), default, ctx.RequestAborted), recent => new { drives = usage.Value, recent, driveOffer });
        }));

        // the listing of a machine that asked for a logon or a key (decision 69): the typed user name, password and key id travel in the body of a POST, never in an address
        app.MapPost(ExplorerPaths.List, ctx => Post<ListInput>(ctx, SmallBody, (s, c, i) => Reply(ctx, s.Run(c.GetRequiredService<ListFolder>(), i, ctx.RequestAborted), Folder)));
        app.MapPost(ExplorerPaths.MakeFolder, ctx => Post<MakeFolderInput>(ctx, SmallBody, (s, c, i) => Reply(ctx, s.Run(c.GetRequiredService<MakeFolder>(), i, ctx.RequestAborted), path => new { path })));
        app.MapPost(ExplorerPaths.Rename, ctx => Post<RenameInput>(ctx, SmallBody, (s, c, i) => Reply(ctx, s.Run(c.GetRequiredService<RenameEntry>(), i, ctx.RequestAborted), path => new { path })));
        app.MapPost(ExplorerPaths.Delete, ctx => Post<DeleteInput>(ctx, NamesBody, (s, c, i) => Reply(ctx, s.Run(c.GetRequiredService<DeleteEntries>(), i, ctx.RequestAborted), started => new { job = started.Job, trash = started.Trash })));
        app.MapPost(ExplorerPaths.Copy, ctx => Post<CopyInput>(ctx, NamesBody, (s, c, i) => Reply(ctx, s.Run(c.GetRequiredService<CopyEntries>(), i, ctx.RequestAborted), job => new { job })));
        app.MapPost(ExplorerPaths.Taken, ctx => Post<CopyInput>(ctx, NamesBody, (s, c, i) => Reply(ctx, s.Run(c.GetRequiredService<ReadTaken>(), i, ctx.RequestAborted), t => t)));
        app.MapPost(ExplorerPaths.Save, ctx => Post<SaveTextInput>(ctx, TextBody, (s, c, i) => Reply(ctx, s.Run(c.GetRequiredService<SaveText>(), i, ctx.RequestAborted), u => new { size = u.Bytes })));
        app.MapPost(ExplorerPaths.CancelJob, ctx => Post<JobId>(ctx, SmallBody, (s, c, i) => Guid.TryParse(i.Id, out var id)
            ? Reply(ctx, s.Run(c.GetRequiredService<CancelJob>(), id, ctx.RequestAborted), _ => new { ok = true }) : Fail(ctx, FileErrors.Of("job_not_found"))));
        app.MapPost(ExplorerPaths.Opened, ctx => Post<NoteOpenedInput>(ctx, SmallBody, (s, c, i) => Reply(ctx, s.Run(c.GetRequiredService<NoteOpened>(), i, ctx.RequestAborted), _ => new { ok = true })));
        app.MapPost(ExplorerPaths.Pin, ctx => Post<PinInput>(ctx, SmallBody, (s, c, i) => Reply(ctx, s.Run(c.GetRequiredService<SetPin>(), i, ctx.RequestAborted), _ => new { ok = true })));
    }

    private sealed record JobId(string? Id);

    private sealed record LookInput(string? Key, string? Value);

    internal static string Q(HttpContext ctx, string name) => ctx.Request.Query[name].ToString();

    internal static async Task Get(HttpContext ctx, Func<RequestScope, IServiceProvider, Task> run)
    {
        if (await FileDoors.EnterAsync(ctx, post: false) is { } scope) await run(scope, ctx.RequestServices);
    }

    internal static async Task Post<TIn>(HttpContext ctx, int limit, Func<RequestScope, IServiceProvider, TIn, Task> run)
    {
        if (await FileDoors.EnterAsync(ctx, post: true) is not { } scope) return;
        if (ctx.Request.ContentLength > limit) { await Fail(ctx, FileErrors.Of("too_large")); return; }
        TIn? input;
        try { input = await JsonSerializer.DeserializeAsync<TIn>(new LimitedBody(ctx.Request.Body, limit), Json, ctx.RequestAborted); }
        catch (Exception e) when (e is JsonException or BadHttpRequestException or InvalidOperationException) { await Fail(ctx, FileErrors.Of("invalid_request")); return; }
        if (input is null) { await Fail(ctx, FileErrors.Of("invalid_request")); return; }
        await run(scope, ctx.RequestServices, input);
    }

    internal static Task Fail(HttpContext ctx, Error error) => HttpErrors.WriteAsync(ctx, error);

    internal static async Task Reply<T, TOut>(HttpContext ctx, ValueTask<Result<T>> pending, Func<T, TOut> shape)
    {
        var result = await pending;
        if (!result.Ok) { await Fail(ctx, result.Error!); return; }
        ctx.Response.ContentType = "application/json; charset=utf-8";
        await ctx.Response.WriteAsync(JsonSerializer.Serialize(shape(result.Value), Json));
    }

    private static object Places(PlacesView v) => new
    {
        places = v.Places.Select(p => new { id = p.Id, name = FilePlaces.NameKey(p.Id) is { } key ? (string?)null : p.Name, key = FilePlaces.NameKey(p.Id), root = p.Root, nas = p.Nas, asleep = p.Asleep, access = p.Access, local = FilePlaces.IsLocal(p.Id), sub = FilePlaces.SubKey(p), subArg = p.Sub }),
        maxMb = v.Config.MaxMb, previewMb = v.Config.PreviewMb,
    };

    /// <summary>The search door's answer: the entries as the list door gives them, but each <c>path</c> is the full path (the hits lie below the folder).</summary>
    private static object Found(SearchView v) => new
    {
        place = v.Place.Id, path = v.Path, query = v.Query, truncated = v.Truncated,
        results = v.Results.Select(e => new { name = e.Name, path = e.Path, kind = e.Kind.ToString().ToLowerInvariant(), openable = e.IsOpenable, size = e.Size, modified = e.Modified }),
    };

    private static object Folder(FolderView v) => new
    {
        place = v.Place.Id, path = v.Path, access = v.Place.Access, writable = v.Writable, truncated = v.Truncated, partial = v.Partial, hidden = v.Hidden,
        entries = v.Entries.Select(e => new { name = e.Name, path = e.Path, kind = e.Kind.ToString().ToLowerInvariant(), openable = e.IsOpenable, size = e.Size, modified = e.Modified,
            made = e.Made, madeBy = e.MadeBy is { } m ? v.People.GetValueOrDefault(m) : null, changedBy = e.ChangedBy is { } c ? v.People.GetValueOrDefault(c) : null }),
    };
}
