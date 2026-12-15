namespace Files.Nas;

/// <summary>Where and as whom a call to the NAS app goes: its address, the connect key (a secret: never logged, never shown) and the hub id of the person (for the NAS app's history only; null when the person did not sign in through JulOS).</summary>
public sealed record NasAccess(string BaseUrl, string Key, string? Person)
{
    public override string ToString() => $"NasAccess({BaseUrl})";
}

/// <summary>What the NAS app says the NAS is doing (<c>asleep</c>, <c>waking</c>, <c>awake</c>, <c>sleeping_soon</c>, <c>unknown</c>; any other word is unknown).</summary>
public enum NasState { Unknown, Asleep, Waking, Awake, SleepingSoon }

/// <summary>The answer of <c>GET /api/nas/v1/status</c> that Files uses: the state, the NAS's address (matches a machine of Files), and how long a wake takes about.</summary>
public sealed record NasStatus(NasState State, string? Address, int TypicalWakeSeconds)
{
    /// <summary>The NAS answers now (awake, or about to sleep but up).</summary>
    public bool Up => State is NasState.Awake or NasState.SleepingSoon;
}

/// <summary>The lease the NAS app made (<c>202</c> waking or <c>200</c> awake): its id and the state at that moment.</summary>
public sealed record NasLease(string LeaseId, NasState State, int ReadyInSeconds);

/// <summary>An answer: the value, or the Files code of why there is none (<see cref="NasCodes"/>).</summary>
public readonly record struct NasResult<T>(T? Value, string? Code = null)
{
    public bool Ok => Code is null;

    public static implicit operator NasResult<T>(T value) => new(value);

    public static NasResult<T> Fail(string code) => new(default, code);
}

/// <summary>The doors of the NAS app Files uses ("For other apps" of its DEVELOPMENT.md), behind the connect key. An interface so the logic and its tests never touch a network. A call never throws for what the NAS app answers.</summary>
public interface INasDoors
{
    /// <summary><c>GET /api/nas/v1/status</c>: stored state, costs nothing and never wakes the NAS.</summary>
    Task<NasResult<NasStatus>> StatusAsync(NasAccess access, CancellationToken ct);

    /// <summary>
    /// <c>POST /api/nas/v1/leases</c>: the wake. Sent only with <paramref name="confirmed"/> true, which stands for the press of "NAS aufwecken" by a person; without it nothing goes out and the answer is <see cref="NasCodes.NotConfirmed"/>.
    /// </summary>
    Task<NasResult<NasLease>> LeaseAsync(NasAccess access, string reason, int minutes, bool confirmed, CancellationToken ct);

    /// <summary><c>POST /api/nas/v1/leases/{id}/renew</c>; <see cref="NasCodes.LeaseLost"/> when the lease ended.</summary>
    Task<NasResult<bool>> RenewAsync(NasAccess access, string leaseId, int minutes, CancellationToken ct);
}
