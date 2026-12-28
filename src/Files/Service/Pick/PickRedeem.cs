using Base.Accounts;
using Base.Core;
using Base.Service;
using Files.Explorer;
using Npgsql;

namespace Files.Pick;

/// <summary>What the door hands the service: the connection whose key passed the door's check (never what a body says), its app key, the ticket, the subject of the caller of the consumer and the largest size the consumer takes.</summary>
public sealed record RedeemInput(Guid Connection, string App, string? Ticket, string? Sub, long? MaxBytes);

/// <summary>
/// <c>POST /api/files/v1/pick/redeem</c> (decisions 74 and 81): the consumer's server turns a ticket into the file's bytes. The ticket is LOOKED at first (connection, app key name, subject, time; anything wrong is the same <c>not_found</c>) and the person must still be active. The file is
/// then opened FRESH as the person who chose it, a Google document exported, within <see cref="PickLimits.Open"/>: a file whose size or time is not the one at the choosing, or another file behind its path, is <c>changed</c> (409), one larger than the consumer's
/// <c>X-Max-Bytes</c> is <c>too_large</c> (413), too slow is <c>timeout</c> (504), a root place is never read. Only then is the ticket used up, in ONE statement; without it not a byte leaves, and until then a failure leaves the ticket for another try.
/// The history gets "started" before a byte leaves (fail-closed; without a line nothing is given) and the result after, both with the app's name in the detail ("given to {app}"). At most 3 transfers at once per person.
/// </summary>
public sealed class RedeemPick(PlaceAccess access, HubPeople hub, PickLimits limits, NpgsqlDataSource db, TimeProvider clock) : Service<RedeemInput, OpenedFile>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    protected override async ValueTask<Result<OpenedFile>> Run(Call<RedeemInput> c)
    {
        if (await PickStore.FindTicketAsync(db, c.In.Ticket, c.In.Connection, c.In.App, c.In.Sub, clock.GetUtcNow(), c.Ct) is not { } t) return FileErrors.Of("not_found");
        // the person who chose must still be there and active, with the same subject, when the bytes move (a block or a removal after the choosing ends it)
        if (await hub.SubOfAsync(t.UserId, c.Ct) != t.Sub) return FileErrors.Of("not_found");
        if (!access.Enter(t.UserId, "transfer", PlaceAccess.MaxStreams)) return FileErrors.Of("busy");
        var handed = false;
        OpenedPlace? opened = null;
        Stream? stream = null;
        using var soon = CancellationTokenSource.CreateLinkedTokenSource(c.Ct);
        soon.CancelAfter(limits.Open);
        try
        {
            try { opened = await access.OpenOnBehalfAsync(t.UserId, t.Place, null, null, soon.Token); }
            catch (PlaceProblem p) when (p.Code == "drive_connect") { return FileErrors.Of("not_found"); }          // Google was disconnected after the choosing: the ticket is nothing any more
            catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
            var place = opened.Place;
            if (place.Root) return FileErrors.Of("pick_root");
            try
            {
                var entry = await opened.Session.StatAsync(t.Path, follow: false, soon.Token);
                if (entry is null || entry.Kind != RemoteKind.File) return FileErrors.Of("not_found");
                if (entry.Size != t.Size || PickStore.Stamp(entry.Modified) != t.Modified) return FileErrors.Of("changed");
                // a place with ids of its own (Google Drive): the path must still lead to the very file that was chosen, and that one is read
                if (t.FileId is not null && (opened.Session as IStableIds)?.IdOf(t.Path) != t.FileId) return FileErrors.Of("changed");
                if (c.In.MaxBytes is { } max && entry.Size > max) return FileErrors.Of("too_large");
                stream = await opened.Session.OpenReadAsync(t.Path, soon.Token);
                // a Google document says its size only when it is opened (the export): that length is announced, and the consumer's limit holds for it
                var length = entry.Size >= 0 ? entry.Size : stream.Length;
                if (c.In.MaxBytes is { } most && length > most) return FileErrors.Of("too_large");
                // the one statement that uses the ticket up: of two at the same moment one wins
                if (await PickStore.TakeTicketAsync(db, c.In.Ticket, c.In.Connection, c.In.App, c.In.Sub, clock.GetUtcNow(), c.Ct) is null) return FileErrors.Of("not_found");
                if (await access.StartedAsync(t.UserId, place, "give", t.Path, 1, t.App) is { } stopped) return stopped;
                var session = opened.Session;
                handed = true;
                return new OpenedFile(stream, length, RemotePath.NameOf(t.Path), session, root: false, release: () => access.Leave(t.UserId, "transfer"),
                    done: failure => access.AuditAsync(t.UserId, place, "give", t.Path, failure is null ? "ok" : "failed", failure ?? t.App, 1));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                await access.AuditAsync(t.UserId, place, "give", t.Path, "failed", FileErrors.Code(e));
                return FileErrors.Of(e);
            }
        }
        catch (OperationCanceledException) when (soon.IsCancellationRequested && !c.Ct.IsCancellationRequested) { return FileErrors.Of("timeout"); }
        finally
        {
            if (!handed)
            {
                access.Leave(t.UserId, "transfer");
                if (stream is not null) await stream.DisposeAsync();
                if (opened is not null) await opened.Session.DisposeAsync();
            }
        }
    }
}
