using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Files.Explorer;
using Files.Nas;

namespace Files.Tests.Nas;

/// <summary>
/// The client of the NAS app (decision 71) against a fake HttpMessageHandler and a real loopback server: the key travels as bearer, the wake leaves only with the confirmation, no redirect is followed, the key goes only over HTTPS or to this machine, and
/// what the NAS app answers is mapped to a stable Files code whose message is never passed on. Everything is made up (SEC-06): example.com, 192.0.2.x.
/// </summary>
public sealed class NasClientTests
{
    private const string Origin = "https://nas-app.example.com", Key = "made-up-nas-key";

    private static readonly NasAccess Access = new(Origin, Key, "hub-person-1");

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string? Auth, string? Body)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add((request.Method, request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), request.Content is null ? null : await request.Content.ReadAsStringAsync(ct)));
            return answer(request);
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static (NasClient Client, Handler Handler) Make(Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        var handler = new Handler(answer);
        return (new NasClient(new Factory(handler)), handler);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task The_status_is_read_with_the_key_as_bearer_and_its_address_and_time_are_kept()
    {
        var (client, handler) = Make(_ => Json(HttpStatusCode.OK, """{"state":"asleep","since":null,"awakeUntil":null,"typicalWakeSeconds":90,"address":"192.0.2.20","shares":[{"name":"media","ready":false}]}"""));
        var status = await client.StatusAsync(Access, TestContext.Current.CancellationToken);
        Assert.Equal(new NasStatus(NasState.Asleep, "192.0.2.20", 90), status.Value);
        var seen = Assert.Single(handler.Seen);
        Assert.Equal((HttpMethod.Get, Origin + "/api/nas/v1/status", "Bearer " + Key), (seen.Method, seen.Url, seen.Auth));
    }

    [Fact]
    public async Task The_wake_is_not_sent_without_the_confirmation_and_with_it_carries_reason_minutes_confirmed_and_person()
    {
        var (client, handler) = Make(_ => Json(HttpStatusCode.Accepted, """{"leaseId":"lease-7","state":"waking","readyInSeconds":120,"until":"2026-12-15T10:30:00+00:00"}"""));
        var refused = await client.LeaseAsync(Access, "Ordner Medien öffnen", 30, confirmed: false, TestContext.Current.CancellationToken);
        Assert.Equal(NasCodes.NotConfirmed, refused.Code);
        Assert.Empty(handler.Seen);
        var lease = await client.LeaseAsync(Access, "Ordner Medien öffnen", 30, confirmed: true, TestContext.Current.CancellationToken);
        Assert.Equal(new NasLease("lease-7", NasState.Waking, 120), lease.Value);
        var seen = Assert.Single(handler.Seen);
        Assert.Equal((HttpMethod.Post, Origin + "/api/nas/v1/leases"), (seen.Method, seen.Url));
        var body = JsonNode.Parse(seen.Body!)!;
        Assert.Equal(("Ordner Medien öffnen", 30, true, "hub-person-1"), (body["reason"]!.GetValue<string>(), body["minutes"]!.GetValue<int>(), body["confirmed"]!.GetValue<bool>(), body["person"]!.GetValue<string>()));
    }

    [Fact]
    public async Task A_renewal_goes_to_the_lease_and_a_lease_id_that_could_change_the_address_is_never_sent()
    {
        var (client, handler) = Make(_ => Json(HttpStatusCode.OK, """{"leaseId":"lease-7","until":"2026-12-15T11:00:00+00:00"}"""));
        Assert.True((await client.RenewAsync(Access, "lease-7", 30, TestContext.Current.CancellationToken)).Ok);
        Assert.Equal(Origin + "/api/nas/v1/leases/lease-7/renew", handler.Seen[0].Url);
        var bad = await client.RenewAsync(Access, "../status?x", 30, TestContext.Current.CancellationToken);
        Assert.Equal(NasCodes.LeaseLost, bad.Code);
        Assert.Single(handler.Seen);
    }

    [Theory]
    [InlineData("http://nas-app.example.com")]
    [InlineData("ftp://nas-app.example.com")]
    [InlineData("not an address")]
    public async Task The_key_never_goes_over_plain_http_to_another_machine(string baseUrl)
    {
        var (client, handler) = Make(_ => Json(HttpStatusCode.OK, "{}"));
        var result = await client.StatusAsync(new NasAccess(baseUrl, Key, null), TestContext.Current.CancellationToken);
        Assert.Equal(NasCodes.Failed, result.Code);
        Assert.Empty(handler.Seen);
    }

    [Fact]
    public async Task Plain_http_is_allowed_to_this_machine_only()
    {
        var (client, handler) = Make(_ => Json(HttpStatusCode.OK, """{"state":"awake","typicalWakeSeconds":60,"address":"192.0.2.20"}"""));
        Assert.True((await client.StatusAsync(new NasAccess("http://127.0.0.1:5000", Key, null), TestContext.Current.CancellationToken)).Ok);
        Assert.Single(handler.Seen);
    }

    [Fact]
    public async Task A_redirect_answer_is_a_failure_and_never_followed()
    {
        var (client, handler) = Make(_ => { var r = new HttpResponseMessage(HttpStatusCode.Found); r.Headers.Location = new Uri("https://other.example.com/steal"); return r; });
        var result = await client.StatusAsync(Access, TestContext.Current.CancellationToken);
        Assert.Equal(NasCodes.Failed, result.Code);
        Assert.Single(handler.Seen);
    }

    [Fact]
    public async Task The_handler_of_the_named_client_follows_no_redirect_so_the_key_stays_with_the_connection()
    {
        // a real loopback server: the first address redirects to the second, which must never be asked
        var (first, second) = (Port(), Port());
        using var one = new HttpListener(); using var two = new HttpListener();
        one.Prefixes.Add($"http://127.0.0.1:{first}/"); two.Prefixes.Add($"http://127.0.0.1:{second}/");
        one.Start(); two.Start();
        var hits = 0;
        _ = Task.Run(async () => { var c = await one.GetContextAsync(); c.Response.StatusCode = 302; c.Response.RedirectLocation = $"http://127.0.0.1:{second}/api/nas/v1/status"; c.Response.Close(); });
        _ = Task.Run(async () => { var c = await two.GetContextAsync(); Interlocked.Increment(ref hits); c.Response.Close(); });
        var client = new NasClient(new Factory(NasClient.CreateHandler()));
        var result = await client.StatusAsync(new NasAccess($"http://127.0.0.1:{first}", Key, null), TestContext.Current.CancellationToken);
        Assert.Equal(NasCodes.Failed, result.Code);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(0, hits);
    }

    private static int Port()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    [Theory]
    [InlineData(403, "not_confirmed", NasCodes.NotConfirmed)]
    [InlineData(403, "wake_not_allowed", NasCodes.WakeNotAllowed)]
    [InlineData(403, "outside_care", NasCodes.WakeNotAllowed)]
    [InlineData(403, "quiet_hours", NasCodes.QuietHours)]
    [InlineData(409, "paused", NasCodes.Paused)]
    [InlineData(429, "too_soon", NasCodes.TooSoon)]
    [InlineData(429, "daily_cap", NasCodes.DailyCap)]
    [InlineData(503, "nas.agent_offline", NasCodes.AgentOffline)]
    [InlineData(503, "nas.no_waker", NasCodes.AgentOffline)]
    [InlineData(503, "nas.agent_timeout", NasCodes.AgentOffline)]
    [InlineData(404, "lease_not_found", NasCodes.LeaseLost)]
    [InlineData(401, null, NasCodes.Denied)]
    [InlineData(403, null, NasCodes.Denied)]
    [InlineData(500, null, NasCodes.Unreachable)]
    [InlineData(400, "something_new", NasCodes.Failed)]
    public async Task The_codes_of_the_NAS_app_become_codes_of_Files_and_its_message_is_never_passed_on(int status, string? code, string expected)
    {
        var body = code is null ? """{"message":"free text of the NAS app with /secret/path"}""" : "{\"code\":\"" + code + "\",\"message\":\"free text of the NAS app with /secret/path\",\"retryAfter\":1800}";
        var (client, _) = Make(_ => Json((HttpStatusCode)status, body));
        var lease = await client.LeaseAsync(Access, "Ordner X öffnen", 30, confirmed: true, TestContext.Current.CancellationToken);
        Assert.Equal(expected, lease.Code);
        Assert.DoesNotContain("secret", FileErrors.Of(lease.Code!).Message);
        Assert.Equal(expected, NasCodes.Of(status, code));
    }

    [Fact]
    public async Task A_network_failure_and_a_too_long_or_broken_answer_are_codes_not_exceptions()
    {
        var (down, _) = Make(_ => throw new HttpRequestException("connection refused"));
        Assert.Equal(NasCodes.Unreachable, (await down.StatusAsync(Access, TestContext.Current.CancellationToken)).Code);
        var (long1, _) = Make(_ => Json(HttpStatusCode.OK, "{\"state\":\"awake\",\"pad\":\"" + new string('x', NasClient.MaxAnswer) + "\"}"));
        Assert.Equal(NasCodes.Failed, (await long1.StatusAsync(Access, TestContext.Current.CancellationToken)).Code);
        var (junk, _) = Make(_ => Json(HttpStatusCode.OK, "<html>"));
        Assert.Equal(NasCodes.Failed, (await junk.StatusAsync(Access, TestContext.Current.CancellationToken)).Code);
        var (odd, _) = Make(_ => Json(HttpStatusCode.OK, """{"state":"exploding"}"""));
        Assert.Equal(NasCodes.Failed, (await odd.StatusAsync(Access, TestContext.Current.CancellationToken)).Code);
    }

    [Fact]
    public void Every_code_has_a_kind_and_a_text_in_both_languages_and_the_access_hides_the_key()
    {
        var texts = new[] { "de", "en" }.ToDictionary(l => l, l => File.ReadAllText(Path.Combine(Root(), "src", "Files", "Texts", l + ".txt")));
        foreach (var code in NasCodes.All)
        {
            Assert.True(FileErrors.Known(code), code);
            foreach (var (lang, text) in texts) Assert.Contains("\nerr.files." + code + " = ", text);
        }
        Assert.DoesNotContain(Key, Access.ToString());
    }

    private static string Root()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Files.slnx"))) dir = Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("no solution folder");
    }
}
