using Base.Core;
using Base.Service;
using Files.Explorer;

namespace Files.Nas;

/// <summary>
/// What the wake page and its status door know about one NAS place of one person: the state the NAS app reports now, how long a wake takes about, and whether a wake of this person is under way (a lease noted in memory, since when).
/// <see cref="Step"/> and <see cref="DoorState"/> are the one mapping the page and the door share (<c>sent</c>, <c>starting</c>, <c>ready</c>; <c>waking</c>, <c>ready</c>, <c>error</c>).
/// </summary>
public sealed record WakeView(string Place, string Name, NasState State, int TypicalSeconds, bool Started, int ElapsedSeconds)
{
    public const string Sent = "sent", Starting = "starting", Ready = "ready";

    /// <summary>A wake that is still not ready after this long has failed: four times the usual time, at least five minutes.</summary>
    public int Limit => Math.Max(300, TypicalSeconds * 4);

    public bool Up => State is NasState.Awake or NasState.SleepingSoon;

    public string Step => Up ? Ready : State == NasState.Waking ? Starting : Sent;

    /// <summary><c>ready</c> when the NAS is up; <c>error</c> when no wake of this person is known (<see cref="NasCodes.LeaseLost"/>) or it took too long (<see cref="NasCodes.NotReady"/>); else <c>waking</c>. The code is null unless <c>error</c>.</summary>
    public (string State, string? Error) DoorState => Up ? ("ready", null) : !Started ? ("error", NasCodes.LeaseLost) : ElapsedSeconds > Limit ? ("error", NasCodes.NotReady) : ("waking", null);

    public int ReadyInSeconds => Up ? 0 : Math.Max(0, TypicalSeconds - ElapsedSeconds);
}

/// <summary>Finds the NAS place a person names: one of their own machine places that is the NAS (never an own folder, never another person's machine), with the status asked just now.</summary>
internal static class NasPlaceFind
{
    public static async Task<Result<(FilePlace Place, NasStatus Status)>> OfAsync(PlaceAccess access, NasPlaces nas, Guid user, string? id, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 64 || FilePlaces.IsLocal(id)) return FileErrors.Of(NasCodes.NotPlace);
        var place = (await access.PlacesAsync(user, ct)).FirstOrDefault(p => p.Id == id);
        return place is null ? FileErrors.Of(NasCodes.NotPlace) : await nas.FreshAsync(user, place, ct);
    }
}

/// <summary>
/// The question page and the status door ask this: the state of the NAS (asked from the NAS app now, at most every three seconds while a question is open: the page and the door are the only callers), never a wake. Counted per person and minute (60).
/// </summary>
[Tool]
public sealed class ReadNasWake(PlaceAccess access, NasPlaces nas, NasWakes wakes) : Service<string, WakeView>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ReadsOnly = true };

    protected override async ValueTask<Result<WakeView>> Run(Call<string> c)
    {
        if (!access.Within(c.UserId, "nas-status", 60)) return FileErrors.Of("rate_limited");
        try { await access.EnsureNotRootForAiAsync(c.Caller, c.In, c.Ct); }          // decision 73: never as root through the tool door
        catch (PlaceProblem e) { return FileErrors.Of(e); }
        if (await access.ReleasedAsync(c.Caller, c.Ct) is { } released && !released.On(c.In)) return FileErrors.Of("not_released");          // decision 93
        var found = await NasPlaceFind.OfAsync(access, nas, c.UserId, c.In, c.Ct);
        if (!found.Ok) return found.Error!;
        var (place, status) = found.Value;
        var note = wakes.Of(c.UserId);
        var started = note is not null && note.Place == place.Id;
        return new WakeView(place.Id, place.Name, status.State, status.TypicalWakeSeconds, started, started ? wakes.SecondsSince(note!) : 0);
    }
}

/// <summary>
/// The wake: the one place where Files sends it, and only after the press of "NAS aufwecken" on the question page (a form post with the form's token). The lease is asked with the person's hub id and the reason "Ordner &lt;name&gt; öffnen" for 30 minutes;
/// its id is kept in memory for the renewals. Only the NAS place of the person can be woken. The NAS app keeps the rules (quiet hours, pause, limits) and its refusal comes back as a stable code.
/// </summary>
[NoTool("waking a machine is a person's own press, never a tool's (decision 71)")]
public sealed class WakeNas(PlaceAccess access, NasPlaces nas, NasWakes wakes, INasLink link, INasDoors doors) : Service<string, WakeView>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<WakeView>> Run(Call<string> c)
    {
        if (!access.Within(c.UserId, "nas-wake", 10)) return FileErrors.Of("rate_limited");
        var found = await NasPlaceFind.OfAsync(access, nas, c.UserId, c.In, c.Ct);
        if (!found.Ok) return found.Error!;
        var (place, status) = found.Value;
        var open = await link.OpenAsync(c.UserId, NasScopes.Wake, c.Ct);
        if (!open.Ok) return open.Error!;
        var lease = await doors.LeaseAsync(open.Value, "Ordner " + place.Name + " öffnen", NasWakes.Minutes, confirmed: true, c.Ct);
        if (!lease.Ok) return FileErrors.Of(lease.Code!);
        wakes.Start(c.UserId, lease.Value!.LeaseId, place.Id);
        var state = lease.Value.State is NasState.Awake ? NasState.Awake : status.State is NasState.Waking ? NasState.Waking : lease.Value.State;
        return new WakeView(place.Id, place.Name, state, status.TypicalWakeSeconds, true, 0);
    }
}

/// <summary>Holds the lease awake while the person works in a NAS folder (every five minutes, from the script). Does nothing when this person has no wake of Files (answers false); a lease that ended is forgotten (false). Never wakes.</summary>
[NoTool("keeping a woken machine awake follows the person's own wake (decision 71)")]
public sealed class RenewNas(NasWakes wakes, INasLink link, INasDoors doors, PlaceAccess access) : Service<None, bool>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<bool>> Run(Call<None> c)
    {
        if (wakes.Of(c.UserId) is not { } note) return false;
        if (!access.Within(c.UserId, "nas-renew", 30)) return FileErrors.Of("rate_limited");
        var open = await link.OpenAsync(c.UserId, NasScopes.Wake, c.Ct);
        if (!open.Ok) return open.Error!;
        var renewed = await doors.RenewAsync(open.Value, note.LeaseId, NasWakes.Minutes, c.Ct);
        if (renewed.Code == NasCodes.LeaseLost) { wakes.End(c.UserId); return false; }
        return renewed.Ok ? true : FileErrors.Of(renewed.Code!);
    }
}
