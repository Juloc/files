using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Files.Julos;

namespace Files.Nas;

/// <summary>
/// The client of the NAS app's doors for other apps. Every call carries <c>Authorization: Bearer &lt;connect key&gt;</c>; the key never goes to a log or an error text. A call has a time limit, an answer is read only up to a limit, no redirect is
/// followed (<see cref="CreateHandler"/>: the key goes only to the address of the connection), the key travels only over HTTPS or to this machine, and what the NAS app answers is mapped to a stable code (<see cref="NasCodes.Of"/>); its message is never passed on.
/// Modelled on <see cref="JulosClient"/>.
/// </summary>
public sealed partial class NasClient(IHttpClientFactory factory) : INasDoors
{
    public const string ClientName = "nas";

    public const int MaxAnswer = 64 * 1024, MaxMinutes = 120;

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>The handler of the named client: no redirect, a short connect time.</summary>
    public static SocketsHttpHandler CreateHandler() => new() { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5) };

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,80}$")]
    private static partial Regex LeaseIdPattern();

    [GeneratedRegex(@"^[a-z0-9_.-]{1,40}$")]
    private static partial Regex CodePattern();

    public async Task<NasResult<NasStatus>> StatusAsync(NasAccess access, CancellationToken ct)
    {
        var (code, node) = await SendAsync(access, HttpMethod.Get, "/api/nas/v1/status", null, ct);
        if (code is not null) return NasResult<NasStatus>.Fail(code);
        if (node is not JsonObject o || StateOf(Text(o["state"])) is not { } state) return NasResult<NasStatus>.Fail(NasCodes.Failed);
        var address = Text(o["address"]) is { Length: > 0 and <= 200 } a ? a.Trim() : null;
        var typical = o["typicalWakeSeconds"] is JsonValue v && v.TryGetValue<int>(out var t) ? Math.Clamp(t, 1, 3600) : 120;
        return new NasStatus(state, address, typical);
    }

    public async Task<NasResult<NasLease>> LeaseAsync(NasAccess access, string reason, int minutes, bool confirmed, CancellationToken ct)
    {
        // the wake leaves this machine only after a person pressed the button: the caller says so, and without it not a byte goes out
        if (!confirmed) return NasResult<NasLease>.Fail(NasCodes.NotConfirmed);
        var body = new JsonObject { ["reason"] = reason.Length > 200 ? reason[..200] : reason, ["minutes"] = Math.Clamp(minutes, 1, MaxMinutes), ["confirmed"] = true };
        if (access.Person is { Length: > 0 } person) body["person"] = person;
        var (code, node) = await SendAsync(access, HttpMethod.Post, "/api/nas/v1/leases", body.ToJsonString(), ct);
        if (code is not null) return NasResult<NasLease>.Fail(code);
        if (node is not JsonObject o || Text(o["leaseId"]) is not { } id || !LeaseIdPattern().IsMatch(id)) return NasResult<NasLease>.Fail(NasCodes.Failed);
        var ready = o["readyInSeconds"] is JsonValue v && v.TryGetValue<int>(out var r) ? Math.Clamp(r, 0, 86400) : 0;
        return new NasLease(id, StateOf(Text(o["state"])) ?? NasState.Waking, ready);
    }

    public async Task<NasResult<bool>> RenewAsync(NasAccess access, string leaseId, int minutes, CancellationToken ct)
    {
        if (!LeaseIdPattern().IsMatch(leaseId)) return NasResult<bool>.Fail(NasCodes.LeaseLost);
        var (code, _) = await SendAsync(access, HttpMethod.Post, "/api/nas/v1/leases/" + leaseId + "/renew", new JsonObject { ["minutes"] = Math.Clamp(minutes, 1, MaxMinutes) }.ToJsonString(), ct);
        return code is null ? true : NasResult<bool>.Fail(code);
    }

    /// <summary>One call: the Files code of the failure (null when it worked) and the answer's JSON. Never throws for the network, a status or a body; a cancellation of the caller is rethrown.</summary>
    private async Task<(string? Code, JsonNode? Body)> SendAsync(NasAccess access, HttpMethod method, string path, string? json, CancellationToken ct)
    {
        if (!Uri.TryCreate(access.BaseUrl.TrimEnd('/') + path, UriKind.Absolute, out var uri) || !JulosClient.TransportOk(uri) || !JulosClient.HeaderValueOk(access.Key)) return (NasCodes.Failed, null);
        using var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access.Key);
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        try
        {
            using var response = await factory.CreateClient(ClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            var text = await JulosClient.ReadBoundedAsync(response.Content, MaxAnswer, limit.Token);
            if (text is null) return (NasCodes.Failed, null);
            JsonNode? node = null;
            if (text.Length > 0)
            {
                try { node = JsonNode.Parse(text); }
                catch (JsonException) { if (response.IsSuccessStatusCode) return (NasCodes.Failed, null); }
            }
            if (response.IsSuccessStatusCode) return (null, node);
            var theirs = Text(node?["code"]);
            return (NasCodes.Of((int)response.StatusCode, theirs is not null && CodePattern().IsMatch(theirs) ? theirs : null), null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (NasCodes.Unreachable, null); }
        catch (Exception e) when (e is HttpRequestException or IOException) { return (NasCodes.Unreachable, null); }
    }

    internal static NasState? StateOf(string? word) => word switch
    {
        "asleep" => NasState.Asleep, "waking" => NasState.Waking, "awake" => NasState.Awake, "sleeping_soon" => NasState.SleepingSoon, "unknown" => NasState.Unknown, _ => null,
    };

    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
