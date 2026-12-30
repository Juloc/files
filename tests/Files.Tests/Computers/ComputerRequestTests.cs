using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using Base.Service;
using Base.Web;
using Files.Computers;
using Files.Dav;
using Files.Tests.Explorer;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Files.Tests.Computers;

/// <summary>Connecting a computer with one tap, from the first request to the key: who may do what, once, and for how long. The app stands behind a trusted proxy here, so every request can come from an address of its own. Every value is made up.</summary>
public sealed class ComputerRequestTests
{
    private const string Stored = "https://files.example.com", Home = "203.0.113.9", Away = "198.51.100.4";

    /// <summary>Everything the app logs, at every level.</summary>
    private sealed class Heard : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Lines { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull { Lines.Enqueue(state.ToString() ?? ""); return null; }
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Lines.Enqueue(formatter(state, exception) + exception);
        public void Dispose() { }
    }

    private static async Task<ExplorerHost> StartAsync(Heard? heard = null)
    {
        var h = await ExplorerHost.StartAsync(configure: b =>
        {
            b.Configuration["BASE_PROXY_TRUSTED"] = "192.0.2.7";          // the address every request of the test server comes from
            if (heard is not null) { b.Logging.AddProvider(heard); b.Logging.SetMinimumLevel(LogLevel.Trace); }
        });
        h.Kit.Client.BaseAddress = new Uri(Stored);
        h.Kit.App.Services.GetRequiredService<PasskeySite>().Apply("\"" + Stored + "\"");
        return h;
    }

    // ---- the computer ----

    private static Task<ExplorerHost.R> SendAsync(ExplorerHost h, string door, string field, string value, string from, params (string, string)[] headers)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, door) { Content = new FormUrlEncodedContent([new(field, value)]) };
        request.Headers.Add("X-Forwarded-For", from);
        request.Headers.Add("X-Forwarded-Proto", "https");
        foreach (var (k, v) in headers) request.Headers.Add(k, v);
        return h.SendAsync(request);
    }

    private static string Line(ExplorerHost.R r, string word) => Regex.Match(r.Body, "^" + word + " (.*)$", RegexOptions.Multiline).Groups[1].Value;

    private sealed record Asking(string Device, string Code, string Number, string Link);

    private static async Task<Asking> BeginAsync(ExplorerHost h, string name = "work-laptop", string from = Home)
    {
        var r = await SendAsync(h, DavPaths.ConnectStart, "name", name, from);
        Assert.Equal(HttpStatusCode.OK, r.Status);
        var link = Line(r, "link");
        return new(Line(r, "device"), link[(link.IndexOf("c=", StringComparison.Ordinal) + 2)..], Line(r, "number"), link);
    }

    /// <summary>One question of the computer; the pause between two questions is taken out.</summary>
    private static async Task<ExplorerHost.R> AskAsync(ExplorerHost h, string device, string from = Home)
    {
        await h.Kit.Data.ExecAsync("update files_computer_requests set asked_at = null", CancellationToken.None);
        return await SendAsync(h, DavPaths.ConnectAsk, "device", device, from);
    }

    // ---- the person ----

    private static Task<ExplorerHost.R> OpenAsync(ExplorerHost h, string url, string token, string from = Home)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(FilesHost.AppIdValue), https: true) + "=" + token);
        request.Headers.Add("Accept-Language", "en");
        request.Headers.Add("X-Forwarded-For", from);
        request.Headers.Add("X-Forwarded-Proto", "https");
        return h.SendAsync(request);
    }

    private static async Task<ExplorerHost.R> PressAsync(ExplorerHost h, string url, string token, string what, bool confirms = true, bool form = true, string from = Home, string? number = null, bool replace = false)
    {
        var fields = new List<KeyValuePair<string, string>> { new("do", what) };
        if (number is not null) fields.Add(new("number", number));
        if (replace) fields.Add(new("replace", "1"));
        if (form) fields.Add(new("_token", WebUtility.HtmlDecode(Regex.Match((await OpenAsync(h, "/account", token)).Body, "name=\"_token\"[^>]*value=\"([^\"]*)\"").Groups[1].Value)));
        if (confirms) fields.Add(new("_confirms", CreateOwnKey.Purpose));
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(FilesHost.AppIdValue), https: true) + "=" + token);
        request.Headers.Add("Origin", Stored);
        request.Headers.Add("Accept-Language", "en");
        request.Headers.Add("X-Forwarded-For", from);
        request.Headers.Add("X-Forwarded-Proto", "https");
        return await h.SendAsync(request);
    }

    private static string Card(Asking a) => AllowComputerPage.Route + "?c=" + a.Code;

    private static Task<long> Keys(ExplorerHost h, Guid person) => h.CountAsync("select count(*) from access_tokens where user_id = $1 and scope = 'drive' and revoked_at is null", person);

    /// <summary>The status of the drive's root for this key.</summary>
    private static async Task<int> DriveAsync(ExplorerHost h, string key) => (await h.Kit.App.GetTestServer().SendAsync(c =>
    {
        (c.Request.Method, c.Request.Scheme, c.Request.Path) = ("PROPFIND", "https", "/dav");
        c.Features.Get<IHttpRequestFeature>()!.RawTarget = "/dav";
        c.Request.Headers["Depth"] = "0";
        c.Request.Headers.Authorization = "Bearer " + key;
    })).Response.StatusCode;

    [Fact]
    public async Task The_whole_way_gives_the_key_once_and_the_key_is_the_one_made_by_hand()
    {
        await using var h = await StartAsync();
        var a = await BeginAsync(h);
        Assert.StartsWith(Stored + "/files/computers/allow?c=", a.Link);
        Assert.Equal("state waiting\n", (await AskAsync(h, a.Device)).Body);

        var card = await OpenAsync(h, Card(a), h.Member);
        Assert.Equal(HttpStatusCode.OK, card.Status);
        Assert.Contains("work-laptop", card.Body);
        Assert.Contains("name=\"number\"", card.Body);
        Assert.Contains("the same network as this device", card.Body);
        Assert.Equal("state waiting\n", (await AskAsync(h, a.Device)).Body);

        var pressed = await PressAsync(h, Card(a), h.Member, "allow", number: a.Number);
        Assert.Equal(Card(a), pressed.Location);
        // allowed, and still no key anywhere: it is made when it is fetched
        Assert.Equal(0, await Keys(h, h.MemberId));
        Assert.Equal(0, await h.CountAsync("select count(*) from notifications where user_id = $1", h.MemberId));
        var on = await OpenAsync(h, Card(a), h.Member);
        Assert.Contains("now connects by itself", on.Body);
        Assert.Contains("data-computer-allowed", on.Body);
        Assert.DoesNotContain("Connected.", on.Body);

        var got = await AskAsync(h, a.Device);
        Assert.Contains("no-store", got.Headers["Cache-Control"]);
        Assert.Equal("key", Line(got, "state"));
        Assert.Equal("Files Member", Line(got, "person"));
        Assert.Equal(207, await DriveAsync(h, Line(got, "key")));
        Assert.Equal("state used\n", (await AskAsync(h, a.Device)).Body);
        Assert.Equal(1, await Keys(h, h.MemberId));

        var done = await OpenAsync(h, Card(a), h.Member);
        Assert.Contains("Connected.", done.Body);
        Assert.DoesNotContain("data-computer-allowed", done.Body);
        Assert.Equal(1, await h.CountAsync("select count(*) from notifications where user_id = $1 and kind = 'files.computer' and title like '%work-laptop'", h.MemberId));
        Assert.Equal(1, await h.CountAsync("select count(*) from account_audit where user_id = $1 and event = 'stepup.confirmed'", h.MemberId));

        // the same kind of key and the same line in the history as the one made by hand
        await ConnectByHandAsync(h, h.Member, "work-laptop");
        var both = await h.Kit.Data.QueryAsync("select scope || ' ' || read_only || ' ' || name || ' ' || (created_by = user_id) || ' ' || round(extract(epoch from expires_at - created_at) / 86400) from access_tokens where user_id = $1", static r => r.GetString(0), CancellationToken.None, h.MemberId);
        Assert.Equal(["drive false work-laptop true 365", "drive false work-laptop true 365"], both);
        Assert.Equal(["work-laptop (drive, 365 days)", "work-laptop (drive, 365 days)"], await h.Kit.Data.QueryAsync("select detail from account_audit where user_id = $1 and event = 'token.create'", static r => r.GetString(0), CancellationToken.None, h.MemberId));
    }

    /// <summary>"Connect with a key", as before.</summary>
    private static async Task ConnectByHandAsync(ExplorerHost h, string token, string name)
    {
        var found = Regex.Match((await OpenAsync(h, "/account", token)).Body, "name=\"_token\"[^>]*value=\"([^\"]*)\"");
        var request = new HttpRequestMessage(HttpMethod.Post, ComputersPage.Route + "?new=1") { Content = new FormUrlEncodedContent([new("name", name), new("_confirms", CreateOwnKey.Purpose), new("_token", WebUtility.HtmlDecode(found.Groups[1].Value))]) };
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(FilesHost.AppIdValue), https: true) + "=" + token);
        request.Headers.Add("Origin", Stored);
        request.Headers.Add("X-Forwarded-Proto", "https");
        Assert.Equal(HttpStatusCode.OK, (await h.SendAsync(request)).Status);
    }

    [Fact]
    public async Task Of_many_questions_at_once_exactly_one_gets_the_key()
    {
        await using var h = await StartAsync();
        var a = await BeginAsync(h);
        await PressAsync(h, Card(a), h.Member, "allow", number: a.Number);
        var answers = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => SendAsync(h, DavPaths.ConnectAsk, "device", a.Device, Home)));
        Assert.Single(answers, r => r.Body.Contains("bat_"));
        Assert.All(answers.Where(r => !r.Body.Contains("bat_")), r => Assert.Equal("state used\n", r.Body));
        Assert.Equal(1, await Keys(h, h.MemberId));
        Assert.Equal(1, await h.CountAsync("select count(*) from notifications where user_id = $1", h.MemberId));
    }

    [Fact]
    public async Task Refused_and_ended_requests_give_nothing()
    {
        await using var h = await StartAsync();
        var no = await BeginAsync(h);
        Assert.Equal(ComputersPage.Route, (await PressAsync(h, Card(no), h.Member, "deny", confirms: false)).Location?.Split('?')[0]);
        Assert.Equal("state denied\n", (await AskAsync(h, no.Device)).Body);
        Assert.Equal(HttpStatusCode.NotFound, (await OpenAsync(h, Card(no), h.Member)).Status);
        await PressAsync(h, Card(no), h.Member, "allow", number: no.Number);
        Assert.Equal("state denied\n", (await AskAsync(h, no.Device)).Body);

        // over before it was allowed, and allowed but fetched too late
        var late = await BeginAsync(h);
        var slow = await BeginAsync(h);
        await PressAsync(h, Card(slow), h.Member, "allow", number: slow.Number);
        await h.Kit.Data.ExecAsync("update files_computer_requests set ends_at = now() - interval '1 second'", CancellationToken.None);
        var gone = await OpenAsync(h, Card(late), h.Member);
        Assert.Equal(HttpStatusCode.NotFound, gone.Status);
        Assert.Contains("no longer there", gone.Body);
        await PressAsync(h, Card(late), h.Member, "allow", number: late.Number);
        Assert.Equal("state expired\n", (await AskAsync(h, late.Device)).Body);
        Assert.Equal("state expired\n", (await AskAsync(h, slow.Device)).Body);
        Assert.Equal(0, await Keys(h, h.MemberId));
    }

    [Fact]
    public async Task Opening_the_link_allows_nothing_and_only_the_press_of_the_card_does()
    {
        await using var h = await StartAsync();
        var a = await BeginAsync(h);
        await OpenAsync(h, Card(a) + "&do=allow&_confirms=key.create", h.Member);
        Assert.Equal("state waiting\n", (await AskAsync(h, a.Device)).Body);
        Assert.Equal(HttpStatusCode.Forbidden, (await PressAsync(h, Card(a), h.Member, "allow", form: false, number: a.Number)).Status);
        Assert.True(ExplorerHost.IsReally(await PressAsync(h, Card(a), h.Member, "allow", confirms: false, number: a.Number)));
        Assert.Equal("state waiting\n", (await AskAsync(h, a.Device)).Body);

        // nobody signed in: the way leads to the sign-in and comes back to the card
        var request = new HttpRequestMessage(HttpMethod.Get, Card(a));
        request.Headers.Add("X-Forwarded-Proto", "https");
        var stranger = await h.SendAsync(request);
        Assert.StartsWith("/sign-in?next=", stranger.Location);
        Assert.Contains(a.Code, stranger.Location);
        Assert.DoesNotContain(a.Number, stranger.Body);
    }

    [Fact]
    public async Task Another_person_needs_the_code_and_allows_only_for_themselves()
    {
        await using var h = await StartAsync();
        var a = await BeginAsync(h, "Members laptop", from: Away);
        var id = (await h.Kit.Data.QueryAsync("select id from files_computer_requests", static r => r.GetGuid(0), CancellationToken.None)).Single();
        // without the code: not by the id from another network, not by a guess, not on their page
        Assert.Equal(HttpStatusCode.NotFound, (await OpenAsync(h, AllowComputerPage.Route + "?r=" + id, h.Admin)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await OpenAsync(h, AllowComputerPage.Route + "?c=0123456789abcdef", h.Admin)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await OpenAsync(h, AllowComputerPage.Route, h.Admin)).Status);
        await PressAsync(h, AllowComputerPage.Route + "?r=" + id, h.Admin, "allow", number: a.Number);
        await PressAsync(h, AllowComputerPage.Route + "?r=" + id, h.Admin, "deny");
        Assert.Equal("state waiting\n", (await AskAsync(h, a.Device)).Body);
        Assert.DoesNotContain("Members laptop", (await OpenAsync(h, ComputersPage.Route, h.Admin)).Body);

        // with it: the key opens the files of who allowed, and the computer is told whose they are
        await PressAsync(h, Card(a), h.Admin, "allow", number: a.Number);
        // somebody else sees nothing of it any more and cannot take it over
        Assert.Equal(HttpStatusCode.NotFound, (await OpenAsync(h, Card(a), h.Member)).Status);
        await PressAsync(h, Card(a), h.Member, "allow", number: a.Number);
        await PressAsync(h, Card(a), h.Member, "deny");
        var got = await AskAsync(h, a.Device);
        Assert.Equal("Files Admin", Line(got, "person"));
        Assert.Equal((1L, 0L), (await Keys(h, h.AdminId), await Keys(h, h.MemberId)));
    }

    [Fact]
    public async Task Guessing_codes_is_slowed_down()
    {
        await using var h = await StartAsync();
        var a = await BeginAsync(h);
        for (var i = 0; i < 10; i++) Assert.Equal(HttpStatusCode.NotFound, (await OpenAsync(h, AllowComputerPage.Route + "?c=" + i.ToString("x16"), h.Admin)).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await OpenAsync(h, Card(a), h.Admin)).Status);
        Assert.Equal(HttpStatusCode.OK, (await OpenAsync(h, Card(a), h.Member)).Status);
    }

    [Theory]
    [InlineData("delete from sessions where user_id = $1")]
    [InlineData("update users set state = 'blocked' where id = $1")]
    public async Task What_ends_the_session_ends_the_permission(string sql)
    {
        await using var h = await StartAsync();
        var a = await BeginAsync(h);
        await PressAsync(h, Card(a), h.Member, "allow", number: a.Number);
        await h.Kit.Data.ExecAsync(sql, CancellationToken.None, h.MemberId);
        Assert.Equal("state denied\n", (await AskAsync(h, a.Device)).Body);
        Assert.Equal("state denied\n", (await AskAsync(h, a.Device)).Body);
        Assert.Equal(0, await Keys(h, h.MemberId));
    }

    [Fact]
    public async Task One_address_and_all_together_have_a_limit()
    {
        await using var h = await StartAsync();
        for (var i = 0; i < 5; i++) await BeginAsync(h);
        var sixth = await SendAsync(h, DavPaths.ConnectStart, "name", "x", Home);
        Assert.Equal(HttpStatusCode.TooManyRequests, sixth.Status);
        Assert.Equal("600", sixth.Headers["Retry-After"]);
        // an IPv6 line is one address, however many it has
        for (var i = 1; i <= 5; i++) await BeginAsync(h, from: "2001:db8:1:2::" + i);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await SendAsync(h, DavPaths.ConnectStart, "name", "x", "2001:db8:1:2:ffff::1")).Status);
        // ten minutes later that address may again
        await h.Kit.Data.ExecAsync("update files_computer_requests set created_at = created_at - interval '11 minutes', ends_at = ends_at - interval '11 minutes' where client = $1", CancellationToken.None, Home);
        await BeginAsync(h);

        for (var i = 0; i < 44; i++) await BeginAsync(h, from: "198.51.100." + (i + 1));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync(h, DavPaths.ConnectStart, "name", "x", "198.51.100.99")).Status);
        Assert.Equal(50, await h.CountAsync("select count(*) from files_computer_requests where ends_at > now()"));
    }

    [Fact]
    public async Task A_wrong_secret_looks_like_an_ended_request_and_is_counted()
    {
        await using var h = await StartAsync();
        var a = await BeginAsync(h);
        for (var i = 0; i < 10; i++) Assert.Equal("state expired\n", (await SendAsync(h, DavPaths.ConnectAsk, "device", ComputerRequestRules.NewDevice(), Away)).Body);
        var locked = await SendAsync(h, DavPaths.ConnectAsk, "device", ComputerRequestRules.NewDevice(), Away);
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.Status);
        Assert.True(int.Parse(locked.Headers["Retry-After"]) > 0);
        Assert.Equal("state waiting\n", (await AskAsync(h, a.Device)).Body);          // another address is not held up
        Assert.Equal("state waiting\n", (await AskAsync(h, a.Device, Away)).Body);          // nor is the right secret of this one
        // the code of the link is not the secret, nor is the hash that is stored
        Assert.Equal("state expired\n", (await AskAsync(h, a.Code)).Body);
        Assert.Equal("state expired\n", (await AskAsync(h, ComputerRequestRules.Hash(a.Device))).Body);
    }

    [Fact]
    public async Task Asking_too_fast_is_told_so_and_gives_nothing()
    {
        await using var h = await StartAsync();
        var a = await BeginAsync(h);
        Assert.Equal("state waiting\n", (await SendAsync(h, DavPaths.ConnectAsk, "device", a.Device, Home)).Body);
        await PressAsync(h, Card(a), h.Member, "allow", number: a.Number);
        await h.Kit.Data.ExecAsync("update files_computer_requests set asked_at = now()", CancellationToken.None);
        Assert.Equal("state slower\n", (await SendAsync(h, DavPaths.ConnectAsk, "device", a.Device, Home)).Body);
        Assert.Equal(0, await Keys(h, h.MemberId));
        Assert.Equal("key", Line(await AskAsync(h, a.Device), "state"));
    }

    [Fact]
    public async Task A_browser_and_a_request_without_https_are_refused_and_the_cookie_is_nothing()
    {
        await using var h = await StartAsync();
        foreach (var door in new[] { DavPaths.ConnectStart, DavPaths.ConnectAsk })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(h, door, "name", "x", Home, ("Origin", Stored))).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(h, door, "name", "x", Home, ("Sec-Fetch-Site", "same-origin"))).Status);
            var plain = new HttpRequestMessage(HttpMethod.Post, "http://files.example.com" + door) { Content = new FormUrlEncodedContent([new("name", "x")]) };
            Assert.Equal(HttpStatusCode.Forbidden, (await h.SendAsync(plain)).Status);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await OpenAsync(h, door, h.Member)).Status);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(h, DavPaths.ConnectAsk, "name", "x", Home, ("Cookie", Cookies.SessionName(new AppId(FilesHost.AppIdValue), https: true) + "=" + h.Member))).Status);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await SendAsync(h, DavPaths.ConnectStart, "name", new string('x', 5000), Home)).Status);
        Assert.Equal(0, await h.CountAsync("select count(*) from files_computer_requests"));
    }

    [Fact]
    public async Task The_database_holds_only_hashes_and_the_log_nothing()
    {
        var heard = new Heard();
        await using var h = await StartAsync(heard);
        var a = await BeginAsync(h);
        var rows = await h.Kit.Data.QueryAsync("select r::text from files_computer_requests r", static r => r.GetString(0), CancellationToken.None);
        Assert.DoesNotContain(a.Device, rows.Single());
        Assert.DoesNotContain(a.Code, rows.Single());
        Assert.Contains(ComputerRequestRules.Hash(a.Device), rows.Single());
        Assert.Contains(ComputerRequestRules.Hash(a.Code), rows.Single());

        await PressAsync(h, Card(a), h.Member, "allow", number: a.Number);
        var key = Line(await AskAsync(h, a.Device), "key");
        Assert.StartsWith("bat_", key);
        await SendAsync(h, DavPaths.ConnectAsk, "device", a.Device, Home);
        foreach (var table in new[] { "files_computer_requests", "access_tokens", "account_audit", "notifications" })
            foreach (var row in await h.Kit.Data.QueryAsync($"select r::text from {table} r", static r => r.GetString(0), CancellationToken.None))
            {
                Assert.DoesNotContain(key, row);
                Assert.DoesNotContain(a.Device, row);
            }
        Assert.NotEmpty(heard.Lines);
        Assert.DoesNotContain(heard.Lines, l => l.Contains(key) || l.Contains(a.Device));
    }

    [Fact]
    public async Task An_old_request_is_deleted()
    {
        await using var h = await StartAsync();
        await BeginAsync(h);
        await h.Kit.Data.ExecAsync("update files_computer_requests set created_at = now() - interval '61 minutes', ends_at = now() - interval '51 minutes'", CancellationToken.None);
        await BeginAsync(h, from: Away);
        Assert.Equal(1, await h.CountAsync("select count(*) from files_computer_requests"));
        await ComputerRequestStore.SweepAsync(h.Kit.Data, DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Equal(1, await h.CountAsync("select count(*) from files_computer_requests"));
        await ComputerRequestStore.SweepAsync(h.Kit.Data, DateTimeOffset.UtcNow.AddHours(2), CancellationToken.None);
        Assert.Equal(0, await h.CountAsync("select count(*) from files_computer_requests"));
    }

    [Fact]
    public async Task The_name_is_never_markup()
    {
        await using var h = await StartAsync();
        var a = await BeginAsync(h, "<img src=x onerror=alert(1)>");
        Assert.DoesNotContain("<img src=x", (await OpenAsync(h, Card(a), h.Member)).Body);
        // even if markup stood in the table
        await h.Kit.Data.ExecAsync("update files_computer_requests set name = '<b id=\"evil\">x</b>'", CancellationToken.None);
        foreach (var url in new[] { Card(a), ComputersPage.Route })
        {
            var page = await OpenAsync(h, url, h.Member);
            Assert.Contains("&lt;b id=", page.Body);
            Assert.DoesNotContain("<b id=\"evil\"", page.Body);
        }
        await PressAsync(h, Card(a), h.Member, "allow", number: a.Number);
        Assert.DoesNotContain("<b id=\"evil\"", (await OpenAsync(h, Card(a), h.Member)).Body);
        await AskAsync(h, a.Device);
        Assert.DoesNotContain("<b id=\"evil\"", (await OpenAsync(h, Card(a), h.Member)).Body);
        Assert.DoesNotContain("<b id=\"evil\"", (await OpenAsync(h, ComputersPage.Route, h.Member)).Body);
    }

    [Fact]
    public async Task No_way_leads_to_another_server()
    {
        await using var h = await StartAsync();
        // the link is the stored address, whatever host the request names
        var started = await SendAsync(h, DavPaths.ConnectStart, "name", "x", Home, ("X-Forwarded-Host", "evil.example.net"));
        Assert.StartsWith(Stored + "/", Line(started, "link"));
        Assert.DoesNotContain("evil", started.Body);
        var a = await BeginAsync(h);
        var url = Card(a) + "&next=https%3A%2F%2Fevil.example.net&back=%2F%2Fevil.example.net";
        Assert.StartsWith("/files/computers", (await PressAsync(h, url, h.Member, "allow", number: a.Number)).Location);
        Assert.StartsWith("/files/computers", (await PressAsync(h, Card(await BeginAsync(h)) + "&next=%2F%2Fevil.example.net", h.Member, "deny")).Location);
    }

    [Fact]
    public async Task A_computer_of_the_same_network_stands_on_the_persons_page()
    {
        await using var h = await StartAsync();
        var a = await BeginAsync(h, "Laptop at home");
        await BeginAsync(h, "Laptop of a stranger", from: Away);
        var page = await OpenAsync(h, ComputersPage.Route, h.Member);
        Assert.Contains("Laptop at home", page.Body);
        Assert.Contains("name=\"number\"", page.Body);
        Assert.DoesNotContain("Laptop of a stranger", page.Body);
        Assert.DoesNotContain(a.Code, page.Body);
        Assert.DoesNotContain("Laptop at home", (await OpenAsync(h, ComputersPage.Route, h.Member, from: Away)).Body);

        var action = Regex.Match(page.Body, "action=\"(/files/computers/allow\\?r=[^\"]+)\"").Groups[1].Value;
        // the same id from elsewhere reaches nothing
        await PressAsync(h, action, h.Member, "allow", from: Away, number: a.Number);
        Assert.Equal("state waiting\n", (await AskAsync(h, a.Device)).Body);
        Assert.Equal(action, (await PressAsync(h, action, h.Member, "allow", number: a.Number)).Location);
        Assert.Contains("now connects by itself", (await OpenAsync(h, action, h.Member)).Body);
        Assert.Equal("key", Line(await AskAsync(h, a.Device), "state"));
        Assert.Contains("Connected.", (await OpenAsync(h, action, h.Member, from: Away)).Body);          // who allowed it sees it from anywhere
        Assert.DoesNotContain("wants to connect", (await OpenAsync(h, ComputersPage.Route, h.Member)).Body);
    }

    [Fact]
    public async Task Where_an_address_is_everybodys_nobody_is_at_home()
    {
        // no trusted proxy: the header is there and nobody reads it, so every address is the proxy's
        await using var h = await ExplorerHost.StartAsync();
        h.Kit.Client.BaseAddress = new Uri(Stored);
        h.Kit.App.Services.GetRequiredService<PasskeySite>().Apply("\"" + Stored + "\"");
        var a = await BeginAsync(h, "Laptop of a stranger", from: Away);
        Assert.DoesNotContain("Laptop of a stranger", (await OpenAsync(h, ComputersPage.Route, h.Member)).Body);
        Assert.Contains("It is not known where the request comes from", (await OpenAsync(h, Card(a), h.Member)).Body);
    }

    [Fact]
    public async Task With_ten_computers_the_card_says_why_not()
    {
        await using var h = await StartAsync();
        var a = await BeginAsync(h);
        await h.Kit.Data.ExecAsync("insert into access_tokens (id, user_id, name, hash, read_only, created_at, created_by, expires_at, scope) select gen_random_uuid(), $1, 'pc ' || n, encode(sha256(n::text::bytea), 'hex'), false, now(), $1, now() + interval '9 days', 'drive' from generate_series(1, 10) n", CancellationToken.None, h.MemberId);
        var full = await PressAsync(h, Card(a), h.Member, "allow", number: a.Number);
        Assert.Contains("too many keys", full.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("state waiting\n", (await AskAsync(h, a.Device)).Body);
    }

    [Fact]
    public async Task Without_an_https_address_there_is_nothing_to_start()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.Kit.Client.BaseAddress = new Uri(Stored);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(h, DavPaths.ConnectStart, "name", "x", Home)).Status);
    }

    [Fact]
    public void The_doors_are_on_the_one_list()
    {
        var listed = RawDoors.Of(FilesHost.Options).Where(d => d.Path.StartsWith("/clients/")).Select(d => $"{d.Method} {d.Path} {d.Proof}");
        Assert.Equal(["GET /clients/linux.sh None", "POST /clients/connect None", "POST /clients/connect/ask Code"], listed);
    }

    [Fact]
    public async Task From_the_own_network_too_the_number_is_typed()
    {
        await using var h = await StartAsync();
        var a = await BeginAsync(h);
        foreach (var url in new[] { Card(a), ComputersPage.Route })
        {
            var card = await OpenAsync(h, url, h.Member);
            Assert.Contains("name=\"number\"", card.Body);
            Assert.DoesNotContain(a.Number, Regex.Replace(card.Body, "<svg.*?</svg>|nonce=\"[^\"]*\"|value=\"[^\"]*\"", "", RegexOptions.Singleline));
        }
        Assert.Contains("not the number the computer shows", (await PressAsync(h, Card(a), h.Member, "allow")).Body);
        Assert.Equal("state waiting\n", (await AskAsync(h, a.Device)).Body);
        Assert.Equal(Card(a), (await PressAsync(h, Card(a), h.Member, "allow", number: a.Number)).Location);
    }

    [Fact]
    public async Task From_another_network_the_link_alone_opens_nothing_the_number_is_typed()
    {
        await using var h = await StartAsync();
        var a = await BeginAsync(h, "Laptop of a stranger", from: Away);
        var card = await OpenAsync(h, Card(a), h.Member);
        Assert.Contains("name=\"number\"", card.Body);
        Assert.DoesNotContain(a.Number, Regex.Replace(card.Body, "<svg.*?</svg>|nonce=\"[^\"]*\"|value=\"[^\"]*\"", "", RegexOptions.Singleline));          // it stands only on the computer
        var wrong = ((int.Parse(a.Number) + 1) % 10_000).ToString("D4");
        foreach (var typed in new[] { null, "", wrong })
        {
            var refused = await PressAsync(h, Card(a), h.Member, "allow", number: typed);
            Assert.Contains("not the number the computer shows", refused.Body);
            Assert.Equal("state waiting\n", (await AskAsync(h, a.Device, Away)).Body);
        }
        Assert.Equal(Card(a), (await PressAsync(h, Card(a), h.Member, "allow", number: " " + a.Number[..2] + " " + a.Number[2..])).Location);
        Assert.Equal("key", Line(await AskAsync(h, a.Device, Away), "state"));

        // trying them all is slowed down
        var b = await BeginAsync(h, from: Away);
        wrong = ((int.Parse(b.Number) + 1) % 10_000).ToString("D4");
        for (var i = 0; i < 7; i++) await PressAsync(h, Card(b), h.Member, "allow", number: wrong);
        await PressAsync(h, Card(b), h.Member, "allow", number: b.Number);
        Assert.Equal("state waiting\n", (await AskAsync(h, b.Device, Away)).Body);
    }

    [Fact]
    public async Task Allowed_can_be_taken_back_until_the_key_is_fetched()
    {
        await using var h = await StartAsync();
        var a = await BeginAsync(h);
        await PressAsync(h, Card(a), h.Member, "allow", number: a.Number);
        await PressAsync(h, Card(a), h.Admin, "deny", confirms: false);          // not by somebody else
        Assert.Contains("value=\"deny\"", (await OpenAsync(h, Card(a), h.Member)).Body);
        Assert.StartsWith(ComputersPage.Route, (await PressAsync(h, Card(a), h.Member, "deny", confirms: false)).Location);
        Assert.Equal("state denied\n", (await AskAsync(h, a.Device)).Body);
        Assert.Equal(0, await Keys(h, h.MemberId));
    }

    [Fact]
    public async Task The_same_computer_again_takes_the_place_of_the_old_one_only_when_the_person_says_so()
    {
        await using var h = await StartAsync();
        async Task<string> ConnectAsync(string name, string token, bool replace)
        {
            var a = await BeginAsync(h, name);
            await PressAsync(h, Card(a), token, "allow", replace: replace, number: a.Number);
            return Line(await AskAsync(h, a.Device), "key");
        }
        var other = await ConnectAsync("work-laptop", h.Admin, false);
        var first = await ConnectAsync("work-laptop", h.Member, false);
        var desk = await ConnectAsync("desk", h.Member, true);
        var again = await BeginAsync(h, "Work-Laptop");
        Assert.Contains("name=\"replace\"", (await OpenAsync(h, Card(again), h.Member)).Body);
        await PressAsync(h, Card(again), h.Member, "allow", replace: true, number: again.Number);
        Assert.Equal(207, await DriveAsync(h, first));          // the old one works until the new one has its key
        var second = Line(await AskAsync(h, again.Device), "key");
        Assert.Equal((401, 207, 207, 207), (await DriveAsync(h, first), await DriveAsync(h, second), await DriveAsync(h, desk), await DriveAsync(h, other)));
        Assert.Equal(1, await h.CountAsync("select count(*) from account_audit where event = 'token.revoke'"));
        await h.Kit.Data.ExecAsync("update files_computer_requests set created_at = created_at - interval '11 minutes'", CancellationToken.None);
        await ConnectAsync("work-laptop", h.Member, false);
        Assert.Equal(3, await Keys(h, h.MemberId));          // not asked for: side by side
    }
}
