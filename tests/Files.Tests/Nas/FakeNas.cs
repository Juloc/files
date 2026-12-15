using Base.Core;
using Files.Explorer;
using Files.Nas;

namespace Files.Tests.Nas;

/// <summary>The NAS app in memory (the doors and the link in one): a status, the leases it was asked for, and switches for "not connected" and "refuses with this code". Made up (SEC-06): example.com, 192.0.2.x.</summary>
internal sealed class FakeNas : INasDoors, INasLink
{
    public const string Address = "192.0.2.20";

    public bool Connected { get; set; } = true;

    public NasState State { get; set; } = NasState.Asleep;

    public string? StatusAddress { get; set; } = Address;

    public int Typical { get; set; } = 120;

    /// <summary>When set, a lease or a renewal fails with this code.</summary>
    public string? Refuse { get; set; }

    public List<string> Calls { get; } = [];

    public List<(string Reason, int Minutes, bool Confirmed, string? Person)> Leases { get; } = [];

    public int LeaseCalls => Calls.Count(c => c == "lease");

    public static string PersonOf(Guid user) => "hub-" + user.ToString("N");

    public ValueTask<Result<NasAccess>> OpenAsync(Guid? userId, string scope, CancellationToken ct)
    {
        Calls.Add("open " + scope);
        if (!Connected) return ValueTask.FromResult<Result<NasAccess>>(FileErrors.Of(NasCodes.NotConnected));
        return ValueTask.FromResult<Result<NasAccess>>(new NasAccess("https://nas-app.example.com", "made-up-nas-key", userId is { } u ? PersonOf(u) : null));
    }

    public Task<NasResult<NasStatus>> StatusAsync(NasAccess access, CancellationToken ct)
    {
        Calls.Add("status");
        return Task.FromResult<NasResult<NasStatus>>(new NasStatus(State, StatusAddress, Typical));
    }

    public Task<NasResult<NasLease>> LeaseAsync(NasAccess access, string reason, int minutes, bool confirmed, CancellationToken ct)
    {
        Calls.Add("lease");
        Leases.Add((reason, minutes, confirmed, access.Person));
        if (Refuse is { } code) return Task.FromResult(NasResult<NasLease>.Fail(code));
        return Task.FromResult<NasResult<NasLease>>(new NasLease("lease-1", State == NasState.Awake ? NasState.Awake : NasState.Waking, Typical));
    }

    public Task<NasResult<bool>> RenewAsync(NasAccess access, string leaseId, int minutes, CancellationToken ct)
    {
        Calls.Add("renew " + leaseId);
        return Task.FromResult(Refuse is { } code ? NasResult<bool>.Fail(code) : true);
    }
}
