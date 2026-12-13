using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Files.Connections;
using Files.Julos;

namespace Files.Tests.Connections;

/// <summary>
/// The client of the doors of JulOS (decision 64) against a fake HttpMessageHandler: the key and the person's sub travel in the headers, the vault's version in If-Match, what JulOS answers is mapped to a stable code and nothing is thrown,
/// the key goes only over HTTPS or to this machine. Everything is made up (SEC-06): example.com, 192.0.2.x.
/// </summary>
public sealed class JulosClientTests
{
    private const string Origin = "https://julos.example.com", Key = "jos_made-up-key", Sub = "00000000-0000-4000-8000-000000000001";

    private static readonly JulosAccess Access = new(Origin, Key, Sub, [JulosScopes.Hosts, JulosScopes.Vault]);

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string? Auth, string? Person, string? IfMatch, string? Body)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add((request.Method, request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("X-JulOS-Person", out var p) ? p.Single() : null, request.Headers.TryGetValues("If-Match", out var m) ? m.Single() : null,
                request.Content is null ? null : await request.Content.ReadAsStringAsync(ct)));
            return answer(request);
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static (JulosClient Client, Handler Handler) Make(Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        var handler = new Handler(answer);
        return (new JulosClient(new Factory(handler)), handler);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Error(HttpStatusCode status, string code, string? extra = null) => Json(status, "{\"error\":{\"code\":\"" + code + "\",\"message\":\"free text of JulOS\"}" + extra + "}");

    [Fact]
    public async Task Every_call_sends_the_key_as_bearer_and_the_person_header_and_the_hosts_are_read()
    {
        var (client, handler) = Make(_ => Json(HttpStatusCode.OK, """{"hosts":[{"id":"00000000-0000-7000-8000-0000000000b1","name":"Server","hostname":"server.example.com","os":"Debian 13","agent":{"online":true,"version":"0.7.1"}},{"id":"00000000-0000-7000-8000-0000000000b3","name":"Spare","hostname":null,"os":null,"agent":null},{"id":"not-a-guid","name":"x"}]}"""));
        var result = await client.ListHostsAsync(Access, TestContext.Current.CancellationToken);
        Assert.True(result.Ok);
        Assert.Equal(2, result.Value!.Count);
        Assert.True(result.Value[0].AgentOnline);
        Assert.False(result.Value[1].AgentOnline);
        var seen = Assert.Single(handler.Seen);
        Assert.Equal(HttpMethod.Get, seen.Method);
        Assert.Equal(Origin + "/api/hosts/v1", seen.Url);
        Assert.Equal("Bearer " + Key, seen.Auth);
        Assert.Equal(Sub, seen.Person);
    }

    [Fact]
    public async Task The_vault_calls_use_the_entry_address_and_the_version_in_if_match()
    {
        var (client, handler) = Make(r => r.Method == HttpMethod.Delete ? new HttpResponseMessage(HttpStatusCode.NoContent) : r.Method == HttpMethod.Put ? Json(HttpStatusCode.OK, """{"key":"files.conn.x","version":3}""") : Json(HttpStatusCode.OK, """{"key":"files.conn.x","version":2,"updated":"2026-12-13T10:00:00Z","value":{"v":1,"kind":"password","secret":"made-up"}}"""));
        var got = await client.GetEntryAsync(Access, "files.conn.x", TestContext.Current.CancellationToken);
        Assert.Equal(2, got.Value!.Version);
        Assert.Equal("made-up", got.Value.Value!["secret"]!.GetValue<string>());
        var put = await client.PutEntryAsync(Access, "files.conn.x", new JsonObject { ["a"] = 1 }, 2, TestContext.Current.CancellationToken);
        Assert.Equal(3, put.Value);
        Assert.True((await client.DeleteEntryAsync(Access, "files.conn.x", 3, TestContext.Current.CancellationToken)).Ok);
        Assert.All(handler.Seen, s => { Assert.Equal(Origin + "/api/vault/v1/entries/files.conn.x", s.Url); Assert.Equal(Sub, s.Person); Assert.Equal("Bearer " + Key, s.Auth); });
        Assert.Null(handler.Seen[0].IfMatch);
        Assert.Equal("2", handler.Seen[1].IfMatch);
        Assert.Equal("""{"a":1}""", handler.Seen[1].Body);
        Assert.Equal("3", handler.Seen[2].IfMatch);
    }

    [Theory]
    [InlineData(401, null, DoorFailure.Denied, JulosCodes.Denied)]
    [InlineData(404, "unknown_person", DoorFailure.UnknownPerson, JulosCodes.UnknownPerson)]
    [InlineData(404, "not_found", DoorFailure.NotFound, JulosCodes.VaultMissing)]
    [InlineData(409, "conflict", DoorFailure.Conflict, JulosCodes.VaultConflict)]
    [InlineData(409, "full", DoorFailure.Full, JulosCodes.VaultFull)]
    [InlineData(413, "too_large", DoorFailure.TooLarge, JulosCodes.VaultTooLarge)]
    [InlineData(429, null, DoorFailure.Busy, JulosCodes.Busy)]
    [InlineData(500, null, DoorFailure.Unavailable, JulosCodes.Unreachable)]
    [InlineData(503, null, DoorFailure.Unavailable, JulosCodes.Unreachable)]
    [InlineData(400, "bad_key", DoorFailure.BadExchange, JulosCodes.Failed)]
    public async Task A_status_of_JulOS_becomes_a_failure_and_a_stable_code_and_its_message_is_not_passed_on(int status, string? code, DoorFailure expected, string stable)
    {
        var (client, _) = Make(_ => code is null ? new HttpResponseMessage((HttpStatusCode)status) : Error((HttpStatusCode)status, code, status == 409 ? ",\"version\":7" : null));
        var got = await client.GetEntryAsync(Access, "files.conn.x", TestContext.Current.CancellationToken);
        Assert.False(got.Ok);
        Assert.Equal(expected, got.Failure);
        Assert.Equal(stable, JulosCodes.Of(got.Failure));
        Assert.DoesNotContain("free text", got.Code ?? "");
        if (expected == DoorFailure.Conflict) Assert.Equal(7, got.CurrentVersion);
    }

    [Fact]
    public async Task A_timeout_and_an_unreachable_JulOS_are_one_failure_and_nothing_is_thrown_but_a_cancel_of_the_caller()
    {
        var (timeout, _) = Make(_ => throw new TaskCanceledException("made-up timeout"));
        var late = await timeout.ListHostsAsync(Access, TestContext.Current.CancellationToken);
        Assert.Equal(DoorFailure.Unavailable, late.Failure);
        Assert.Equal(JulosCodes.Unreachable, JulosCodes.Of(late.Failure));
        var (down, _) = Make(_ => throw new HttpRequestException("made-up refusal"));
        Assert.Equal(DoorFailure.Unavailable, (await down.ListHostsAsync(Access, TestContext.Current.CancellationToken)).Failure);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var (slow, _) = Make(_ => throw new TaskCanceledException("the caller left"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await slow.ListHostsAsync(Access, cancelled.Token));
    }

    [Fact]
    public async Task The_key_goes_only_over_https_or_to_this_machine_and_no_header_can_carry_a_line_break()
    {
        var (client, handler) = Make(_ => Json(HttpStatusCode.OK, """{"hosts":[]}"""));
        var plain = await client.ListHostsAsync(Access with { BaseUrl = "http://julos.example.com" }, TestContext.Current.CancellationToken);
        Assert.Equal(DoorFailure.BadExchange, plain.Failure);
        var line = await client.ListHostsAsync(Access with { Sub = "abc\r\nX-Evil: 1" }, TestContext.Current.CancellationToken);
        Assert.Equal(DoorFailure.BadExchange, line.Failure);
        var badKey = await client.GetEntryAsync(Access, "../etc", TestContext.Current.CancellationToken);
        Assert.Equal(DoorFailure.BadExchange, badKey.Failure);
        Assert.Empty(handler.Seen);
        Assert.True((await client.ListHostsAsync(Access with { BaseUrl = "http://localhost:8080" }, TestContext.Current.CancellationToken)).Ok);
    }

    [Fact]
    public async Task An_answer_that_is_not_json_or_too_long_is_a_failure_and_a_value_over_64_KiB_is_not_even_sent()
    {
        var (junk, _) = Make(_ => Json(HttpStatusCode.OK, "not json"));
        Assert.Equal(DoorFailure.BadExchange, (await junk.ListHostsAsync(Access, TestContext.Current.CancellationToken)).Failure);
        var (huge, _) = Make(_ => Json(HttpStatusCode.OK, "{\"hosts\":[],\"pad\":\"" + new string('x', JulosClient.MaxListAnswer) + "\"}"));
        Assert.Equal(DoorFailure.BadExchange, (await huge.ListHostsAsync(Access, TestContext.Current.CancellationToken)).Failure);
        var (client, handler) = Make(_ => Json(HttpStatusCode.OK, """{"key":"k","version":1}"""));
        var big = await client.PutEntryAsync(Access, "files.conn.x", new JsonObject { ["secret"] = new string('x', 70 * 1024) }, 0, TestContext.Current.CancellationToken);
        Assert.Equal(DoorFailure.TooLarge, big.Failure);
        Assert.Empty(handler.Seen);
    }

    [Fact]
    public void The_access_and_the_vault_document_never_print_the_key_or_the_value()
    {
        Assert.DoesNotContain(Key, Access.ToString());
        Assert.DoesNotContain(Sub, Access.ToString());
        var doc = new VaultDocument("files.conn.x", 4, new JsonObject { ["secret"] = "made-up-secret" });
        Assert.DoesNotContain("made-up-secret", doc.ToString());
        Assert.DoesNotContain("files.conn.x", doc.ToString());
    }

    [Fact]
    public void Every_code_has_a_kind_and_a_text_in_both_languages_and_the_app_asks_for_hosts_and_vault()
    {
        Assert.Equal(new[] { "hosts", "vault" }, FilesHost.Options.HubScopes.ToArray());
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "src", "Files", "Texts", "en.txt"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        foreach (var lang in new[] { "en", "de" })
        {
            var keys = File.ReadAllLines(Path.Combine(dir!, "src", "Files", "Texts", lang + ".txt")).Select(l => l.Split(" = ")[0]).ToHashSet();
            foreach (var code in JulosCodes.All)
            {
                Assert.True(Files.Explorer.FileErrors.Known(code), code);
                Assert.Contains("err.files." + code, keys);
            }
            foreach (var key in new[] { "linkto.want.hosts", "linkto.want.vault", "files.audit.action.conn_add", "files.audit.action.conn_change", "files.audit.action.conn_remove" }) Assert.Contains(key, keys);
        }
    }

    [Fact]
    public void The_access_of_a_person_needs_a_sign_in_through_JulOS_the_connection_and_the_right()
    {
        var connection = new Base.Accounts.AppConnection("https://julos.example.com", Origin, Key, [JulosScopes.Hosts]);
        Assert.Equal("files.julos_not_connected", JulosLink.From(null, connection, JulosScopes.Hosts).Error!.Code);
        Assert.Equal("files.julos_not_connected", JulosLink.From(Sub, null, JulosScopes.Hosts).Error!.Code);
        Assert.Equal("files.julos_no_right", JulosLink.From(Sub, connection, JulosScopes.Vault).Error!.Code);
        var ok = JulosLink.From(Sub, connection, JulosScopes.Hosts);
        Assert.True(ok.Ok);
        Assert.Equal(Sub, ok.Value.Sub);
    }

    [Fact]
    public void A_connection_record_refuses_what_cannot_be_a_machine_and_hides_its_secret()
    {
        static ConnectionInput Good(Func<ConnectionInput, ConnectionInput>? change = null) { var i = new ConnectionInput("Server", null, "server.example.com", 22, "alice", "password", "made-up-pw", null); return change is null ? i : change(i); }
        Assert.Null(Good().Check(true));
        Assert.Equal("out_of_range", Good(i => i with { Port = 0 }).Check(true)!.Fields!["port"]);
        Assert.Equal("out_of_range", Good(i => i with { Port = 65536 }).Check(true)!.Fields!["port"]);
        Assert.Null(Good(i => i with { Port = 65535 }).Check(true));
        Assert.Null(Good(i => i with { Port = null }).Check(true));
        Assert.Equal("required", Good(i => i with { Login = "" }).Check(true)!.Fields!["login"]);
        Assert.Equal("required", Good(i => i with { Login = "   " }).Check(true)!.Fields!["login"]);
        Assert.Equal("invalid", Good(i => i with { Address = "my server.example.com" }).Check(true)!.Fields!["address"]);
        Assert.Equal("invalid", Good(i => i with { Address = "-oProxyCommand=x" }).Check(true)!.Fields!["address"]);
        Assert.Equal("invalid", Good(i => i with { Address = "host/../x" }).Check(true)!.Fields!["address"]);
        Assert.Equal("required", Good(i => i with { Address = "" }).Check(true)!.Fields!["address"]);
        Assert.Null(Good(i => i with { Address = "192.0.2.10" }).Check(true));
        Assert.Null(Good(i => i with { Address = "[2001:db8::1]" }).Check(true));
        Assert.Equal("required", Good(i => i with { Name = " " }).Check(true)!.Fields!["name"]);
        Assert.Equal("invalid", Good(i => i with { AuthKind = "token" }).Check(true)!.Fields!["auth_kind"]);
        Assert.Equal("required", Good(i => i with { Secret = null }).Check(true)!.Fields!["secret"]);
        Assert.Null(Good(i => i with { Secret = null }).Check(false));
        Assert.Equal("invalid", Good(i => i with { AuthKind = "key", Secret = "not a key" }).Check(true)!.Fields!["secret"]);
        Assert.Null(Good(i => i with { AuthKind = "key", Secret = "-----BEGIN MADE UP KEY-----\nxx\n-----END MADE UP KEY-----", Passphrase = "made-up" }).Check(true));
        Assert.Equal("invalid", Good(i => i with { Passphrase = "made-up" }).Check(true)!.Fields!["passphrase"]);
        // several wrong fields are all named at once (FORM-02)
        var many = Good(i => i with { Port = 0, Login = "", Address = "a b" }).Check(true)!;
        Assert.Equal(3, many.Fields!.Count);
        var text = Good().ToString();
        Assert.DoesNotContain("made-up-pw", text);
        Assert.Contains("Secret = ***", text);
    }
}
