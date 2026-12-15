namespace Files.Nas;

/// <summary>
/// The stable codes of what the NAS app does not give (each has a kind in <c>FileErrors</c> and a text <c>err.files.&lt;code&gt;</c> in both languages, I18N-02). The message of the NAS app is never passed on; its own codes are mapped here
/// (<see cref="Of"/>): not_confirmed, wake_not_allowed (also outside_care), quiet_hours, paused, too_soon, daily_cap and every <c>nas.*</c> failure of the waker (nas.agent_offline, nas.no_waker, nas.agent_timeout, nas.hub_unreachable).
/// </summary>
public static class NasCodes
{
    /// <summary>The NAS app is not connected to Files (the owner did not connect it on /settings/connect).</summary>
    public const string NotConnected = "nas_not_connected";

    /// <summary>The NAS app cannot be reached now (timeout, network, server error).</summary>
    public const string Unreachable = "nas_unreachable";

    /// <summary>The connection lacks <c>nas.status</c> or <c>nas.wake</c>.</summary>
    public const string NoRight = "nas_no_right";

    public const string Denied = "nas_denied", NotConfirmed = "nas_not_confirmed", WakeNotAllowed = "nas_wake_not_allowed", QuietHours = "nas_quiet_hours", Paused = "nas_paused", TooSoon = "nas_too_soon", DailyCap = "nas_daily_cap",
        AgentOffline = "nas_agent_offline", LeaseLost = "nas_lease_lost", NotPlace = "nas_not_place", NotReady = "nas_not_ready", Failed = "nas_failed";

    /// <summary>All codes, for the test that every one has a kind and a text in both languages.</summary>
    public static readonly string[] All = [NotConnected, Unreachable, NoRight, Denied, NotConfirmed, WakeNotAllowed, QuietHours, Paused, TooSoon, DailyCap, AgentOffline, LeaseLost, NotPlace, NotReady, Failed];

    /// <summary>The Files code of an answer of the NAS app (its HTTP status and its own <c>code</c>).</summary>
    public static string Of(int status, string? code) => (status, code) switch
    {
        (401, _) => Denied,
        (_, "not_confirmed") => NotConfirmed,
        (_, "wake_not_allowed" or "outside_care") => WakeNotAllowed,
        (_, "quiet_hours") => QuietHours,
        (_, "paused") => Paused,
        (_, "too_soon") => TooSoon,
        (_, "daily_cap") => DailyCap,
        (_, "lease_not_found") => LeaseLost,
        (_, { } c) when c.StartsWith("nas.", StringComparison.Ordinal) => AgentOffline,
        (403, _) => Denied,
        (429, _) => TooSoon,
        (>= 500, _) => Unreachable,
        _ => Failed,
    };
}
