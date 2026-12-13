namespace Files.Julos;

/// <summary>The stable codes of what JulOS does not give (each has a text <c>err.files.&lt;code&gt;</c> and a kind in <c>FileErrors</c>, I18N-02). The message of JulOS is never passed on.</summary>
public static class JulosCodes
{
    /// <summary>The person did not sign in through JulOS, or JulOS is not connected to Files.</summary>
    public const string NotConnected = "julos_not_connected";

    /// <summary>The connection to JulOS lacks the right <c>hosts</c> or <c>vault</c> (the person agreed to less, or the right was taken back).</summary>
    public const string NoRight = "julos_no_right";

    public const string Denied = "julos_denied", UnknownPerson = "julos_unknown_person", Unreachable = "julos_unreachable", Busy = "julos_busy", Failed = "julos_failed";

    public const string VaultMissing = "vault_missing", VaultConflict = "vault_conflict", VaultFull = "vault_full", VaultTooLarge = "vault_too_large";

    /// <summary>All codes, for the test that every one has a kind and a text in both languages.</summary>
    public static readonly string[] All = [NotConnected, NoRight, Denied, UnknownPerson, Unreachable, Busy, Failed, VaultMissing, VaultConflict, VaultFull, VaultTooLarge];

    /// <summary>The code of a failure. A timeout, an unreachable JulOS and a server error are one answer to the person: JulOS cannot be reached now.</summary>
    public static string Of(DoorFailure failure) => failure switch
    {
        DoorFailure.Denied => Denied,
        DoorFailure.UnknownPerson => UnknownPerson,
        DoorFailure.NotFound => VaultMissing,
        DoorFailure.Conflict => VaultConflict,
        DoorFailure.Full => VaultFull,
        DoorFailure.TooLarge => VaultTooLarge,
        DoorFailure.Busy => Busy,
        DoorFailure.Unavailable => Unreachable,
        _ => Failed,
    };
}
