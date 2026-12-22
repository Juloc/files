using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web;

namespace Files.Drive;

/// <summary>
/// What the windows about Google Drive need to know (decision 78): whether this installation has a Google client (its own or the one of the linked JulOS), whether THIS person has a usable connection, and whether they may set the client up.
/// Never a client, a label or a token. <c>Linked</c>: the person has a hub subject, without which they give nothing to another app.
/// </summary>
public sealed record DriveState(bool HasClient, bool Connected, bool CanSetUp, bool Linked);

[NoTool("connecting an account needs the person's own browser session")]
public sealed class ReadDriveState(OutsideClientResolver clients, OutsideStore store, Permissions permissions, HubPeople hub) : Service<None, DriveState>
{
    // Execute: the resolver may ask the linked JulOS for the client (no open transaction around a call)
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<DriveState>> Run(Call<None> c)
    {
        var client = await clients.GetClientAsync(DriveGoogle.Provider, c.Ct);
        var account = await store.ViewAsync(c.UserId, DriveGoogle.Provider, c.Ct);
        return new DriveState(client is not null, account.Connected && account.State == OutsideState.Connected, permissions.Has(c.Caller.Role, BasePermissions.Settings), await hub.SubOfAsync(c.UserId, c.Ct) is { Length: > 0 });
    }
}
