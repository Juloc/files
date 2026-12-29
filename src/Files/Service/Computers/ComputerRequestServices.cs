using Base.Accounts;
using Base.Core;
using Base.Service;
using Files.Dav;

namespace Files.Computers;

// Connecting a computer with one tap (docs/DRIVE.md), after RFC 8628: the computer starts a request, a signed-in person allows it, the computer fetches its key once.

/// <param name="Name">What the computer calls itself, as it was sent.</param>
/// <param name="Address">Where it asks from, null when that is not known to be its own address (<see cref="ComputerRequestRules.OwnAddress"/>).</param>
public sealed record ComputerStart(string? Name, string? Address);

/// <param name="Device">The secret of the computer, told this once.</param>
public sealed record ComputerStarted(string Device, string Code, string Number);

/// <summary>
/// A computer asks to be connected. Open to everybody, so it does nothing but keep the request for <see cref="ComputerRequestRules.Life"/>, within two limits, and tells nobody: a stranger must not be able to disturb a person with it.
/// </summary>
public sealed class StartComputerRequest(TimeProvider clock) : Service<ComputerStart, ComputerStarted>
{
    public const string Full = "files.computers_full";

    public override ServiceInfo Info => ServiceInfo.Public(Op.Write);

    protected override async ValueTask<Result<ComputerStarted>> Run(Call<ComputerStart> c)
    {
        var now = clock.GetUtcNow();
        var (mine, open) = await ComputerRequestStore.CountAsync(c.Tx, c.Client.Address, now, now - ComputerRequestRules.Life, now - ComputerRequestRules.Keep, c.Ct);
        if (mine >= ComputerRequestRules.PerAddress) return Error.TooMany((int)ComputerRequestRules.Life.TotalSeconds);
        if (open >= ComputerRequestRules.OpenAtMost) return new Error(ErrorKind.Unavailable, Full, "Too many computers are waiting. Try again later.");
        var made = new ComputerStarted(ComputerRequestRules.NewDevice(), ComputerRequestRules.NewCode(), ComputerRequestRules.NewNumber());
        await ComputerRequestStore.AddAsync(c.Tx, Ids.New(), ComputerRequestRules.Hash(made.Device), ComputerRequestRules.Hash(made.Code), made.Number, ComputerRequestRules.CleanName(c.In.Name), c.Client.Address, c.In.Address, now, now + ComputerRequestRules.Life, c.Ct);
        return made;
    }
}

/// <param name="Made">With <see cref="ComputerAnswer.Key"/> only: the key, told this once.</param>
public sealed record ComputerAsked(ComputerAnswer Answer, AccessTokenCreated? Made = null, Guid? Person = null);

/// <summary>
/// The computer asks how far its request is, with the secret only it has. An allowed request gives the key exactly once: the key is made here, in the same transaction that uses the request up, and the row is held meanwhile, so of two questions at once one gets it.
/// It is the key <see cref="CreateOwnKey"/> would make for that person (the same scope, days, limit, check of the person's right and line in the history); the press that step needs was made on the card (<see cref="AllowComputerRequest"/>).
/// The person must still be who they were: the session that allowed is asked again here, so a sign-out, a new password or a block in between ends the permission. A secret that finds nothing is answered like a request that has ended, and counted per address.
/// </summary>
public sealed class AskComputerRequest(AccessTokenStore tokens, ISessionGate gate, Permissions permissions, AuditStore audit, LoginLimiter limiter, TimeProvider clock) : Service<string, ComputerAsked>
{
    public override ServiceInfo Info => ServiceInfo.Public(Op.Write);

    protected override async ValueTask<Result<ComputerAsked>> Run(Call<string> c)
    {
        var limit = "ip:files-computer:" + c.Client.Address;
        if (limiter.WaitSeconds(limit) is > 0 and var wait) return Error.TooMany(wait);
        var now = clock.GetUtcNow();
        if (await ComputerRequestStore.HoldByDeviceAsync(c.Tx, ComputerRequestRules.Hash(c.In), c.Ct) is not { } request)
        {
            limiter.Fail(limit);
            return new ComputerAsked(ComputerAnswer.Expired);
        }
        var answer = ComputerRequestRules.Answer(request.State, now, request.Ends, request.Asked);
        if (answer is ComputerAnswer.Waiting or ComputerAnswer.Slower) await ComputerRequestStore.AskedAsync(c.Tx, request.Id, now, c.Ct);
        if (answer != ComputerAnswer.Key) return new ComputerAsked(answer);

        if (await MakeKeyAsync(c, request, now) is not { } made)
        {
            await ComputerRequestStore.DenyAsync(c.Tx, request.Id, c.Ct);
            return new ComputerAsked(ComputerAnswer.Denied);
        }
        if (await ComputerRequestStore.UseAsync(c.Tx, request.Id, c.Ct) != 1) throw new InvalidOperationException("A request was held and is no longer allowed.");          // rolls the key back
        return new ComputerAsked(ComputerAnswer.Key, made, request.Person);
    }

    /// <summary>The key for the person who allowed, or null when that person may not have it any more.</summary>
    private async Task<AccessTokenCreated?> MakeKeyAsync(Call<string> c, ComputerRequest request, DateTimeOffset now)
    {
        if (request is not { Person: { } person, Session: { } session }) return null;
        var found = await c.Tx.QueryAsync("select name, coalesce(roles[1], '') from users where id = $1", static r => (Name: r.GetString(0), Role: r.GetString(1)), c.Ct, person);
        if (found.Count != 1) return null;
        var (name, role) = found[0];
        // the check every write of that session gets (AUTH-12), at this moment
        var caller = new Caller(person, role, name, Caller.DefaultLanguage, Caller.DefaultTheme, null, session, "", ViaHub: false);
        if (!await gate.HoldsAsync(c.Tx, caller, c.Ct) || !permissions.Has(role, DavPaths.Key.Permission)) return null;
        if (await tokens.LockOwnAsync(c.Tx, person, DavPaths.Scope, c.Ct) >= AccessTokenStore.OwnLimit) return null;
        var made = await tokens.CreateAsync(c.Tx, person, person, request.Name, AccessTokenStore.MaxDays, readOnly: false, now, c.Ct, DavPaths.Scope);
        if (made is not null) await audit.AddAsync(c.Tx, name, "token.create", c.Client.Address, $"{made.Name} ({DavPaths.Scope}, {AccessTokenStore.MaxDays} days)", c.Ct);
        return made;
    }
}

/// <summary>Which request a card is about: by the code of its link, or, on the person's own page, by its id (then only one of their own network, or one they allowed).</summary>
/// <param name="Address">Where the person is, as <see cref="ComputerRequestRules.OwnAddress"/> gives it.</param>
public sealed record ComputerRequestHandle(string? Code, Guid? Id, string? Address);

/// <summary>How far a request is for the person who looks at it. <see cref="Allowed"/> and <see cref="Connected"/> only for the one who allowed it.</summary>
public enum ComputerCardState { Waiting, Allowed, Connected }

/// <summary>What a card shows.</summary>
public sealed record ComputerCardView(Guid Id, string Name, string Number, string? Address, CameFrom From, ComputerCardState State)
{
    internal static ComputerCardView Of(ComputerRequest r, string? yours, ComputerCardState state) => new(r.Id, r.Name, r.Number, r.Address, ComputerRequestRules.From(r.Address, yours), state);
}

/// <summary>What the services of the card share: finding the request, with wrong codes counted per person.</summary>
internal static class ComputerCards
{
    public static readonly Error Gone = Error.NotFound("files.computers_gone", "This request is not there (any more).");

    public static async Task<(ComputerRequest? Request, Error? Problem)> FindAsync(Base.Data.ISqlRead sql, ComputerRequestHandle handle, Guid person, LoginLimiter limiter, bool hold, CancellationToken ct)
    {
        if (handle.Code is null)
        {
            if (handle.Id is not { } id || await ComputerRequestStore.FindAsync(sql, null, id, hold, ct) is not { } near) return (null, Gone);
            return near.Person == person || ComputerRequestRules.From(near.Address, handle.Address) == CameFrom.YourNetwork ? (near, null) : (null, Gone);
        }
        var limit = "ip:files-computer-code:" + person.ToString("N");
        if (limiter.WaitSeconds(limit) is > 0 and var wait) return (null, Error.TooMany(wait));
        if (ComputerRequestRules.IsCode(handle.Code) && await ComputerRequestStore.FindAsync(sql, ComputerRequestRules.Hash(handle.Code), null, hold, ct) is { } request) return (request, null);
        limiter.Fail(limit);
        return (null, Gone);
    }

    /// <summary>What the person may see of it; null for one that ended, was refused, or was allowed by somebody else.</summary>
    public static ComputerCardState? StateFor(ComputerRequest request, Guid person, DateTimeOffset now) => request.State switch
    {
        ComputerRequestState.Used when request.Person == person => ComputerCardState.Connected,
        ComputerRequestState.Allowed when request.Person == person && now < request.Ends => ComputerCardState.Allowed,
        ComputerRequestState.Waiting when now < request.Ends => ComputerCardState.Waiting,
        _ => null,
    };
}

/// <summary>The card of one request. Changes nothing.</summary>
[NoTool("connecting a computer is a step the person takes in their own browser")]
public sealed class ReadComputerRequest(LoginLimiter limiter, TimeProvider clock) : Service<ComputerRequestHandle, ComputerCardView>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<ComputerCardView>> Run(Call<ComputerRequestHandle> c)
    {
        var (request, problem) = await ComputerCards.FindAsync(c.Sql, c.In, c.UserId, limiter, hold: false, c.Ct);
        if (request is null) return problem!;
        return ComputerCards.StateFor(request, c.UserId, clock.GetUtcNow()) is { } state ? ComputerCardView.Of(request, c.In.Address, state) : ComputerCards.Gone;
    }
}

/// <summary>The cards of <see cref="ListComputerRequests"/>.</summary>
public sealed record ComputerCardList(IReadOnlyList<ComputerCardView> Cards);

/// <summary>The requests that wait right now and come from the person's own network (the input is where the person is), newest first, at most <see cref="Most"/>.</summary>
[NoTool("connecting a computer is a step the person takes in their own browser")]
public sealed class ListComputerRequests(TimeProvider clock) : Service<string, ComputerCardList>
{
    public const int Most = 3;

    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<ComputerCardList>> Run(Call<string> c)
    {
        var waiting = await ComputerRequestStore.WaitingAsync(c.Sql, clock.GetUtcNow(), c.Ct);
        return new ComputerCardList([.. waiting.Where(r => ComputerRequestRules.From(r.Address, c.In) == CameFrom.YourNetwork).Take(Most).Select(r => ComputerCardView.Of(r, c.In, ComputerCardState.Waiting))]);
    }
}

/// <summary>
/// The person allows a computer to be connected with THEIR files. The same step-up as making a key by hand (<see cref="CreateOwnKey"/>, AUTH-15): only the press of the card's button in their own browser session. No key is made here: the request only names
/// the person and the session, and <see cref="AskComputerRequest"/> makes the key when the computer fetches it.
/// </summary>
[NoTool("an AI never lets a computer in")]
public sealed class AllowComputerRequest(AccessTokenStore tokens, Permissions permissions, LoginLimiter limiter, TimeProvider clock) : Service<ComputerRequestHandle, None>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { StepUp = CreateOwnKey.Purpose };

    protected override async ValueTask<Result<None>> Run(Call<ComputerRequestHandle> c)
    {
        if (!permissions.Has(c.Caller.Role, DavPaths.Key.Permission)) return Error.Forbidden();
        var (request, problem) = await ComputerCards.FindAsync(c.Tx, c.In, c.UserId, limiter, hold: true, c.Ct);
        if (request is null) return problem!;
        if (ComputerCards.StateFor(request, c.UserId, clock.GetUtcNow()) is not { } state) return ComputerCards.Gone;
        if (state != ComputerCardState.Waiting) return new None();          // the second press of the same person
        if (await tokens.LockOwnAsync(c.Tx, c.UserId, DavPaths.Scope, c.Ct) >= AccessTokenStore.OwnLimit) return Error.Conflict("key.too_many", "There are too many keys of this kind. Take one back first.");
        await ComputerRequestStore.AllowAsync(c.Tx, request.Id, c.UserId, c.Caller.SessionId, c.Ct);
        return new None();
    }
}

/// <summary>The person refuses a request: the computer hears it at its next question.</summary>
[NoTool("connecting a computer is a step the person takes in their own browser")]
public sealed class DenyComputerRequest(LoginLimiter limiter, TimeProvider clock) : Service<ComputerRequestHandle, None>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override async ValueTask<Result<None>> Run(Call<ComputerRequestHandle> c)
    {
        var (request, problem) = await ComputerCards.FindAsync(c.Tx, c.In, c.UserId, limiter, hold: true, c.Ct);
        if (request is null) return problem!;
        if (ComputerCards.StateFor(request, c.UserId, clock.GetUtcNow()) != ComputerCardState.Waiting) return ComputerCards.Gone;
        await ComputerRequestStore.DenyAsync(c.Tx, request.Id, c.Ct);
        return new None();
    }
}
