using Base.Core;
using Base.Service;

namespace Files.Explorer;

/// <summary>
/// A file to download, opened for the door (<see cref="FileDoors"/>) to stream: never the whole file in memory, always an attachment of an unknown type (the door sets both), at most <c>files.max_mb</c>. A link to a file is read as that file, a broken link is
/// <c>not_found</c>, a folder is <c>not_a_file</c>. On a ROOT place it needs the ticket of <see cref="IssueRootTicket"/> and writes <c>started</c> and the result (<see cref="OpenedFile.DoneAsync"/>) to the history. At most 3 transfers at once per person, 60 per minute.
/// </summary>
[NoTool("the explorer is the person's own window on machines, not a tool (decision 9)")]
public sealed class OpenDownload(PlaceAccess access, RootTickets tickets) : Service<FileInput, OpenedFile>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<OpenedFile>> Run(Call<FileInput> c)
    {
        if (!access.Within(c.Caller, "transfer", 60)) return FileErrors.Of("rate_limited");
        var slot = PlaceAccess.Streams(c.Caller, "transfer");
        if (!access.Enter(c.UserId, slot, PlaceAccess.MaxStreams)) return FileErrors.Of("busy");
        var handed = false;
        OpenedPlace? opened = null;
        try
        {
            opened = await access.OpenForAsync(c.Caller, c.In.Place, null, null, c.Ct);
            var place = opened.Place;
            var file = RemotePath.Normalize(c.In.Path, null);
            if (file is null || file == "/") return FileErrors.Of("invalid_path");
            try
            {
                var entry = await opened.Session.StatAsync(file, follow: true, c.Ct);
                if (entry is null) return FileErrors.Of("not_found");
                if (entry.Kind != RemoteKind.File) return FileErrors.Of("not_a_file");
                var config = await access.Settings.ReadAsync(c.Ct);
                if (entry.Size > config.MaxBytes) return FileErrors.Of("too_large");
                if (place.Root)
                {
                    if (!tickets.Take(c.UserId, c.In.Ticket, RootTickets.Canon(place.Id, RootActions.Download, file)))
                    { await access.AuditAsync(c.UserId, place, "download", file, "denied", "root_ticket"); return FileErrors.Of("root_ticket"); }
                    if (await access.StartedAsync(c.UserId, place, "download", file, 1, "root") is { } stopped) return stopped;
                }
                var stream = await opened.Session.OpenReadAsync(file, c.Ct);
                // a file that does not say its size before it is opened (a Google document, decision 78): the stream knows it, and the limit holds for it too
                var length = entry.Size >= 0 ? entry.Size : stream.Length;
                if (length > config.MaxBytes) { await stream.DisposeAsync(); return FileErrors.Of("too_large"); }
                var session = opened.Session;
                handed = true;
                return new OpenedFile(stream, length, RemotePath.NameOf(file), session, place.Root, release: () => access.Leave(c.UserId, slot),
                    done: failure => failure is null ? (place.Root ? access.AuditAsync(c.UserId, place, "download", file, "ok", null, 1) : Task.CompletedTask) : access.AuditAsync(c.UserId, place, "download", file, "failed", failure));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                await access.AuditAsync(c.UserId, place, "download", file, "failed", FileErrors.Code(e));
                return FileErrors.Of(e);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        finally
        {
            if (!handed) { access.Leave(c.UserId, slot); if (opened is not null) await opened.Session.DisposeAsync(); }
        }
    }
}

/// <summary>
/// The narrow inline answer (docs/FILES-VIEWER.md of the old JulOS, <see cref="FilePreview"/>): only a type of the fixed list AND a start that fits it, with a type set by the server. Images and PDF up to <c>files.preview_mb</c>, video and audio up to
/// <c>files.max_mb</c> (they come in ranges). A root place shows images and PDF only, without ranges, and reads only with a ticket. At most 6 preview streams at once per person, 240 per minute. The door sets the headers (nosniff, a strict policy, no cache).
/// </summary>
[NoTool("the explorer is the person's own window on machines, not a tool (decision 9)")]
public sealed class OpenPreview(PlaceAccess access, RootTickets tickets) : Service<FileInput, OpenedFile>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<OpenedFile>> Run(Call<FileInput> c)
    {
        if (!access.Within(c.UserId, "preview", 240)) return FileErrors.Of("rate_limited");
        var file = RemotePath.Normalize(c.In.Path, null);
        if (file is null || file == "/") return FileErrors.Of("invalid_path");
        if (FilePreview.ByName(RemotePath.NameOf(file)) is not { } type) return FileErrors.Of("preview_type");
        if (!access.Enter(c.UserId, "preview", FilePreview.MaxStreams)) return FileErrors.Of("busy");
        var handed = false;
        OpenedPlace? opened = null;
        try
        {
            opened = await access.OpenAsync(c.UserId, c.In.Place, null, null, c.Ct);
            var place = opened.Place;
            var root = place.Root;
            async Task<Result<OpenedFile>> Refuse(string code) { await access.AuditAsync(c.UserId, place, "preview", file, "failed", code); return FileErrors.Of(code); }
            try
            {
                var config = await access.Settings.ReadAsync(c.Ct);
                if (FilePreview.Refuse(RemotePath.NameOf(file), 0, root, 0, config.MaxBytes) is { } notShown) return await Refuse(notShown);
                var entry = await opened.Session.StatAsync(file, follow: true, c.Ct);
                if (entry is null) return FileErrors.Of("not_found");
                if (entry.Kind != RemoteKind.File) return FileErrors.Of("not_a_file");
                if (FilePreview.Refuse(RemotePath.NameOf(file), entry.Size, root, config.PreviewBytes, config.MaxBytes) is { } tooLarge) return await Refuse(tooLarge);
                if (root)
                {
                    if (!tickets.Take(c.UserId, c.In.Ticket, RootTickets.Canon(place.Id, RootActions.Preview, file)))
                    { await access.AuditAsync(c.UserId, place, "preview", file, "denied", "root_ticket"); return FileErrors.Of("root_ticket"); }
                    if (await access.StartedAsync(c.UserId, place, "preview", file, 1, "root") is { } stopped) return stopped;
                }
                var stream = await opened.Session.OpenReadAsync(file, c.Ct);
                // the size of a Google document is known only now (decision 78)
                var length = entry.Size >= 0 ? entry.Size : stream.Length;
                if (FilePreview.Refuse(RemotePath.NameOf(file), length, root, config.PreviewBytes, config.MaxBytes) is { } big) { await stream.DisposeAsync(); return await Refuse(big); }
                string? bad;
                byte[] head;
                try { (bad, head) = await FilePreview.ReadHeadAsync(stream, type, length, c.Ct); }
                catch { await stream.DisposeAsync(); throw; }       // reading the head failed: the stream does not stay open (A4-6)
                if (bad is not null) { await stream.DisposeAsync(); return await Refuse(bad); }
                var session = opened.Session;
                handed = true;
                return new OpenedFile(stream, length, RemotePath.NameOf(file), session, root, type, head, release: () => access.Leave(c.UserId, "preview"),
                    done: failure => failure is null ? (root ? access.AuditAsync(c.UserId, place, "preview", file, "ok", null, 1) : Task.CompletedTask) : access.AuditAsync(c.UserId, place, "preview", file, "failed", failure))
                {
                    Part = session is IRangedRead ranged ? (start, end, ct) => ranged.OpenRangeAsync(file, start, end, ct) : null,
                };
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                await access.AuditAsync(c.UserId, place, "preview", file, "failed", FileErrors.Code(e));
                return FileErrors.Of(e);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        finally
        {
            if (!handed) { access.Leave(c.UserId, "preview"); if (opened is not null) await opened.Session.DisposeAsync(); }
        }
    }
}

/// <summary>
/// The permission to read ONE file of a ROOT place, once (decision 3): the old JulOS asked for a prepared confirmation before every read as root. A critical step (AUTH-15): the question's button is the press, and the answer is a
/// one-time ticket for exactly this place, action (<see cref="RootActions"/>) and path (<see cref="RootTickets"/>, 60 seconds). It reads nothing and asks no place: the read itself checks that the place is a root place and writes the history.
/// </summary>
[NoTool("a read as root needs the person's own proof, never an AI's (TOOL-04)")]
public sealed class IssueRootTicket(RootTickets tickets) : Service<RootReadInput, string>
{
    public const string Purpose = "files.root";

    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { StepUp = Purpose };

    protected override Error? Validate(RootReadInput input)
    {
        var v = new Validator();
        if (string.IsNullOrEmpty(input.Place) || input.Place.Length > 64) v.Fail("place", Validator.NotValid);
        if (!RootActions.Ok(input.Action)) v.Fail("action", Validator.NotValid);
        if (RemotePath.Normalize(input.Path, null) is not { } p || p == "/") v.Fail("path", Validator.NotValid);
        return v.Error;
    }

    protected override ValueTask<Result<string>> Run(Call<RootReadInput> c)
    {
        var path = RemotePath.Normalize(c.In.Path, null)!;
        return ValueTask.FromResult<Result<string>>(tickets.Issue(c.UserId, RootTickets.Canon(c.In.Place!, c.In.Action!, path)) is { } ticket ? ticket : FileErrors.Of("busy"));
    }
}
