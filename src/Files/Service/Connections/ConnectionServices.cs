using Base.Core;
using Base.Service;
using Files.Explorer;
using Files.Julos;
using Npgsql;

namespace Files.Connections;

/// <summary>
/// The connections of the person, by name: where to log on and how, never the password or key (it is in the JulOS vault, decision 64). Only the person's own: another person's connection never appears (DATA-01). Needs no JulOS: the list is Files' own rows.
/// </summary>
[NoTool("the connections are the person's own set-up of their machines, not a tool (decision 9)")]
public sealed class ListConnections(NpgsqlDataSource db) : Service<None, IReadOnlyList<ConnectionView>>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<IReadOnlyList<ConnectionView>>> Run(Call<None> c) => await ConnectionStore.ListAsync(db, c.UserId, c.Ct);
}

/// <summary>
/// The machines of the person's JulOS, for the picker of a new connection (the hosts door, scope <c>hosts</c>): id, name, host name, system and whether an agent is online; no secret. A call to another server, so it is an execute service (PERF-01);
/// without JulOS the answer is the stable code <c>julos_not_connected</c> and the person can still type an address by hand.
/// </summary>
[NoTool("the list of machines is the person's own, shown to them to pick from")]
public sealed class ListJulosHosts(IJulosLink link, IJulosDoors doors) : Service<None, IReadOnlyList<HostRow>>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<IReadOnlyList<HostRow>>> Run(Call<None> c)
    {
        var opened = await link.OpenAsync(c.UserId, JulosScopes.Hosts, c.Ct);
        if (!opened.Ok) return opened.Error!;
        var hosts = await doors.ListHostsAsync(opened.Value, c.Ct);
        if (!hosts.Ok) return FileErrors.Of(JulosCodes.Of(hosts.Failure));
        return hosts.Value!.ToList();      // a list, not the interface: a conversion to Result does not start from an interface type
    }
}

/// <summary>
/// Adds a connection. The secret goes into the JulOS vault FIRST and the row follows: when the vault refuses (not connected, unreachable, full) nothing is stored, and when the row cannot be stored the vault entry is taken away again. It asks for a fresh
/// proof like every change of the explorer (AUTH-15, <see cref="Changes.Purpose"/>; the input is checked before the proof is asked) and writes a history line that names the connection, never the secret or the address. A call to another server: execute (PERF-01).
/// </summary>
[NoTool("adding a connection stores a password or key: the person's own step, confirmed by them")]
public sealed class AddConnection(NpgsqlDataSource db, ConnectionVault vault, ConnectionAudit audit, TimeProvider clock) : Service<ConnectionInput, ConnectionView>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { StepUp = Changes.Purpose };

    protected override Error? Validate(ConnectionInput i) => i.Check(secretRequired: true);

    protected override async ValueTask<Result<ConnectionView>> Run(Call<ConnectionInput> c)
    {
        var (_, name, address, port, login, kind, secret, passphrase) = c.In.Parse(secretRequired: true);
        var id = Guid.NewGuid();
        if ((await ConnectionStore.ListAsync(db, c.UserId, c.Ct)).Count >= ConnectionStore.MaxPerPerson) return FileErrors.Of("too_many_items");
        if (await audit.StartedAsync(c.UserId, id, name, ConnectionAudit.Add) is { } stopped) return stopped;
        if (await vault.PutAsync(c.UserId, id, kind, secret!, passphrase, create: true, c.Ct) is { } refused)
        {
            await audit.DoneAsync(c.UserId, id, name, ConnectionAudit.Add, refused);
            return refused;
        }
        ConnectionView? made = null;
        try { made = await ConnectionStore.AddAsync(db, c.UserId, id, name, c.In.HostId, address, port, login, kind, clock.GetUtcNow(), c.Ct); }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { }
        if (made is null)
        {
            // the row is not there: the secret must not stay behind in the vault
            await vault.DeleteAsync(c.UserId, id, CancellationToken.None);
            var failed = FileErrors.Of("failed");
            await audit.DoneAsync(c.UserId, id, name, ConnectionAudit.Add, failed);
            return failed;
        }
        await audit.DoneAsync(c.UserId, id, name, ConnectionAudit.Add, null);
        return made;
    }
}

/// <summary>
/// Changes the name, the machine, the address, the port, the login or the kind of a connection of the person. A new password or key (the secret field) replaces the vault entry; without one the stored secret stays, but a changed kind needs a new secret.
/// A changed address or port forgets the confirmed host key (it is another machine). Another person's connection is <c>connection_not_found</c>. The vault is asked only when a secret is given. Same proof and history as adding.
/// </summary>
[NoTool("changing a connection can replace a password or key: the person's own step, confirmed by them")]
public sealed class ChangeConnection(NpgsqlDataSource db, ConnectionVault vault, ConnectionAudit audit, TimeProvider clock) : Service<ChangeConnectionInput, ConnectionView>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { StepUp = Changes.Purpose };

    protected override Error? Validate(ChangeConnectionInput i)
    {
        if (i.Data is null || !Guid.TryParse(i.Id, out _)) return new Error(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string> { ["id"] = Validator.NotValid });
        return i.Data.Check(secretRequired: false);
    }

    protected override async ValueTask<Result<ConnectionView>> Run(Call<ChangeConnectionInput> c)
    {
        var id = Guid.Parse(c.In.Id!);
        var (_, name, address, port, login, kind, secret, passphrase) = c.In.Data.Parse(secretRequired: false);
        if (await ConnectionStore.FindAsync(db, c.UserId, id, c.Ct) is not { } current) return FileErrors.Of("connection_not_found");
        if (secret is null && kind != current.AuthKind)
            return new Error(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string> { ["secret"] = Validator.Required });
        if (await audit.StartedAsync(c.UserId, id, name, ConnectionAudit.Change) is { } stopped) return stopped;
        if (secret is not null && await vault.PutAsync(c.UserId, id, kind, secret, passphrase, create: false, c.Ct) is { } refused)
        {
            await audit.DoneAsync(c.UserId, id, name, ConnectionAudit.Change, refused);
            return refused;
        }
        ConnectionView? changed = null;
        try { changed = await ConnectionStore.ChangeAsync(db, c.UserId, id, name, c.In.Data.HostId, address, port, login, kind, clock.GetUtcNow(), c.Ct); }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { }
        if (changed is null)
        {
            var failed = FileErrors.Of("connection_not_found");
            await audit.DoneAsync(c.UserId, id, name, ConnectionAudit.Change, failed);
            return failed;
        }
        await audit.DoneAsync(c.UserId, id, name, ConnectionAudit.Change, null);
        return changed;
    }
}

/// <summary>
/// Removes a connection of the person and its entry in the vault. The vault entry goes FIRST: when JulOS cannot be reached the connection stays (nothing is left behind in the vault without a row that names it). An entry that is already gone is fine.
/// Another person's connection is <c>connection_not_found</c>. Same proof and history as adding.
/// </summary>
[NoTool("removing a connection deletes a stored secret: the person's own step, confirmed by them")]
public sealed class RemoveConnection(NpgsqlDataSource db, ConnectionVault vault, ConnectionAudit audit) : Service<string, None>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { StepUp = Changes.Purpose };

    protected override Error? Validate(string id) => Guid.TryParse(id, out _) ? null : new Error(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string> { ["id"] = Validator.NotValid });

    protected override async ValueTask<Result<None>> Run(Call<string> c)
    {
        var id = Guid.Parse(c.In);
        if (await ConnectionStore.FindAsync(db, c.UserId, id, c.Ct) is not { } current) return FileErrors.Of("connection_not_found");
        if (await audit.StartedAsync(c.UserId, id, current.Name, ConnectionAudit.Remove) is { } stopped) return stopped;
        if (await vault.DeleteAsync(c.UserId, id, c.Ct) is { } refused)
        {
            await audit.DoneAsync(c.UserId, id, current.Name, ConnectionAudit.Remove, refused);
            return refused;
        }
        await ConnectionStore.RemoveAsync(db, c.UserId, id, c.Ct);
        await audit.DoneAsync(c.UserId, id, current.Name, ConnectionAudit.Remove, null);
        return new None();
    }
}
