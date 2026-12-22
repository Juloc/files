using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using Base.Web;
using Files.Explorer;
using Microsoft.Extensions.DependencyInjection;
using Files.Pick;
using Files.Tests.Explorer;

namespace Files.Tests.Pick;

/// <summary>
/// What protects the pick and save contract (decision 74): a ticket is used once, ends after ten minutes, is bound to the connected app and to the person's subject and is never burned by the wrong caller; a key without the scope opens nothing; a root place cannot be picked;
/// only the connected app's origin may frame the windows; a slot refuses more bytes than were announced and leaves nothing behind; a name that exists gets " (2)"; the history names the app; a file that changed after it was chosen is not handed out; only the hash of a token is stored.
/// Everything is made up (SEC-06): the apps are rows of the connect table with made-up keys and the addresses are example.com.
/// </summary>
public sealed class PickTests
{
    private static JsonElement J(ExplorerHost.R r) => JsonDocument.Parse(r.Body).RootElement;

    private static int _origin;

    /// <summary>A connected app as the connect protocol leaves it: a row with the SHA-256 of a made-up key, the name it gave and its scopes. Returns its key and its origin.</summary>
    private static async Task<(string Key, Guid Id, string Origin)> ConnectAsync(ExplorerHost h, string name, params string[] scopes) => await ConnectAsAsync(h, name, null, scopes);

    /// <summary>The same for an app that told its id at connect (<c>client_id</c>), as every app on the base does.</summary>
    private static async Task<(string Key, Guid Id, string Origin)> ConnectAsAsync(ExplorerHost h, string name, string? clientId, params string[] scopes)
    {
        var key = ConnectRules.NewKey();
        var id = Guid.NewGuid();
        var origin = $"https://app{Interlocked.Increment(ref _origin)}.example.com";
        await h.Kit.Data.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, client_id, linked_at) values ($1, $2, $3, $4, $5, $6, $7, now())",
            CancellationToken.None, id, origin, name, origin + "/connect/back", scopes, ConnectRules.Hash(key), clientId);
        return (key, id, origin);
    }

    /// <summary>What the page leaves for the script: the JSON in <c>data-result</c> of the answer to "Anhängen" or "Hier speichern".</summary>
    private static JsonElement Result(ExplorerHost.R page)
    {
        var m = Regex.Match(page.Body, "data-result=\"([^\"]*)\"");
        Assert.True(m.Success, "the page holds no result: " + page.Body[..Math.Min(600, page.Body.Length)]);
        return JsonDocument.Parse(WebUtility.HtmlDecode(m.Groups[1].Value)).RootElement;
    }

    private static async Task<string[]> PickAsync(ExplorerHost h, string app, string place, string session, params string[] paths)
    {
        var page = await h.PostFormAsync("/pick?app=" + app + "&multiple=1&place=" + place, session, null, paths.Select(p => ("p", p)).ToArray());
        var result = Result(page);
        return result.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("ticket").GetString()!).ToArray();
    }

    /// <summary>What the consumer says as its caller's subject: the member's unless a test says another; "" says none.</summary>
    private static string? SubOrMember(ExplorerHost h, string? sub) => sub is null ? ExplorerHost.SubOf(h.MemberId) : sub.Length == 0 ? null : sub;

    private static Task<ExplorerHost.R> Redeem(ExplorerHost h, string? key, string? ticket, string? sub = null, long? max = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/files/v1/pick/redeem") { Content = new StringContent(JsonSerializer.Serialize(new { ticket, sub = SubOrMember(h, sub) }), Encoding.UTF8, "application/json") };
        if (key is not null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
        if (max is { } m) request.Headers.Add("X-Max-Bytes", m.ToString());
        return h.SendAsync(request);
    }

    private static async Task<string> SlotAsync(ExplorerHost h, string app, string name, long size, string session, string place = "mine", string path = "/", string dest = "here", string newdir = "", string suggest = "From Mail")
    {
        var page = await h.PostFormAsync($"/save?app={app}&size={size}&from=Mail&place={place}&path={Uri.EscapeDataString(path)}", session, null,
            ("name", name), ("dest", dest), ("newdir", newdir), ("suggest", suggest));
        return Result(page).GetProperty("slot").GetString()!;
    }

    private static Task<ExplorerHost.R> Put(ExplorerHost h, string? key, string slot, HttpContent content, string? sub = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/files/v1/save/" + slot) { Content = content };
        if (key is not null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
        if (SubOrMember(h, sub) is { } said) request.Headers.Add("X-Hub-Subject", said);
        return h.SendAsync(request);
    }

    /// <summary>A body that does not say how long it is (chunked), as a stream of unknown length does.</summary>
    private sealed class Unsized(byte[] data) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(data).AsTask();

        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }

    private static ByteArrayContent Bytes(string text) => new(Encoding.UTF8.GetBytes(text));

    // ---- tickets ----

    [Fact]
    public async Task A_ticket_gives_the_file_once_and_only_its_hash_is_stored()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        var (key, _, _) = await ConnectAsync(h, "Mail", PickScopes.Pick);
        h.MineFile(h.MemberId, "letter.txt", "hello made up");
        var ticket = (await PickAsync(h, "mail", "mine", h.Member, "/letter.txt"))[0];

        var first = await Redeem(h, key, ticket);
        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal("hello made up", first.Body);
        Assert.Equal("application/octet-stream", first.Headers["Content-Type"]);
        Assert.Equal("UTF-8''letter.txt", first.Headers["X-File-Name"]);
        Assert.Equal(HttpStatusCode.NotFound, (await Redeem(h, key, ticket)).Status);

        Assert.Equal(1, await h.CountAsync("select count(*) from files_pick_tickets where token_hash = $1", Base.Accounts.FileRules.HashOf(ticket)));
        Assert.Equal(0, await h.CountAsync("select count(*) from files_pick_tickets where encode(token_hash, 'escape') like '%' || $1 || '%'", ticket));
    }

    private static Task<ExplorerHost.R> Anonymous(ExplorerHost h, string url, string dest)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Sec-Fetch-Dest", dest);
        return h.SendAsync(request);
    }

    [Fact]
    public async Task Without_a_session_a_window_of_its_own_goes_to_the_sign_in_and_back_and_a_frame_stays_and_asks()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        await ConnectAsync(h, "Mail", PickScopes.Pick, PickScopes.Save);
        foreach (var url in new[] { "/pick?app=mail&multiple=1", "/save?app=mail&size=5&from=Mail" })
        {
            var window = await Anonymous(h, url, "document");
            Assert.Equal(HttpStatusCode.SeeOther, window.Status);
            Assert.Equal("/sign-in?next=" + Uri.EscapeDataString(url), window.Location);
            var frame = await Anonymous(h, url, "iframe");
            Assert.Equal(HttpStatusCode.OK, frame.Status);
            Assert.Contains("data-signed=\"0\"", frame.Body);
            Assert.Contains("data-signed=\"1\"", (await h.GetAsync(url, h.Member, ("Sec-Fetch-Dest", "document"))).Body);
        }
        // an app that is not connected leads nobody to the sign-in
        Assert.Equal(HttpStatusCode.OK, (await Anonymous(h, "/pick?app=other", "document")).Status);
    }

    [Fact]
    public async Task The_app_is_known_by_the_id_it_told_at_connect_and_not_by_the_name_people_see()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        var (key, _, origin) = await ConnectAsAsync(h, "Meine Belege", "receipts", PickScopes.Pick);
        h.MineFile(h.MemberId, "bill.txt", "made up");
        Assert.Contains(origin, (await h.GetAsync("/pick?app=receipts", h.Member)).Headers["Content-Security-Policy"]);
        Assert.Equal("made up", (await Redeem(h, key, (await PickAsync(h, "receipts", "mine", h.Member, "/bill.txt"))[0])).Body);
        // another app that calls itself like that id does not take its place, and with two of one id neither is trusted
        Assert.DoesNotContain(origin, (await h.GetAsync("/pick?app=belege", h.Member)).Headers["Content-Security-Policy"]);
        await ConnectAsync(h, "receipts", PickScopes.Pick);
        Assert.Contains("frame-ancestors 'none'", (await h.GetAsync("/pick?app=receipts", h.Member)).Headers["Content-Security-Policy"]);
    }

    /// <summary>A body during which somebody else puts a file of the same name there.</summary>
    private sealed class Overtaken(Action between) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync("first "u8.ToArray()); await stream.FlushAsync();
            await Task.Delay(300);
            between();
            await stream.WriteAsync("second"u8.ToArray());
        }

        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }

    [Fact]
    public async Task A_name_taken_while_the_bytes_arrive_is_a_refusal_and_never_an_empty_file()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        var (key, _, _) = await ConnectAsync(h, "Mail", PickScopes.Save);
        var slot = await SlotAsync(h, "mail", "bill.txt", 12, h.Member);
        var other = "";
        var put = await Put(h, key, slot, new Overtaken(() => other = h.MineFile(h.MemberId, "bill.txt", "the other one")));
        Assert.Equal(HttpStatusCode.Conflict, put.Status);
        Assert.Contains("exists", put.Body);
        Assert.Equal(["bill.txt"], Directory.EnumerateFiles(Path.GetDirectoryName(other)!).Select(Path.GetFileName));          // no "bill (2).txt" of nothing, no leftover .part
        Assert.Equal("the other one", await File.ReadAllTextAsync(other, CancellationToken.None));
    }

    [Fact]
    public async Task A_ticket_ends_after_ten_minutes()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        var (key, _, _) = await ConnectAsync(h, "Mail", PickScopes.Pick);
        h.MineFile(h.MemberId, "late.txt", "x");
        var ticket = (await PickAsync(h, "mail", "mine", h.Member, "/late.txt"))[0];
        Assert.Equal(600.0, await h.Kit.Data.ScalarAsync<double>("select extract(epoch from expires_at - created_at)::float8 from files_pick_tickets limit 1", CancellationToken.None));
        await h.Kit.Data.ExecAsync("update files_pick_tickets set expires_at = now() - interval '1 second'", CancellationToken.None);
        Assert.Equal(HttpStatusCode.NotFound, (await Redeem(h, key, ticket)).Status);
    }

    [Fact]
    public async Task A_ticket_belongs_to_the_app_it_was_made_for_and_the_wrong_app_does_not_use_it_up()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        var (mail, _, _) = await ConnectAsync(h, "Mail", PickScopes.Pick);
        var (other, _, _) = await ConnectAsync(h, "Receipts", PickScopes.Pick);
        h.MineFile(h.MemberId, "a.txt", "mine");
        var ticket = (await PickAsync(h, "mail", "mine", h.Member, "/a.txt"))[0];

        var stolen = await Redeem(h, other, ticket);
        Assert.Equal(HttpStatusCode.NotFound, stolen.Status);
        Assert.Equal("not_found", J(stolen).GetProperty("code").GetString());
        Assert.Equal("mine", (await Redeem(h, mail, ticket)).Body);
    }

    [Fact]
    public async Task A_ticket_belongs_to_the_subject_of_the_person()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        var (key, _, _) = await ConnectAsync(h, "Mail", PickScopes.Pick);
        await h.Kit.Data.ExecAsync("update users set hub_sub = 'sub-made-up-1' where id = $1", CancellationToken.None, h.MemberId);
        h.MineFile(h.MemberId, "s.txt", "for sub one");
        var ticket = (await PickAsync(h, "mail", "mine", h.Member, "/s.txt"))[0];
        Assert.Equal("sub-made-up-1", await h.Kit.Data.ScalarAsync<string>("select hub_sub from files_pick_tickets limit 1", CancellationToken.None));

        Assert.Equal(HttpStatusCode.NotFound, (await Redeem(h, key, ticket, sub: "sub-made-up-2")).Status);
        Assert.Equal("for sub one", (await Redeem(h, key, ticket, sub: "sub-made-up-1")).Body);
    }

    [Fact]
    public async Task A_ticket_and_a_slot_need_the_subject_on_both_sides()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        var (key, _, _) = await ConnectAsync(h, "Mail", PickScopes.Pick, PickScopes.Save);
        h.MineFile(h.MemberId, "s.txt", "s");
        var ticket = (await PickAsync(h, "mail", "mine", h.Member, "/s.txt"))[0];
        var slot = await SlotAsync(h, "mail", "k.txt", 1, h.Member);
        // the consumer says none: nothing is given, nothing taken, nothing used up
        Assert.Equal(HttpStatusCode.NotFound, (await Redeem(h, key, ticket, sub: "")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Put(h, key, slot, Bytes("k"), sub: "")).Status);
        // a row without a subject (made before it was required) is taken by no subject either
        await h.Kit.Data.ExecAsync("update files_pick_tickets set hub_sub = null", CancellationToken.None);
        await h.Kit.Data.ExecAsync("update files_save_slots set hub_sub = null", CancellationToken.None);
        Assert.Equal(HttpStatusCode.NotFound, (await Redeem(h, key, ticket)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Redeem(h, key, ticket, sub: "")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Put(h, key, slot, Bytes("k"))).Status);
        Assert.False(File.Exists(Path.Combine(h.Mine(h.MemberId), "k.txt")));
        Assert.Equal(0, await h.CountAsync("select count(*) from files_pick_tickets where used_at is not null") + await h.CountAsync("select count(*) from files_save_slots where used_at is not null"));

        // a person without a subject is told to connect, sees nothing and gets neither a ticket nor a slot
        await h.Kit.Data.ExecAsync("update users set hub_sub = null where id = $1", CancellationToken.None, h.MemberId);
        foreach (var url in new[] { "/pick?app=mail&place=mine", "/pick?app=mail&source=drive", "/save?app=mail&size=1&place=mine" })
        {
            var page = (await h.GetAsync(url, h.Member)).Body;
            Assert.Contains("Connect your account with JulOS first", page);
            Assert.DoesNotContain("s.txt", page);
            Assert.DoesNotContain("type=\"checkbox\"", page);
            Assert.DoesNotContain("type=\"radio\"", page);
        }
        await h.Kit.Data.ExecAsync("delete from files_pick_tickets", CancellationToken.None);
        await h.Kit.Data.ExecAsync("delete from files_save_slots", CancellationToken.None);
        Assert.DoesNotContain("data-result", (await h.PostAsync("/pick?app=mail&place=mine", h.Member, ("p", "/s.txt"))).Body);
        Assert.DoesNotContain("data-result", (await h.PostAsync("/save?app=mail&size=1&place=mine&path=%2F", h.Member, ("name", "k.txt"), ("dest", "here"))).Body);
        Assert.Equal(0, await h.CountAsync("select count(*) from files_pick_tickets") + await h.CountAsync("select count(*) from files_save_slots"));
    }

    [Fact]
    public async Task No_answer_of_the_save_window_writes_the_file_name_into_an_address()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        await ConnectAsync(h, "Mail", PickScopes.Save);
        h.MineFile(h.MemberId, "Folder/x.txt", "x");
        // a name somebody still puts into the address is not passed on: not into a link, the form, the sign-in or the window of the sign-in
        const string url = "/save?app=mail&name=secret-bill.pdf&size=5&from=Mail&place=mine";
        var pages = new[]
        {
            await h.GetAsync(url, h.Member), await h.GetAsync(url + "&path=%2FFolder", h.Member), await h.GetAsync(url + "&cancel=1", h.Member),
            await Anonymous(h, url, "iframe"), await Anonymous(h, url, "document"),
            await h.PostFormAsync(url, h.Member, null, ("name", ""), ("dest", "here")),
        };
        foreach (var page in pages)
        {
            Assert.DoesNotContain("secret-bill", page.Body);
            Assert.DoesNotContain("secret-bill", page.Location ?? "");
            Assert.DoesNotContain("name%3Dsecret", page.Body + page.Location);
        }
        // and a name the page was posted with is in no address of the answer
        var posted = await h.PostFormAsync("/save?app=mail&size=5&place=mine&path=%2F", h.Member, null, ("name", "posted-name.pdf"), ("dest", "nonsense"));
        Assert.DoesNotContain("name=posted", posted.Body);
        Assert.DoesNotContain("posted-name.pdf&", posted.Body);
        Assert.Contains("data-save-name", pages[0].Body);
    }

    [Fact]
    public async Task An_empty_name_is_an_error_of_the_field_and_the_folder_stays()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        await ConnectAsync(h, "Mail", PickScopes.Save);
        h.MineFile(h.MemberId, "Folder/Inner/x.txt", "x");
        var page = await h.PostFormAsync("/save?app=mail&size=1&place=mine&path=%2FFolder", h.Member, null, ("name", "  "), ("dest", "new"), ("newdir", "Taxes"));
        Assert.DoesNotContain("data-result", page.Body);
        Assert.Contains("aria-invalid=\"true\"", page.Body);
        Assert.Contains("Inner", page.Body);                                            // still in the folder
        Assert.Contains("value=\"Taxes\"", page.Body);                                  // and what was chosen stays
        Assert.Contains("path=%2FFolder", page.Body);
        Assert.Equal(0, await h.CountAsync("select count(*) from files_save_slots"));
    }

    [Theory]
    [InlineData("update users set state = 'blocked' where id = $1")]
    [InlineData("delete from users where id = $1")]
    public async Task A_person_who_is_blocked_or_removed_after_choosing_gives_and_takes_nothing(string gone)
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        var (key, _, _) = await ConnectAsync(h, "Mail", PickScopes.Pick, PickScopes.Save);
        h.MineFile(h.MemberId, "g.txt", "gone");
        var ticket = (await PickAsync(h, "mail", "mine", h.Member, "/g.txt"))[0];
        var slot = await SlotAsync(h, "mail", "k.txt", 1, h.Member);
        await h.Kit.Data.ExecAsync(gone, CancellationToken.None, h.MemberId);

        var redeemed = await Redeem(h, key, ticket);
        Assert.Equal(HttpStatusCode.NotFound, redeemed.Status);
        Assert.DoesNotContain("gone", redeemed.Body);
        Assert.Equal(HttpStatusCode.NotFound, (await Put(h, key, slot, Bytes("k"))).Status);
        Assert.False(File.Exists(Path.Combine(h.Mine(h.MemberId), "k.txt")));
    }

    [Fact]
    public async Task A_key_without_the_scope_or_without_a_key_or_revoked_opens_nothing()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        var (saveOnly, _, _) = await ConnectAsync(h, "Notes", PickScopes.Save);
        var (revoked, revokedId, _) = await ConnectAsync(h, "Old", PickScopes.Pick);
        await h.Kit.Data.ExecAsync("update connected_apps set key_hash = null, revoked_at = now() where id = $1", CancellationToken.None, revokedId);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Redeem(h, saveOnly, "x")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Redeem(h, revoked, "x")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Redeem(h, null, "x")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Redeem(h, "cak_not-a-key", "x")).Status);
        // the other way round: a pick key cannot put a file into a slot
        var (pickOnly, _, _) = await ConnectAsync(h, "Mail", PickScopes.Pick);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Put(h, pickOnly, "x", Bytes("a"))).Status);
    }

    [Fact]
    public async Task A_root_place_cannot_be_picked_and_is_not_offered()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        await ConnectAsync(h, "Mail", PickScopes.Pick);
        h.HostFile("rootbox", "secret.txt", "root only");
        var page = await h.GetAsync("/pick?app=mail&place=rootbox", h.Member);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.DoesNotContain("rootbox", page.Body);
        Assert.DoesNotContain("secret.txt", page.Body);
        var posted = await h.PostFormAsync("/pick?app=mail&place=rootbox", h.Member, null, ("p", "/secret.txt"));
        Assert.DoesNotContain("data-result", posted.Body);
        Assert.Equal(0, await h.CountAsync("select count(*) from files_pick_tickets"));
    }

    [Fact]
    public async Task A_file_that_changed_after_it_was_chosen_is_not_given_and_a_limit_is_kept()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        var (key, _, _) = await ConnectAsync(h, "Mail", PickScopes.Pick);
        var path = h.MineFile(h.MemberId, "c.txt", "before");
        var changed = (await PickAsync(h, "mail", "mine", h.Member, "/c.txt"))[0];
        File.WriteAllText(path, "after, longer");
        var answer = await Redeem(h, key, changed);
        Assert.Equal(HttpStatusCode.Conflict, answer.Status);
        Assert.Equal("changed", J(answer).GetProperty("code").GetString());

        h.MineFile(h.MemberId, "big.txt", "0123456789");
        var big = (await PickAsync(h, "mail", "mine", h.Member, "/big.txt"))[0];
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Redeem(h, key, big, max: 5)).Status);
    }

    [Fact]
    public async Task What_the_app_does_not_accept_gets_no_ticket()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        await ConnectAsync(h, "Mail", PickScopes.Pick);
        h.MineFile(h.MemberId, "note.txt", "plain");
        var page = await h.PostFormAsync("/pick?app=mail&multiple=1&place=mine&accept=" + Uri.EscapeDataString("image/*"), h.Member, null, ("p", "/note.txt"));
        Assert.DoesNotContain("data-result", page.Body);
        Assert.Equal(0, await h.CountAsync("select count(*) from files_pick_tickets"));
        // one file when the app asked for one
        h.MineFile(h.MemberId, "b.txt", "b");
        var two = await h.PostFormAsync("/pick?app=mail&multiple=0&place=mine", h.Member, null, ("p", "/note.txt"), ("p", "/b.txt"));
        Assert.DoesNotContain("data-result", two.Body);
    }

    // ---- who may frame the windows ----

    [Fact]
    public async Task Only_the_origin_of_the_connected_app_may_frame_the_windows()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        var (_, _, mailOrigin) = await ConnectAsync(h, "Mail", PickScopes.Pick, PickScopes.Save);
        var (_, _, _) = await ConnectAsync(h, "Receipts", PickScopes.Pick);
        foreach (var url in new[] { "/pick?app=mail", "/save?app=mail&size=1" })
        {
            var ok = await h.GetAsync(url, h.Member);
            var csp = ok.Headers["Content-Security-Policy"];
            Assert.Contains("frame-ancestors " + mailOrigin + ";", csp + ";");
            Assert.DoesNotContain("example.com frame", csp);
            Assert.DoesNotContain("'none'", csp.Split(';').First(p => p.Trim().StartsWith("frame-ancestors")));
            Assert.False(ok.Headers.ContainsKey("X-Frame-Options"));
        }
        // an app that is not connected, one that does not hold the right and one that does not exist: nobody may frame, and the page says "not connected"
        foreach (var url in new[] { "/pick?app=nobody", "/save?app=receipts&size=1", "/pick?app=", "/pick" })
        {
            var refused = await h.GetAsync(url, h.Member);
            Assert.Contains("frame-ancestors 'none'", refused.Headers["Content-Security-Policy"]);
            Assert.Equal("DENY", refused.Headers["X-Frame-Options"]);
            Assert.Contains("not connected", refused.Body);
        }
        // without a session the frame is still the app's, and the page offers a window of its own (a frame on another site has no cookie)
        var anonymous = await h.AnonymousGetAsync("/pick?app=mail");
        Assert.Contains("frame-ancestors " + mailOrigin, anonymous.Headers["Content-Security-Policy"]);
        Assert.Contains("target=\"_blank\"", anonymous.Body);
        Assert.Contains("data-origin=\"" + mailOrigin + "\"", anonymous.Body);
    }

    /// <summary>The sources of <c>frame-ancestors</c> of an answer.</summary>
    private static string[] Ancestors(ExplorerHost.R r) =>
        r.Headers["Content-Security-Policy"].Split(';').Select(p => p.Trim()).Single(p => p.StartsWith("frame-ancestors ", StringComparison.Ordinal))["frame-ancestors ".Length..].Split(' ');

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Framing_is_the_app_and_what_base_allows_for_files_and_nobody_for_an_unknown_app(bool hub, bool platform)
    {
        await using var h = await (await ExplorerHost.StartAsync(configure: b => { if (platform) b.Configuration["MAT_FRAME_ANCESTORS"] = "https://platform.example.com"; })).LinkAsync();
        var (_, _, app) = await ConnectAsync(h, "Mail", PickScopes.Pick, PickScopes.Save);
        if (hub) await h.Kit.App.Services.GetRequiredService<HubSettingsStore>().SaveAsync("https://hub.example.com", "client-made-up", "secret-made-up", enabled: true);
        var wanted = new List<string> { app };
        if (hub) wanted.Add("https://hub.example.com");
        if (platform) wanted.InsertRange(0, ["'self'", "https://platform.example.com"]);          // base writes 'self' with the platform's list
        foreach (var url in new[] { "/pick?app=mail", "/pick?app=mail&source=drive", "/save?app=mail&size=1" })
        {
            Assert.Equal(wanted, Ancestors(await h.GetAsync(url, h.Member)));
            Assert.Equal(wanted, Ancestors(await h.AnonymousGetAsync(url)));
        }
        // a form that is shown again (the page is loaded after its post) says the same, once each
        Assert.Equal(wanted, Ancestors(await h.PostFormAsync("/save?app=mail&size=1&place=mine&path=%2F", h.Member, null, ("name", ""), ("dest", "here"))));
        foreach (var url in new[] { "/pick?app=nobody", "/save?app=nobody&size=1" })
        {
            var refused = await h.GetAsync(url, h.Member);
            Assert.Equal(["'none'"], Ancestors(refused));
            Assert.Equal("DENY", refused.Headers["X-Frame-Options"]);
        }
    }

    [Fact]
    public async Task Two_connections_of_one_name_are_trusted_by_neither()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        await ConnectAsync(h, "Mail", PickScopes.Pick);
        await ConnectAsync(h, "mail", PickScopes.Pick);
        var page = await h.GetAsync("/pick?app=mail", h.Member);
        Assert.Contains("frame-ancestors 'none'", page.Headers["Content-Security-Policy"]);
    }

    // ---- save ----

    [Fact]
    public async Task A_slot_refuses_more_bytes_than_were_announced_and_leaves_nothing()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        var (key, _, _) = await ConnectAsync(h, "Mail", PickScopes.Save);
        // announced 5: a longer Content-Length is refused before a byte is read
        var slot = await SlotAsync(h, "mail", "five.txt", 5, h.Member);
        var tooLong = await Put(h, key, slot, Bytes("0123456789"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLong.Status);
        Assert.Equal("too_large", J(tooLong).GetProperty("code").GetString());
        // the slot is used up by the refusal: it works once
        Assert.Equal(HttpStatusCode.NotFound, (await Put(h, key, slot, Bytes("1234"))).Status);
        // a body that does not say its length is cut at the announced size, and no half file stays
        var second = await SlotAsync(h, "mail", "five.txt", 5, h.Member);
        var streamed = await Put(h, key, second, new Unsized(Encoding.UTF8.GetBytes("0123456789")));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, streamed.Status);
        Assert.Empty(Directory.GetFiles(h.Mine(h.MemberId)));
        // exactly the announced size is fine
        var third = await SlotAsync(h, "mail", "five.txt", 5, h.Member);
        var ok = await Put(h, key, third, Bytes("12345"));
        Assert.Equal(HttpStatusCode.OK, ok.Status);
        Assert.Equal("12345", File.ReadAllText(Path.Combine(h.Mine(h.MemberId), "five.txt")));
    }

    [Fact]
    public async Task A_name_that_exists_gets_a_number_and_nothing_is_overwritten()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        var (key, _, _) = await ConnectAsync(h, "Mail", PickScopes.Save);
        h.MineFile(h.MemberId, "bill.pdf", "old");
        var first = await Put(h, key, await SlotAsync(h, "mail", "bill.pdf", 3, h.Member), Bytes("new"));
        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal("bill (2).pdf", J(first).GetProperty("name").GetString());
        Assert.Equal("/bill (2).pdf", J(first).GetProperty("path").GetString());
        Assert.Equal("mine", J(first).GetProperty("place").GetString());
        Assert.StartsWith("http://localhost/files/entry?place=mine&path=", J(first).GetProperty("link").GetString());
        var second = await Put(h, key, await SlotAsync(h, "mail", "bill.pdf", 4, h.Member), Bytes("newr"));
        Assert.Equal("bill (3).pdf", J(second).GetProperty("name").GetString());
        Assert.Equal("old", File.ReadAllText(Path.Combine(h.Mine(h.MemberId), "bill.pdf")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(h.Mine(h.MemberId), "bill (2).pdf")));
        Assert.Equal("bill (2)", StoreSave.Numbered("bill", 2)[..8]);
        Assert.Equal(".env (2)", StoreSave.Numbered(".env", 2));
    }

    [Fact]
    public async Task The_link_of_a_saved_file_is_at_the_address_of_files_when_one_is_set()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        var (key, _, _) = await ConnectAsync(h, "Mail", PickScopes.Save);
        h.Kit.App.Services.GetRequiredService<PasskeySite>().Apply("\"https://files.example.com\"");
        var saved = await Put(h, key, await SlotAsync(h, "mail", "l.txt", 1, h.Member), Bytes("l"));
        Assert.StartsWith("https://files.example.com/files/entry?place=mine&path=", J(saved).GetProperty("link").GetString());
    }

    [Fact]
    public async Task Of_two_at_the_same_moment_one_redeem_and_one_save_wins()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        var (key, _, _) = await ConnectAsync(h, "Mail", PickScopes.Pick, PickScopes.Save);
        h.MineFile(h.MemberId, "once.txt", "once");
        for (var round = 0; round < 5; round++)
        {
            var ticket = (await PickAsync(h, "mail", "mine", h.Member, "/once.txt"))[0];
            var redeemed = await Task.WhenAll(Task.Run(() => Redeem(h, key, ticket)), Task.Run(() => Redeem(h, key, ticket)));
            Assert.Equal([HttpStatusCode.OK, HttpStatusCode.NotFound], redeemed.Select(r => r.Status).Order());
            var slot = await SlotAsync(h, "mail", $"r{round}.txt", 1, h.Member);
            var saved = await Task.WhenAll(Task.Run(() => Put(h, key, slot, Bytes("1"))), Task.Run(() => Put(h, key, slot, Bytes("2"))));
            Assert.Equal([HttpStatusCode.OK, HttpStatusCode.NotFound], saved.Select(r => r.Status).Order());
        }
        Assert.Equal(6, Directory.GetFiles(h.Mine(h.MemberId)).Length);          // once.txt and one file a round, never two of one slot
    }

    [Fact]
    public async Task The_suggested_and_the_new_folder_are_made_when_the_file_arrives_not_before()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        var (key, _, _) = await ConnectAsync(h, "Mail", PickScopes.Save);
        var suggested = await SlotAsync(h, "mail", "a.txt", 1, h.Member, dest: "suggest", suggest: "From Mail");
        Assert.False(Directory.Exists(Path.Combine(h.Mine(h.MemberId), "From Mail")));
        var saved = await Put(h, key, suggested, Bytes("a"));
        Assert.Equal("/From Mail/a.txt", J(saved).GetProperty("path").GetString());
        Assert.True(File.Exists(Path.Combine(h.Mine(h.MemberId), "From Mail", "a.txt")));
        var fresh = await SlotAsync(h, "mail", "b.txt", 1, h.Member, dest: "new", newdir: "Taxes");
        Assert.Equal("/Taxes/b.txt", J(await Put(h, key, fresh, Bytes("b"))).GetProperty("path").GetString());
        // a name that is no name is no slot
        var bad = await h.PostFormAsync("/save?app=mail&size=1&place=mine&path=%2F", h.Member, null, ("name", "a.txt"), ("dest", "new"), ("newdir", "../x"));
        Assert.DoesNotContain("data-result", bad.Body);
    }

    [Fact]
    public async Task A_slot_belongs_to_the_app_and_a_root_place_is_no_place_to_save()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        var (mail, _, _) = await ConnectAsync(h, "Mail", PickScopes.Save);
        var (other, _, _) = await ConnectAsync(h, "Receipts", PickScopes.Save);
        var slot = await SlotAsync(h, "mail", "x.txt", 1, h.Member);
        Assert.Equal(HttpStatusCode.NotFound, (await Put(h, other, slot, Bytes("x"))).Status);
        Assert.Equal(HttpStatusCode.OK, (await Put(h, mail, slot, Bytes("x"))).Status);
        await h.WriteOnAsync();
        var root = await h.PostFormAsync("/save?app=mail&size=1&place=rootbox&path=%2F", h.Member, null, ("name", "x.txt"), ("dest", "here"));
        Assert.DoesNotContain("data-result", root.Body);
        Assert.Equal(1, await h.CountAsync("select count(*) from files_save_slots"));
    }

    // ---- the history and the sweep ----

    [Fact]
    public async Task The_history_says_which_app_got_a_file_and_which_one_saved_one()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        var (pick, _, _) = await ConnectAsync(h, "Mail", PickScopes.Pick, PickScopes.Save);
        h.MineFile(h.MemberId, "h.txt", "history");
        var ticket = (await PickAsync(h, "mail", "mine", h.Member, "/h.txt"))[0];
        Assert.Equal(HttpStatusCode.OK, (await Redeem(h, pick, ticket)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Put(h, pick, await SlotAsync(h, "mail", "k.txt", 1, h.Member), Bytes("k"))).Status);
        Assert.Equal(1, await h.CountAsync("select count(*) from files_audit where user_id = $1 and action = 'give' and result = 'started' and detail = 'mail' and path = '/h.txt'", h.MemberId));
        Assert.Equal(1, await h.CountAsync("select count(*) from files_audit where user_id = $1 and action = 'give' and result = 'ok' and detail = 'mail' and path = '/h.txt'", h.MemberId));
        Assert.Equal(1, await h.CountAsync("select count(*) from files_audit where user_id = $1 and action = 'keep' and result = 'ok' and detail = 'mail' and path = '/k.txt'", h.MemberId));
        // and the person reads it in words
        var history = await h.GetAsync("/files/history", h.Member);
        Assert.Contains("Given to", history.Body);
        Assert.Contains("Saved from", history.Body);
    }

    [Fact]
    public async Task The_sweep_removes_what_ran_out_and_keeps_the_rest()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        await ConnectAsync(h, "Mail", PickScopes.Pick, PickScopes.Save);
        h.MineFile(h.MemberId, "s.txt", "sweep");
        await PickAsync(h, "mail", "mine", h.Member, "/s.txt");
        await SlotAsync(h, "mail", "t.txt", 1, h.Member);
        Assert.Equal(0, await PickStore.SweepAsync(h.Kit.Data, DateTimeOffset.UtcNow, CancellationToken.None));
        Assert.Equal(2, await PickStore.SweepAsync(h.Kit.Data, DateTimeOffset.UtcNow.AddMinutes(11), CancellationToken.None));
        Assert.Equal(0, await h.CountAsync("select count(*) from files_pick_tickets") + await h.CountAsync("select count(*) from files_save_slots"));
    }

    [Fact]
    public async Task The_type_comes_from_the_bytes_and_the_ending_counts_only_when_they_say_nothing()
    {
        await using var h = await (await ExplorerHost.StartAsync()).LinkAsync();
        await ConnectAsync(h, "Mail", PickScopes.Pick);
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 };
        File.WriteAllBytes(h.MineFile(h.MemberId, "picture.pdf", ""), png);
        h.MineFile(h.MemberId, "scan", "%PDF-1.7 made up");
        h.MineFile(h.MemberId, "notes.txt", "just words");
        async Task<bool> Given(string accept, string path) =>
            (await h.PostFormAsync("/pick?app=mail&place=mine&accept=" + Uri.EscapeDataString(accept), h.Member, null, ("p", path))).Body.Contains("data-result", StringComparison.Ordinal);

        foreach (var pdf in new[] { "application/pdf", ".pdf" })
        {
            Assert.False(await Given(pdf, "/picture.pdf"), "a renamed picture passed for " + pdf);
            Assert.True(await Given(pdf, "/scan"), "a PDF without an ending did not pass for " + pdf);
            Assert.False(await Given(pdf, "/notes.txt"));
        }
        Assert.True(await Given("image/*", "/picture.pdf"));
        Assert.True(await Given(".txt", "/notes.txt"));
        Assert.True(await Given("text/plain", "/notes.txt"));
    }

    [Theory]
    // bytes of a picture or a PDF decide alone
    [InlineData(".pdf", "a.pdf", "image/png", false)]
    [InlineData(".png", "a.png", "application/pdf", false)]
    [InlineData("application/pdf", "a", "application/pdf", true)]
    // containers: the ending names the kind inside a ZIP or a text, never another one
    [InlineData(".docx", "a.docx", "application/zip", true)]
    [InlineData(".csv", "a.csv", "text/plain", true)]
    [InlineData("text/csv", "a.csv", "text/plain", true)]
    [InlineData(".ics", "a.ics", "text/plain", true)]
    [InlineData(".pdf", "a.pdf", "text/plain", false)]
    [InlineData(".docx", "a.docx", "text/plain", false)]
    [InlineData(".csv", "a.csv", "application/zip", false)]
    // the bytes say nothing: the ending counts, but not for a type the bytes would have told
    [InlineData(".doc", "a.doc", "application/octet-stream", true)]
    [InlineData("image/*", "a.heic", "application/octet-stream", true)]
    [InlineData(".pdf", "a.pdf", "application/octet-stream", false)]
    [InlineData("image/png", "a.png", "application/octet-stream", false)]
    [InlineData(".txt", "a.txt", "application/octet-stream", false)]
    public void What_passes_the_accept_list(string accept, string name, string sniffed, bool passes) => Assert.Equal(passes, PickAccept.Allows(PickAccept.Parse(accept), name, sniffed));

    [Fact]
    public void The_accept_list_is_read_strictly()
    {
        var accept = PickAccept.Parse("image/*, application/pdf,bad,text/,*/x, IMAGE/PNG");
        Assert.Equal(["image/*", "application/pdf", "image/png"], accept);
        Assert.True(PickAccept.Allows(accept, "scan.pdf", "application/pdf"));
        Assert.True(PickAccept.Allows(accept, "photo", "image/jpeg"));
        Assert.False(PickAccept.Allows(accept, "notes.txt", "text/plain"));
        Assert.True(PickAccept.Allows([], "anything", "application/octet-stream"));
    }
}
