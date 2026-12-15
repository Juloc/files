using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Files.Julos;

/// <summary>
/// The client of the doors of JulOS (VAULT.md, HOSTS-DOOR.md). Every call carries <c>Authorization: Bearer &lt;connect key&gt;</c> and <c>X-JulOS-Person: &lt;sub&gt;</c>; the key and the values of the vault never go to a log or an error text.
/// A call has a time limit and an answer is read only up to a limit (a server that sends more is an error, not memory). What JulOS answers is mapped to a <see cref="DoorFailure"/>; nothing is thrown for it. The message JulOS sends is never passed on.
/// Modelled on the client of the Remote app (read only); JulOS answers 401 for a wrong key, 404 <c>unknown_person</c> for an unknown or blocked person.
/// </summary>
public sealed partial class JulosClient(IHttpClientFactory factory) : IJulosDoors
{
    public const string ClientName = "julos";

    /// <summary>A vault value is at most 64 KiB; the list of machines has its own limit.</summary>
    public const int MaxValueBytes = 64 * 1024, MaxVaultAnswer = MaxValueBytes + 4096, MaxListAnswer = 256 * 1024;

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [GeneratedRegex(@"^[a-z0-9][a-z0-9._-]{0,99}$")]
    private static partial Regex KeyPattern();

    public static bool KeyOk(string key) => KeyPattern().IsMatch(key);

    private static string Path(string key) => "/api/vault/v1/entries/" + key;

    public async Task<DoorResult<IReadOnlyList<HostRow>>> ListHostsAsync(JulosAccess access, CancellationToken ct)
    {
        var (failure, node) = await SendAsync(access, HttpMethod.Get, "/api/hosts/v1", null, null, MaxListAnswer, ct);
        if (failure is { } f) return DoorResult<IReadOnlyList<HostRow>>.Fail(f.Failure, f.Code, f.Version);
        if (node?["hosts"] is not JsonArray array) return DoorResult<IReadOnlyList<HostRow>>.Fail(DoorFailure.BadExchange, "bad_answer");
        var list = new List<HostRow>();
        foreach (var h in array)
        {
            if (h is null || !Guid.TryParse(Text(h["id"]), out var id)) continue;
            list.Add(new HostRow(id, Text(h["name"]) ?? "", Text(h["hostname"]), Text(h["os"]), h["agent"] is JsonObject a && a["online"] is JsonValue on && on.TryGetValue<bool>(out var online) && online));
        }
        return list;
    }

    public async Task<DoorResult<VaultDocument>> GetEntryAsync(JulosAccess access, string key, CancellationToken ct)
    {
        if (!KeyOk(key)) return DoorResult<VaultDocument>.Fail(DoorFailure.BadExchange, "bad_key");
        var (failure, node) = await SendAsync(access, HttpMethod.Get, Path(key), null, null, MaxVaultAnswer, ct);
        if (failure is { } f) return DoorResult<VaultDocument>.Fail(f.Failure, f.Code, f.Version);
        if (node is null || Long(node["version"]) is not { } version) return DoorResult<VaultDocument>.Fail(DoorFailure.BadExchange, "bad_answer");
        return new VaultDocument(key, version, node["value"]?.DeepClone());
    }

    public async Task<DoorResult<long>> PutEntryAsync(JulosAccess access, string key, JsonNode value, long version, CancellationToken ct)
    {
        if (!KeyOk(key) || version < 0) return DoorResult<long>.Fail(DoorFailure.BadExchange, "bad_key");
        var body = value.ToJsonString();
        if (Encoding.UTF8.GetByteCount(body) > MaxValueBytes) return DoorResult<long>.Fail(DoorFailure.TooLarge, "too_large");
        var (failure, node) = await SendAsync(access, HttpMethod.Put, Path(key), body, version, MaxListAnswer, ct);
        if (failure is { } f) return DoorResult<long>.Fail(f.Failure, f.Code, f.Version);
        return Long(node?["version"]) is { } v ? v : DoorResult<long>.Fail(DoorFailure.BadExchange, "bad_answer");
    }

    public async Task<DoorResult<bool>> DeleteEntryAsync(JulosAccess access, string key, long version, CancellationToken ct)
    {
        if (!KeyOk(key) || version < 0) return DoorResult<bool>.Fail(DoorFailure.BadExchange, "bad_key");
        var (failure, _) = await SendAsync(access, HttpMethod.Delete, Path(key), null, version, MaxListAnswer, ct);
        return failure is { } f ? DoorResult<bool>.Fail(f.Failure, f.Code, f.Version) : true;
    }

    internal readonly record struct Failed(DoorFailure Failure, string? Code, long? Version);

    /// <summary>One call: the failure (null when it worked) and the answer's JSON. Never throws for the network, a status or a body; a cancellation of the caller is rethrown.</summary>
    private async Task<(Failed? Failure, JsonNode? Body)> SendAsync(JulosAccess access, HttpMethod method, string path, string? json, long? ifMatch, int maxBytes, CancellationToken ct)
    {
        if (!Uri.TryCreate(access.BaseUrl.TrimEnd('/') + path, UriKind.Absolute, out var uri) || !TransportOk(uri) || !HeaderValueOk(access.Key) || !HeaderValueOk(access.Sub))
            return (new Failed(DoorFailure.BadExchange, "bad_request", null), null);
        using var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access.Key);
        request.Headers.TryAddWithoutValidation("X-JulOS-Person", access.Sub);
        if (ifMatch is { } version) request.Headers.TryAddWithoutValidation("If-Match", version.ToString(CultureInfo.InvariantCulture));
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        try
        {
            using var response = await factory.CreateClient(ClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            var text = await ReadBoundedAsync(response.Content, maxBytes, limit.Token);
            if (text is null) return (new Failed(DoorFailure.BadExchange, "too_long_answer", null), null);
            JsonNode? node = null;
            if (text.Length > 0)
            {
                try { node = JsonNode.Parse(text); }
                catch (JsonException) { if (response.IsSuccessStatusCode) return (new Failed(DoorFailure.BadExchange, "bad_answer", null), null); }
            }
            return response.IsSuccessStatusCode ? (null, node) : (Map(response.StatusCode, node), null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (new Failed(DoorFailure.Unavailable, "timeout", null), null); }
        catch (Exception e) when (e is HttpRequestException or IOException) { return (new Failed(DoorFailure.Unavailable, "unreachable", null), null); }
    }

    /// <summary>The body as text, or null when it is longer than <paramref name="max"/> bytes (read piece by piece, so a long or endless answer is never held).</summary>
    internal static async Task<string?> ReadBoundedAsync(HttpContent content, int max, CancellationToken ct)
    {
        if (content.Headers.ContentLength is > 0 and var declared && declared > max) return null;
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        int n;
        while ((n = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (memory.Length + n > max) return null;
            memory.Write(buffer, 0, n);
        }
        return Encoding.UTF8.GetString(memory.GetBuffer(), 0, (int)memory.Length);
    }

    /// <summary>What a status and a code of JulOS mean here. The message JulOS sends is never passed on.</summary>
    internal static Failed Map(HttpStatusCode status, JsonNode? body)
    {
        var error = body?["error"];
        var code = Text(error?["code"]);
        long? current = Long(body?["version"]) ?? Long(error?["version"]);
        var failure = ((int)status, code) switch
        {
            (401, _) => DoorFailure.Denied,
            (404, "unknown_person") => DoorFailure.UnknownPerson,
            (404, _) => DoorFailure.NotFound,
            (409, "conflict") => DoorFailure.Conflict,
            (409, "full") => DoorFailure.Full,
            (413, _) => DoorFailure.TooLarge,
            (429, _) => DoorFailure.Busy,
            (>= 500, _) => DoorFailure.Unavailable,
            _ => DoorFailure.BadExchange,
        };
        return new Failed(failure, code is { Length: <= 40 } c && CodeText().IsMatch(c) ? c : null, current);
    }

    [GeneratedRegex(@"^[a-z0-9_.-]+$")]
    private static partial Regex CodeText();

    /// <summary>The key travels in a header, so JulOS is reached over HTTPS; plain HTTP only to this machine (a test stack on localhost).</summary>
    internal static bool TransportOk(Uri uri) => uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback);

    /// <summary>A header value of ours: printable ASCII only, so nothing can add a line to the request.</summary>
    internal static bool HeaderValueOk(string value) => value.Length is > 0 and <= 512 && value.All(c => c is >= ' ' and <= '~');

    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static long? Long(JsonNode? n) => n is JsonValue v && v.TryGetValue<long>(out var l) ? l : null;
}
