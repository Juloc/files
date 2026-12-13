using System.Text.Json.Nodes;
using Base.Core;
using Files.Explorer;
using Files.Julos;

namespace Files.Tests.Connections;

/// <summary>JulOS in memory (the doors and the link in one): a hosts list, a vault per person and key with versions as VAULT.md says, and switches for "not connected", "no right" and "fails with this status". Made up (SEC-06).</summary>
internal sealed class FakeJulos : IJulosDoors, IJulosLink
{
    public Dictionary<(string Sub, string Key), (long Version, JsonNode Value)> Vault { get; } = [];

    public List<HostRow> Hosts { get; } = [];

    private readonly Dictionary<string, List<HostRow>> _perPerson = [];

    /// <summary>The hosts of ONE person (as JulOS lists per person); a person without a list of their own gets <see cref="Hosts"/>.</summary>
    public List<HostRow> HostsOf(Guid person)
    {
        var sub = SubOf(person);
        if (!_perPerson.TryGetValue(sub, out var list)) _perPerson[sub] = list = [];
        return list;
    }

    /// <summary>The persons for whom JulOS is not connected (no sub, or no connection).</summary>
    public HashSet<Guid> NotConnected { get; } = [];

    /// <summary>The scopes the connection holds; remove one to test a missing right.</summary>
    public HashSet<string> Scopes { get; } = [JulosScopes.Hosts, JulosScopes.Vault];

    /// <summary>When set, every vault call of this kind fails with this failure ("get", "put", "delete", "hosts").</summary>
    public Dictionary<string, DoorFailure> Fail { get; } = [];

    public List<string> Calls { get; } = [];

    public static string SubOf(Guid person) => "sub-" + person.ToString("N");

    public ValueTask<Result<JulosAccess>> OpenAsync(Guid userId, string scope, CancellationToken ct)
    {
        if (NotConnected.Contains(userId)) return ValueTask.FromResult<Result<JulosAccess>>(FileErrors.Of(JulosCodes.NotConnected));
        if (!Scopes.Contains(scope)) return ValueTask.FromResult<Result<JulosAccess>>(FileErrors.Of(JulosCodes.NoRight));
        return ValueTask.FromResult<Result<JulosAccess>>(new JulosAccess("https://julos.example.com", "made-up-hub-key", SubOf(userId), [.. Scopes]));
    }

    public Task<DoorResult<IReadOnlyList<HostRow>>> ListHostsAsync(JulosAccess access, CancellationToken ct)
    {
        Calls.Add("hosts");
        return Task.FromResult(Fail.TryGetValue("hosts", out var f) ? DoorResult<IReadOnlyList<HostRow>>.Fail(f) : new DoorResult<IReadOnlyList<HostRow>>(_perPerson.TryGetValue(access.Sub, out var own) ? own : Hosts));
    }

    public Task<DoorResult<VaultDocument>> GetEntryAsync(JulosAccess access, string key, CancellationToken ct)
    {
        Calls.Add("get " + key);
        if (Fail.TryGetValue("get", out var f)) return Task.FromResult(DoorResult<VaultDocument>.Fail(f));
        return Task.FromResult(Vault.TryGetValue((access.Sub, key), out var e) ? new DoorResult<VaultDocument>(new VaultDocument(key, e.Version, e.Value.DeepClone())) : DoorResult<VaultDocument>.Fail(DoorFailure.NotFound, "not_found"));
    }

    public Task<DoorResult<long>> PutEntryAsync(JulosAccess access, string key, JsonNode value, long version, CancellationToken ct)
    {
        Calls.Add("put " + key + " @" + version);
        if (Fail.TryGetValue("put", out var f)) return Task.FromResult(DoorResult<long>.Fail(f));
        var have = Vault.TryGetValue((access.Sub, key), out var e) ? e.Version : 0;
        if (have != version) return Task.FromResult(DoorResult<long>.Fail(DoorFailure.Conflict, "conflict", have));
        Vault[(access.Sub, key)] = (have + 1, value.DeepClone());
        return Task.FromResult(new DoorResult<long>(have + 1));
    }

    public Task<DoorResult<bool>> DeleteEntryAsync(JulosAccess access, string key, long version, CancellationToken ct)
    {
        Calls.Add("delete " + key + " @" + version);
        if (Fail.TryGetValue("delete", out var f)) return Task.FromResult(DoorResult<bool>.Fail(f));
        if (!Vault.TryGetValue((access.Sub, key), out var e)) return Task.FromResult(DoorResult<bool>.Fail(DoorFailure.NotFound, "not_found"));
        if (e.Version != version) return Task.FromResult(DoorResult<bool>.Fail(DoorFailure.Conflict, "conflict", e.Version));
        Vault.Remove((access.Sub, key));
        return Task.FromResult(new DoorResult<bool>(true));
    }
}
