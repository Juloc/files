using Base.Core;
using Base.Service;
using Base.Web;
using Files.Explorer;
using Microsoft.AspNetCore.Http.Features;

namespace Files.Dav;

/// <summary>
/// The door of the drive, <c>/dav</c> (docs/DRIVE.md): WebDAV over the explorer's services. <see cref="KeyDoor"/> lets a request in (HTTPS, no browser, a key of the scope <c>drive</c>, the count per minute, read-only keys read only); this turns it into calls of
/// <see cref="ListFolder"/>, <see cref="ReadEntry"/>, <see cref="OpenDownload"/>, <see cref="UploadFile"/>, <see cref="MakeFolder"/>, <see cref="RenameEntry"/>, <see cref="CopyEntries"/> and <see cref="DeleteEntries"/> as the person of the key. It holds NO rule of rights
/// of its own and touches no file itself. Only My files and Shared exist here.
/// </summary>
internal static partial class DavDoor
{
    public static void MapDavDoor(this IEndpointRouteBuilder app)
    {
        foreach (var path in new[] { DavPaths.Root, DavPaths.Rest })
            foreach (var method in DavPaths.Methods)
                app.MapMethods(path, [method], (HttpContext ctx) => KeyDoor.RunAsync(ctx, DavPaths.Scope, (scope, caller) => Handle(ctx, scope, caller))).ExcludeFromDescription();
        app.MapMethods(DavPaths.Inbox, ["PUT"], (HttpContext ctx) => KeyDoor.RunAsync(ctx, DavPaths.Scope, (scope, caller) => ReceiveInbox(ctx, scope, caller))).ExcludeFromDescription();
    }

    /// <summary>One request: who asks and what their address names.</summary>
    private sealed record Call(HttpContext Ctx, RequestScope Scope, Caller Caller, DavTarget Target, DavLocks Locks)
    {
        public CancellationToken Ct => Ctx.RequestAborted;
        public T Get<T>() where T : notnull => Ctx.RequestServices.GetRequiredService<T>();
        public ValueTask<Result<TOut>> Run<TService, TIn, TOut>(TIn input) where TService : Service<TIn, TOut> => Scope.Run(Get<TService>(), input, Ct);

        /// <summary>Whose files a lock stands in: a person's own, or everybody's.</summary>
        public Guid Space(string? place) => place == FilePlaces.MineId ? Caller.UserId : Guid.Empty;
    }

    private static async Task Handle(HttpContext ctx, RequestScope scope, Caller caller)
    {
        var raw = ctx.Features.Get<IHttpRequestFeature>()?.RawTarget ?? "";
        var query = raw.IndexOf('?');
        var (status, target) = DavTarget.Parse(query < 0 ? raw : raw[..query], ctx.RequestServices.GetRequiredService<DavFolders>());
        // nothing is made beside the two places: a change there is refused, not "not found"
        if (target is null) { End(ctx, status == 404 && ctx.Request.Method is "PUT" or "MKCOL" or "LOCK" ? 403 : status); return; }
        var call = new Call(ctx, scope, caller, target, ctx.RequestServices.GetRequiredService<DavLocks>());
        // every line of the history written for this request says that it came through the drive, and from which computer
        using var through = FileAudit.Through(caller.Client ?? "");
        try
        {
            await (ctx.Request.Method.ToUpperInvariant() switch
            {
                "OPTIONS" => Options(call),
                "PROPFIND" => PropFind(call),
                "GET" => Get(call, body: true),
                "HEAD" => Get(call, body: false),
                "PUT" => Put(call),
                "MKCOL" => MakeCollection(call),
                "DELETE" => Delete(call),
                "MOVE" => Transfer(call, move: true),
                "COPY" => Transfer(call, move: false),
                "LOCK" => Lock(call),
                "UNLOCK" => Unlock(call),
                "PROPPATCH" => PropPatch(call),
                _ => Done(ctx, 405),
            });
        }
        catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested) { }          // the client went away
    }

    private static void End(HttpContext ctx, int status)
    {
        ctx.Response.StatusCode = status;
        if (status is 429 or 503) ctx.Response.Headers.RetryAfter = "5";
    }

    private static Task Done(HttpContext ctx, int status) { End(ctx, status); return Task.CompletedTask; }

    private static async Task Xml(HttpContext ctx, int status, byte[] body)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/xml; charset=utf-8";
        ctx.Response.ContentLength = body.Length;
        await ctx.Response.Body.WriteAsync(body, ctx.RequestAborted);
    }

    /// <summary>The status of a refusal of a service.</summary>
    private static int StatusOf(Error e) => e.Code.Split('.')[^1] switch
    {
        "not_found" or "connection_not_found" => 404,
        "no_space" => 507,
        "locked" => 423,
        "key_ended" => 401,
        "exists" => 412,
        "rate_limited" => 429,
        "busy" => 503,
        "too_large" or "too_many_items" or "too_deep" => 413,
        "denied" or "read_only" or "invalid_name" or "invalid_path" or "into_itself" or "same_place" or "root_forbidden" or "protected_path" => 403,
        "type_mismatch" or "target_is_link" or "not_a_directory" or "not_empty" or "changed" or "trash_other_disk" => 409,
        "not_a_file" => 405,
        "cancelled" => 400,
        _ => 500,
    };

    private static Task Refuse(Call c, Error e) => Done(c.Ctx, StatusOf(e));

    /// <summary>
    /// What a change asks again on its way, after the request was let in: no other key holds a lock on what it changes, and its own key still holds (not ended, the person not blocked; asked at most once a second in a long transfer). It throws to stop.
    /// </summary>
    private static Func<CancellationToken, Task> Still(Call c, Func<bool> locked)
    {
        System.Diagnostics.Stopwatch? asked = null;
        return async ct =>
        {
            if (locked()) throw new FileRuleException("locked", "Another key holds a lock.");
            if (asked is not null && asked.Elapsed < TimeSpan.FromSeconds(1)) return;
            if (!await c.Scope.CallerStillHoldsAsync(ct)) throw new FileRuleException("key_ended", "The key was ended.");
            asked = System.Diagnostics.Stopwatch.StartNew();
        };
    }

    private static Task Options(Call c)
    {
        var h = c.Ctx.Response.Headers;
        h["DAV"] = "1, 2";
        h["MS-Author-Via"] = "DAV";                    // what Windows looks for before it writes
        h.Allow = string.Join(", ", DavPaths.Methods);
        h.AcceptRanges = "bytes";
        c.Ctx.Response.ContentLength = 0;
        return Done(c.Ctx, 200);
    }

    // ---- what is there ----

    private static readonly RemoteEntry PlaceFolder = new("/", "/", RemoteKind.Directory, 0, DateTimeOffset.UnixEpoch, "");

    /// <summary>
    /// The entry at a path of a place, with the path as it is stored: a name sent in the other Unicode form (<see cref="DavNames"/>) is found, segment by segment, among the folder's own. Null entry: nothing there, and the path holds the composed
    /// form of what would be new.
    /// </summary>
    private static async Task<(string Path, RemoteEntry? Entry, Error? Refused)> FindAsync(Call c, string place, string path)
    {
        var read = await c.Run<ReadEntry, FileInput, EntryView>(new FileInput(place, path));
        if (read.Ok) return (path, read.Value.Entry, null);
        if (StatusOf(read.Error!) != 404) return (path, null, read.Error);
        if (path.All(char.IsAscii)) return (path, null, null);
        var current = "/";
        var there = true;          // below what is not there nothing is looked up (and no folder listed, which would be a failure in the history)
        foreach (var name in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var next = RemotePath.Join(current, name);
            if (there && !(await c.Run<ReadEntry, FileInput, EntryView>(new FileInput(place, next))).Ok)
            {
                if (!name.All(char.IsAscii) && await c.Run<ListFolder, ListInput, FolderView>(new ListInput(place, current)) is { Ok: true } list
                    && list.Value.Entries.FirstOrDefault(e => DavNames.Compose(e.Name) == DavNames.Compose(name)) is { } same)
                    next = RemotePath.Join(current, same.Name);
                else there = false;
            }
            current = there ? next : RemotePath.Join(current, DavNames.Compose(name));
        }
        if (current == path) return (path, null, null);
        var again = await c.Run<ReadEntry, FileInput, EntryView>(new FileInput(place, current));
        return (current, again.Ok ? again.Value.Entry : null, null);
    }

    private static string Href(Call c, string? place, string path, bool folder)
    {
        var parts = new List<string>();
        if (place is not null) parts.Add(c.Target.Folder!);          // the folder's name as the client wrote it
        parts.AddRange(path.Split('/', StringSplitOptions.RemoveEmptyEntries));
        var href = c.Ctx.Request.PathBase.ToUriComponent() + DavPaths.Root + string.Concat(parts.Select(p => "/" + Uri.EscapeDataString(p)));
        return folder ? href + "/" : href;
    }
}
