using System.Text.Json.Nodes;

namespace Files.Julos;

/// <summary>
/// Where and as whom a call to JulOS goes: the address of JulOS, the connect key (a secret: never logged, never shown), the <c>sub</c> JulOS knows the person by, and the rights the key holds.
/// A record would print every member; <see cref="ToString"/> names the address only.
/// </summary>
public sealed record JulosAccess(string BaseUrl, string Key, string Sub, IReadOnlyList<string> Scopes)
{
    public bool Has(string scope) => Scopes.Contains(scope, StringComparer.Ordinal);

    public override string ToString() => $"JulosAccess({BaseUrl})";
}

/// <summary>Why a call to JulOS did not give what was asked (what its statuses and codes mean to Files).</summary>
public enum DoorFailure
{
    None,
    /// <summary>401: no or a wrong key, or the key lacks the right.</summary>
    Denied,
    /// <summary>404 <c>unknown_person</c>: the sub is unknown or the person is blocked.</summary>
    UnknownPerson,
    /// <summary>404 <c>not_found</c>: no such entry in the vault.</summary>
    NotFound,
    /// <summary>409 <c>conflict</c>: someone changed the entry; <see cref="DoorResult{T}.CurrentVersion"/> is its version now.</summary>
    Conflict,
    /// <summary>409 <c>full</c>: the room of the app in the vault is used up.</summary>
    Full,
    /// <summary>413: the value is over 64 KiB.</summary>
    TooLarge,
    /// <summary>429: too many requests.</summary>
    Busy,
    /// <summary>A 400 or an answer Files did not expect (a bug on one side), or one that was too long.</summary>
    BadExchange,
    /// <summary>JulOS did not answer in time, could not be reached, or answered with a server error.</summary>
    Unavailable,
}

/// <summary>An answer of a door: the value or the reason. <see cref="Code"/> is the code JulOS sent (for a log line, never shown as it is).</summary>
public readonly record struct DoorResult<T>(T? Value, DoorFailure Failure = DoorFailure.None, string? Code = null, long? CurrentVersion = null)
{
    public bool Ok => Failure == DoorFailure.None;

    public static implicit operator DoorResult<T>(T value) => new(value);

    public static DoorResult<T> Fail(DoorFailure failure, string? code = null, long? version = null) => new(default, failure, code, version);
}

/// <summary>One machine of the person, as the hosts door lists it (no secret, HOSTS-DOOR.md). <see cref="AgentOnline"/> is false for a machine without an agent.</summary>
public sealed record HostRow(Guid Id, string Name, string? Hostname, string? Os, bool AgentOnline);

/// <summary>One entry of the vault with its value (JSON as stored). The value is a secret: <see cref="ToString"/> shows neither it nor the key.</summary>
public sealed record VaultDocument(string Key, long Version, JsonNode? Value)
{
    public override string ToString() => $"VaultDocument(v{Version})";
}

/// <summary>
/// The two doors of JulOS Files uses (HOSTS-DOOR.md, VAULT.md), behind the connect key and the person's sub. An interface so the logic and its tests never touch a network. A call never throws for what JulOS answers: it returns a
/// <see cref="DoorResult{T}"/>. A vault value is never written to a log.
/// </summary>
public interface IJulosDoors
{
    Task<DoorResult<IReadOnlyList<HostRow>>> ListHostsAsync(JulosAccess access, CancellationToken ct);

    Task<DoorResult<VaultDocument>> GetEntryAsync(JulosAccess access, string key, CancellationToken ct);

    /// <summary><paramref name="version"/> 0 creates, N replaces only at version N. Gives the new version.</summary>
    Task<DoorResult<long>> PutEntryAsync(JulosAccess access, string key, JsonNode value, long version, CancellationToken ct);

    /// <summary><paramref name="version"/> is the version read before; the entry goes only at that version.</summary>
    Task<DoorResult<bool>> DeleteEntryAsync(JulosAccess access, string key, long version, CancellationToken ct);
}
