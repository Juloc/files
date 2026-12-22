using Base.Accounts;
using Base.Core;
using Base.Service;
using Files.Explorer;
using Npgsql;

namespace Files.Pick;

/// <summary>What the door hands the service: the connection whose key passed the door's check (never what a body says), its app key, the ticket, the subject of the caller of the consumer and the largest size the consumer takes.</summary>
public sealed record RedeemInput(Guid Connection, string App, string? Ticket, string? Sub, long? MaxBytes);

/// <summary>
/// <c>POST /api/files/v1/pick/redeem</c> (decision 74): the consumer's server turns a ticket into the file's bytes. The ticket is taken in ONE statement that checks the connection, the app's key name, the subject and the time and uses it up (<see cref="PickStore.TakeTicketAsync"/>); anything
/// wrong is the same <c>not_found</c>. The file is then read FRESH as the person who chose it: a file whose size or time is not the one at the choosing is <c>changed</c> (409), one larger than the consumer's <c>X-Max-Bytes</c> is <c>too_large</c> (413), a root place is never read.
/// The history gets "started" before a byte leaves (fail-closed; without a line nothing is given) and the result after, both with the app's name in the detail ("given to {app}"). At most 3 transfers at once per person; the ticket is gone then, the person chooses again.
/// </summary>
public sealed class RedeemPick(PlaceAccess access, HubPeople hub, NpgsqlDataSource db, TimeProvider clock) : Service<RedeemInput, OpenedFile>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    protected override async ValueTask<Result<OpenedFile>> Run(Call<RedeemInput> c)
    {
        if (await PickStore.TakeTicketAsync(db, c.In.Ticket, c.In.Connection, c.In.App, c.In.Sub, clock.GetUtcNow(), c.Ct) is not { } t) return FileErrors.Of("not_found");
        // the person who chose must still be there and active, with the same subject, when the bytes move (a block or a removal after the choosing ends it)
        if (await hub.SubOfAsync(t.UserId, c.Ct) != t.Sub) return FileErrors.Of("not_found");
        if (!access.Enter(t.UserId, "transfer", PlaceAccess.MaxStreams)) return FileErrors.Of("busy");
        var handed = false;
        OpenedPlace? opened = null;
        try
        {
            try { opened = await access.OpenAsync(t.UserId, t.Place, null, null, c.Ct); }
            catch (PlaceProblem p) when (p.Code == "drive_connect") { return FileErrors.Of("not_found"); }          // Google was disconnected after the choosing: the ticket is nothing any more
            catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
            var place = opened.Place;
            if (place.Root) return FileErrors.Of("pick_root");
            try
            {
                var entry = await opened.Session.StatAsync(t.Path, follow: false, c.Ct);
                if (entry is null || entry.Kind != RemoteKind.File) return FileErrors.Of("not_found");
                if (entry.Size != t.Size || PickStore.Stamp(entry.Modified) != t.Modified) return FileErrors.Of("changed");
                // a place with ids of its own (Google Drive): the path must still lead to the very file that was chosen, and that one is read
                if (t.FileId is not null && (opened.Session as IStableIds)?.IdOf(t.Path) != t.FileId) return FileErrors.Of("changed");
                if (c.In.MaxBytes is { } max && entry.Size > max) return FileErrors.Of("too_large");
                if (await access.StartedAsync(t.UserId, place, "give", t.Path, 1, t.App) is { } stopped) return stopped;
                var stream = await opened.Session.OpenReadAsync(t.Path, c.Ct);
                // a Google document says its size only when it is opened (the export, decision 78): that length is announced, and the consumer's limit holds for it
                var length = entry.Size >= 0 ? entry.Size : stream.Length;
                if (c.In.MaxBytes is { } most && length > most)
                {
                    await stream.DisposeAsync();
                    await access.AuditAsync(t.UserId, place, "give", t.Path, "failed", "too_large");
                    return FileErrors.Of("too_large");
                }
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
        finally
        {
            if (!handed) { access.Leave(t.UserId, "transfer"); if (opened is not null) await opened.Session.DisposeAsync(); }
        }
    }
}
