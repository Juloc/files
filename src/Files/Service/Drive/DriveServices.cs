using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web;
using Files.Explorer;

namespace Files.Drive;

/// <summary>
/// What the windows about Google Drive need to know (decision 78): whether this installation has a Google client (its own or the one of the linked JulOS), whether THIS person has a usable connection, and whether they may set the client up.
/// Never a client or a token. <c>Accounts</c>: the person's OWN Google accounts (also those whose grant has ended). <c>Connected</c>: one of them works. <c>Linked</c>: the person has a hub subject, without which they give nothing to another app.
/// </summary>
public sealed record DriveState(bool HasClient, bool Connected, bool CanSetUp, bool Linked, IReadOnlyList<DriveAccount> Accounts);

/// <summary>One connected Google account: the number of its connection, its place, its address, whether it works, and whether it runs on JulOS's client.</summary>
public sealed record DriveAccount(Guid Id, string Place, string Name, bool Connected, bool HubClient);

[NoTool("connecting an account needs the person's own browser session")]
public sealed class ReadDriveState(OutsideClientResolver clients, OutsideStore store, Permissions permissions, HubPeople hub) : Service<None, DriveState>
{
    // Execute: the resolver may ask the linked JulOS for the client (no open transaction around a call)
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<DriveState>> Run(Call<None> c)
    {
        var client = await clients.GetClientAsync(DriveGoogle.Provider, c.Ct);
        var accounts = (await store.ListAsync(c.UserId, DriveGoogle.Provider, c.Ct)).Where(a => a.Id is not null)
            .Select(a => new DriveAccount(a.Id!.Value, FilePlaces.DriveOf(a.Id.Value), a.Label ?? "", a.State == OutsideState.Connected, a.HubClient)).ToArray();
        return new DriveState(client is not null, accounts.Any(a => a.Connected), permissions.Has(c.Caller.Role, BasePermissions.Settings), await hub.SubOfAsync(c.UserId, c.Ct) is { Length: > 0 }, accounts);
    }
}

/// <summary>The folders kept in memory go after base has disconnected an account of the person (decision 80); the rest went with the connection (<see cref="DriveGoogle.Outside"/>). Only the caller's own.</summary>
[NoTool("disconnecting is the person's own decision")]
public sealed class ForgetDrive(DriveCache cache) : Service<None, None>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override ValueTask<Result<None>> Run(Call<None> c)
    {
        cache.Forget(c.UserId);
        return ValueTask.FromResult<Result<None>>(new None());
    }
}
