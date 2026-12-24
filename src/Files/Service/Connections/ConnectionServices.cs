using Base.Core;
using Base.Service;
using Files.Explorer;
using Files.Julos;
using Npgsql;

namespace Files.Connections;

/// <summary>Whether this person's machines are JulOS's hosts (JulOS mode: the scope <c>hosts</c> opens for them) or their own added machines. The same test the list of machines makes.</summary>
[Tool]
public sealed class ReadMachineMode(IJulosLink link, PlaceAccess access) : Service<None, MachineMode>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ReadsOnly = true };

    protected override async ValueTask<Result<MachineMode>> Run(Call<None> c)
    {
        if (await access.ReleasedAsync(c.Caller, c.Ct) is { Any: false }) return FileErrors.Of("not_released");
        return new MachineMode((await link.OpenAsync(c.UserId, JulosScopes.Hosts, c.Ct)).Ok);
    }
}

/// <summary>
/// Adds a machine by its address and a name, for any person, also beside the machines of JulOS (decisions 69 and 137: a NAS has no agent and so does not stand in JulOS's list): port 22, no user name yet (the first opening asks for it and may remember it, sealed in Files). It is no critical step (decision 72), at most <see cref="ConnectionStore.MaxPerPerson"/> machines, and writes a history line with the name, never the address.
/// </summary>
[NoTool("adding a machine is the person's own step, confirmed by them")]
public sealed class AddMachine(NpgsqlDataSource db, ConnectionAudit audit, TimeProvider clock) : Service<MachineInput, ConnectionView>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override Error? Validate(MachineInput i) => i.Parse().Error;

    protected override async ValueTask<Result<ConnectionView>> Run(Call<MachineInput> c)
    {
        var (_, address, name, port) = c.In.Parse();
        var id = Guid.NewGuid();
        if (await audit.StartedAsync(c.UserId, id, name, ConnectionAudit.Add) is { } stopped) return stopped;
        ConnectionView? made = null;
        try { made = await ConnectionStore.AddAsync(db, c.UserId, id, name, null, address, port, "", ConnectionInput.Password, clock.GetUtcNow(), c.Ct); }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { }
        // no row means the person has the most machines allowed (or the database failed)
        var failure = made is null ? FileErrors.Of((await ConnectionStore.ListAsync(db, c.UserId, c.Ct)).Count(r => r.HostId is null) >= ConnectionStore.MaxPerPerson ? "too_many_items" : "failed") : null;
        await audit.DoneAsync(c.UserId, id, name, ConnectionAudit.Add, failure);
        return failure is null ? made! : failure;
    }
}

/// <summary>
/// "Read only" or "read and write" for one machine of the person (decision 139). It counts from the next step on, for the person and for the AI alike (which asks before every change there anyway, decision 105). A JulOS host nobody signed in to has no access yet: the
/// choice stands in the sign-in. Another person's machine is <c>connection_not_found</c>. A line goes to the history.
/// </summary>
[NoTool("what may be changed on a machine is the person's own word, never the AI's")]
public sealed class SetMachineAccess(NpgsqlDataSource db, ConnectionAudit audit, TimeProvider clock) : Service<MachineAccessInput, None>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override Error? Validate(MachineAccessInput i) => RemoveMachine.Parse(i.Id) is null ? new Error(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string> { ["id"] = Validator.NotValid }) : null;

    protected override async ValueTask<Result<None>> Run(Call<MachineAccessInput> c)
    {
        if (PlaceAccess.IsAi(c.Caller)) return FileErrors.Of("ai_person_only");
        var (key, byHost) = RemoveMachine.Parse(c.In.Id)!.Value;
        if ((await ConnectionStore.ListAsync(db, c.UserId, c.Ct)).FirstOrDefault(r => byHost ? r.HostId == key : r.Id == key && r.HostId is null) is not { } row) return FileErrors.Of("connection_not_found");
        if (row.ReadOnly == c.In.ReadOnly) return new None();
        if (await audit.StartedAsync(c.UserId, row.Id, row.Name, ConnectionAudit.Change) is { } stopped) return stopped;
        await ConnectionStore.SetReadOnlyAsync(db, c.UserId, row.Id, c.In.ReadOnly, clock.GetUtcNow(), c.Ct);
        await audit.DoneAsync(c.UserId, row.Id, row.Name, ConnectionAudit.Change, null);
        return new None();
    }
}

/// <summary>
/// Removes a machine of the person and what is remembered for it: the row with its sealed password, and the vault entry of a JulOS host's row (the vault entry goes first: when JulOS cannot be reached the row stays). The input is
/// the id of the row, or the place id <c>h-&lt;hostGuidN&gt;</c> of a JulOS host (then the person's row for that host: the saved logon is forgotten, the host stays in the list). Another person's machine is <c>connection_not_found</c>. A critical step (AUTH-15, decision 72): without the press of "Really?" nothing is removed; the history is written as for adding.
/// </summary>
[NoTool("the browser's step is confirmed by its button; the AI's tool is Files.Tools.RemoveMachine, asked each time (decision 92)")]
public sealed class RemoveMachine(NpgsqlDataSource db, ConnectionVault vault, ConnectionAudit audit, AiReleases releases) : Service<string, None>
{
    /// <summary>The purpose of the "Really?" (AUTH-15): it deletes the stored password, so the form that posts it carries it as <c>_confirms</c>.</summary>
    public const string Purpose = "files.machine_remove";

    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { StepUp = Purpose };

    protected override Error? Validate(string id) => Parse(id) is null ? new Error(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string> { ["id"] = Validator.NotValid }) : null;

    /// <summary>The row id (format D or N) or the host id of a place id <c>h-...</c>; null when it is neither.</summary>
    internal static (Guid Id, bool Host)? Parse(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        if (id.StartsWith("h-", StringComparison.OrdinalIgnoreCase)) return Guid.TryParse(id[2..], out var host) ? (host, true) : null;
        return Guid.TryParse(id, out var row) ? (row, false) : null;
    }

    protected override async ValueTask<Result<None>> Run(Call<string> c) => await ForAsync(c.Caller, c.In, c.Ct);

    /// <summary>The same step for the browser and for the AI's tool in <c>Files.Tools</c>.</summary>
    internal async Task<Result<None>> ForAsync(Caller caller, string i, CancellationToken ct)
    {
        var user = caller.UserId;
        var (key, byHost) = Parse(i)!.Value;
        var rows = await ConnectionStore.ListAsync(db, user, ct);
        if (rows.FirstOrDefault(r => byHost ? r.HostId == key : r.Id == key) is not { } current) return FileErrors.Of("connection_not_found");
        if (await audit.StartedAsync(user, current.Id, current.Name, ConnectionAudit.Remove) is { } stopped) return stopped;
        // the vault entry of a JulOS host's row goes first and must go; a machine of its own may never have had one (best effort)
        var refused = await vault.DeleteAsync(user, current.Id, ct);
        // without the right "vault" there is no secret that Files could reach, so none to delete (A2-1); with no JulOS at all there is no vault either, so a row of a gone JulOS can be removed (A2-2)
        if (refused is not null && current.HostId is not null && refused.Code is not ("files." + JulosCodes.NoRight or "files." + JulosCodes.NotConnected))
        {
            await audit.DoneAsync(user, current.Id, current.Name, ConnectionAudit.Remove, refused);
            return refused;
        }
        await ConnectionStore.RemoveAsync(db, user, current.Id, ct);       // the sealed password is a column of the row and goes with it
        // decision 93: what was released of the machine for the AI ends with it (its place id is "h-<host>" for a JulOS host, else the row's id)
        await releases.EndPlaceAsync(user, current.HostId is { } host ? "h-" + host.ToString("N") : current.Id.ToString("D"), ct);
        await audit.DoneAsync(user, current.Id, current.Name, ConnectionAudit.Remove, null);
        return new None();
    }
}
