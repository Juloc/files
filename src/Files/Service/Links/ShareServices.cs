using Base.Core;
using Base.Service;
using Base.Web;
using Files.Explorer;
using Files.Thumbs;
using Npgsql;

namespace Files.Links;

/// <summary>What the two public services share: the guessing budget of an address and the one way a link is turned into a file.</summary>
internal static class Shares
{
    /// <summary>As the base's public door (FILE-04): every request of an address counts against 60 a minute, a miss against 10 more, so guessing is slow and an owner's real link is never in the way.</summary>
    public const int PerMinute = 60, MissesPerMinute = 10;

    public const string Bucket = "slink", MissBucket = "slink-miss";

    /// <summary>The answer 429, or null while the address is within its budget (the request is counted).</summary>
    public static Error? Gate(RateLimit limit, string address) => limit.Allow(Bucket, address, PerMinute, out var wait) ? null : Error.TooMany(wait);

    /// <summary>The ONE answer of every refusal (unknown, expired, taken back, moved, deleted, no longer readable, a blocked maker): the base's 404; a guesser who misses too often is told to wait.</summary>
    public static Error Miss(RateLimit limit, string address) => limit.Allow(MissBucket, address, MissesPerMinute, out var slow) ? Error.NotFound() : Error.TooMany(slow);

    /// <summary>
    /// Opens the place of the link AS ITS MAKER and looks at the file: it must still be a file the maker can read there, no larger than <c>files.max_mb</c>, and THE file the link was made for (same size and time as stored at creation: a link shares that content, not whatever is there later). Null for anything else (the caller answers the one 404). Only the app's own places: a stranger's
    /// request never opens a connection to a machine. The caller disposes the session.
    /// </summary>
    public static async Task<(OpenedPlace Opened, RemoteEntry Entry)?> ResolveAsync(PlaceAccess access, LinkRow link, CancellationToken ct)
    {
        if (!FilePlaces.IsLocal(link.PlaceId)) return null;
        OpenedPlace opened;
        try { opened = await access.OpenOnBehalfAsync(link.UserId, link.PlaceId, null, null, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { return null; }
        try
        {
            var entry = await opened.Session.StatAsync(link.Path, follow: true, ct);
            var config = await access.Settings.ReadAsync(ct);
            if (entry is { Kind: RemoteKind.File } && entry.Size <= config.MaxBytes && entry.Size == link.Size && LinkStore.Stamp(entry.Modified) == LinkStore.Stamp(link.Modified)) return (opened, entry);
        }
        catch (Exception e) when (e is not OperationCanceledException) { /* a file that cannot be read is not shared */ }
        await opened.Session.DisposeAsync();
        return null;
    }
}

/// <summary>
/// What the public page of a link shows (decision 32): the name, the size, whether it is a picture and until when it works. Public: no session, no caller. It counts nothing (only the bytes count) and tells nothing about WHY a link does not open
/// (<see cref="Shares.Miss"/>). Reading as the maker means the file must be there, a file, still readable and unchanged since the link was made: an edited file, a file changed outside the app, and a blocked maker end the link at once (the app also deletes the links of what it removes or replaces).
/// // stopgap until base offers path share links (C-14).
/// </summary>
public sealed class ReadShare(NpgsqlDataSource db, TimeProvider clock, PlaceAccess access, RateLimit limit) : Service<string, ShareView>
{
    public override ServiceInfo Info => ServiceInfo.Public(Op.Execute);

    protected override async ValueTask<Result<ShareView>> Run(Call<string> c)
    {
        var address = c.Client.Address ?? "";
        if (Shares.Gate(limit, address) is { } wait) return wait;
        if (await LinkStore.FindAsync(db, c.In, clock.GetUtcNow(), c.Ct) is not { } link) return Shares.Miss(limit, address);
        if (await Shares.ResolveAsync(access, link, c.Ct) is not { } resolved) return Shares.Miss(limit, address);
        var (opened, entry) = resolved;
        await using var session = opened.Session;
        try
        {
            await using var stream = await session.OpenReadAsync(link.Path, c.Ct);
            var (type, _) = await Pictures.ReadAsync(stream, c.Ct);
            return new ShareView(RemotePath.NameOf(link.Path), entry.Size, type is not null, link.Expires);
        }
        catch (Exception e) when (e is not OperationCanceledException) { return Shares.Miss(limit, address); }
    }
}

/// <summary>
/// The bytes of a link, for the public file door (<see cref="ShareDoors"/>): the same checks as <see cref="ReadShare"/>, then the request is counted and the file is opened for the door to stream. The door always sends an attachment; only a picture of
/// the four types (by its bytes) may be shown inline, and only when asked. At most 6 streams at once per maker, so a stranger cannot take all of the maker's own transfers.
/// // stopgap until base offers path share links (C-14).
/// </summary>
public sealed class OpenShare(NpgsqlDataSource db, TimeProvider clock, PlaceAccess access, RateLimit limit) : Service<ShareOpen, OpenedFile>
{
    public const int MaxStreams = 6;

    public override ServiceInfo Info => ServiceInfo.Public(Op.Execute);

    protected override async ValueTask<Result<OpenedFile>> Run(Call<ShareOpen> c)
    {
        var address = c.Client.Address ?? "";
        if (Shares.Gate(limit, address) is { } wait) return wait;
        if (await LinkStore.FindAsync(db, c.In.Token, clock.GetUtcNow(), c.Ct) is not { } link) return Shares.Miss(limit, address);
        if (await Shares.ResolveAsync(access, link, c.Ct) is not { } resolved) return Shares.Miss(limit, address);
        var (opened, entry) = resolved;
        if (!access.Enter(link.UserId, "share", MaxStreams)) { await opened.Session.DisposeAsync(); return Error.TooMany(5); }
        var handed = false;
        Stream? stream = null;
        try
        {
            stream = await opened.Session.OpenReadAsync(link.Path, c.Ct);
            var (picture, head) = await Pictures.ReadAsync(stream, c.Ct);
            // the length comes from the stream that is handed out (a change between the look and the open is a miss), never from the earlier look
            var length = stream.CanSeek ? stream.Length : entry.Size;
            if (length != link.Size) return Shares.Miss(limit, address);
            await LinkStore.CountAsync(db, link.Id, c.Ct);
            handed = true;
            return new OpenedFile(stream, length, RemotePath.NameOf(link.Path), opened.Session, false, picture is not null && c.In.Inline ? Pictures.TypeOf(picture) : null, head, release: () => access.Leave(link.UserId, "share"));
        }
        catch (Exception e) when (e is not OperationCanceledException) { return Shares.Miss(limit, address); }
        finally
        {
            if (!handed)
            {
                if (stream is not null) await stream.DisposeAsync();
                access.Leave(link.UserId, "share");
                await opened.Session.DisposeAsync();
            }
        }
    }
}
