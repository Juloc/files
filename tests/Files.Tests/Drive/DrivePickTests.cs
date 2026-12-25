using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using Files.Drive;
using Files.Pick;
using Files.Tests.Explorer;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Drive;

/// <summary>
/// <c>/pick?source=drive</c> and the connect window (decisions 78 and 79): the three states; a ticket of a Drive file is redeemed with the right bytes and length, also for an exported document; a file that changed is 409; the connect finishes through
/// base's doors with the made-up Google.
/// </summary>
public sealed class DrivePickTests
{
    private static int _origin;

    private static async Task<string> ConnectAppAsync(DriveWorld w)
    {
        var key = ConnectRules.NewKey();
        var origin = $"https://drive-app{Interlocked.Increment(ref _origin)}.example.com";
        await w.Host.Kit.Data.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at) values ($1, $2, 'mail', $3, $4, $5, now())",
            CancellationToken.None, Guid.NewGuid(), origin, origin + "/connect/back", new[] { PickScopes.Pick }, ConnectRules.Hash(key));
        return key;
    }

    private const string Pick = "/pick?app=mail&multiple=1&source=drive";

    private static async Task<JsonElement[]> PickAsync(DriveWorld w, string url, params string[] paths)
    {
        var page = await w.Host.PostFormAsync(url, w.Host.Member, null, paths.Select(p => ("p", p)).ToArray());
        var m = Regex.Match(page.Body, "data-result=\"([^\"]*)\"");
        Assert.True(m.Success, "the page holds no result: " + page.Body);
        return [.. JsonDocument.Parse(WebUtility.HtmlDecode(m.Groups[1].Value)).RootElement.GetProperty("files").EnumerateArray()];
    }

    private static Task<ExplorerHost.R> Redeem(DriveWorld w, string key, JsonElement file, long? max = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/files/v1/pick/redeem") { Content = new StringContent(JsonSerializer.Serialize(new { ticket = file.GetProperty("ticket").GetString(), sub = ExplorerHost.SubOf(w.Host.MemberId) }), Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
        if (max is { } m) request.Headers.Add("X-Max-Bytes", m.ToString());
        return w.Host.SendAsync(request);
    }

    [Fact]
    public async Task The_three_states_and_without_the_source_there_is_no_drive()
    {
        await using var w = await DriveWorld.StartAsync();
        await ConnectAppAsync(w);

        // (a) no Google client: said in words, the link to the settings for an administrator only
        var member = (await w.Host.GetAsync(Pick, w.Host.Member)).Body;
        Assert.Contains("Google Drive is not set up yet.", member);
        Assert.DoesNotContain("/settings/outside", member);
        Assert.DoesNotContain("/drive/connect", member);
        Assert.Contains("href=\"/settings/outside\"", (await w.Host.GetAsync(Pick, w.Host.Admin)).Body);

        // (b) a client, this person not connected: one button that opens the connect in a window of its own
        await w.SetClientAsync();
        var connect = (await w.Host.GetAsync(Pick, w.Host.Member)).Body;
        Assert.Contains("href=\"/drive/connect?go=1\"", connect);
        Assert.Contains("Connect Google", connect);
        Assert.Contains("data-drive=\"connect\"", connect);
        Assert.DoesNotContain("type=\"checkbox\"", connect);
        Assert.Empty(w.Drive.Seen);

        // (c) connected: folders and files, no other places, no thumbnails
        await w.ConnectAsync(w.Host.MemberId, "ann", "at-ann");
        w.Drive.Add("ann", "FoldAAAAAA01", "Album", FakeDrive.Folder);
        w.Drive.Add("ann", "PicAAAAAAA01", "pic.png", "image/png", "made up");
        w.Drive.Add("ann", "DocAAAAAA001", "Plan", FakeDrive.Document, "body");
        w.Host.MineFile(w.Host.MemberId, "local.txt", "mine");
        var files = (await w.Host.GetAsync(Pick, w.Host.Member)).Body;
        Assert.Contains("Album", files);
        Assert.Contains("Plan.pdf", files);
        Assert.Contains("value=\"/pic.png\"", files);
        Assert.Contains("source=drive", files);
        Assert.DoesNotContain("local.txt", files);
        Assert.DoesNotContain("place=mine", files);
        Assert.DoesNotContain("/api/files/thumb", files);
        Assert.DoesNotContain("-1 B", files);
        Assert.DoesNotContain("data-drive", files);

        // without the source the place drive is left out, also when the address names it
        var plain = (await w.Host.GetAsync("/pick?app=mail&place=drive", w.Host.Member)).Body;
        Assert.Contains("local.txt", plain);
        Assert.DoesNotContain("Google Drive", plain);
        Assert.DoesNotContain("Plan.pdf", plain);

        // an ended grant is state (b) again
        await w.Host.Kit.Data.ExecAsync("update outside_accounts set state = 'needs_reconnect' where user_id = $1", CancellationToken.None, w.Host.MemberId);
        Assert.Contains("data-drive=\"connect\"", (await w.Host.GetAsync(Pick, w.Host.Member)).Body);
    }

    [Fact]
    public async Task A_ticket_of_a_drive_file_gives_the_bytes_and_the_length_also_of_an_export()
    {
        await using var w = await DriveWorld.StartAsync();
        var key = await ConnectAppAsync(w);
        await w.ConnectAsync(w.Host.MemberId, "ann", "at-ann");
        w.Drive.Add("ann", "FileAAAAAA01", "a.txt", "text/plain", "plain bytes");
        var doc = w.Drive.Add("ann", "DocAAAAAA001", "Plan", FakeDrive.Document, "doc body");
        var pdf = FakeDrive.Pdf(doc);

        var picked = await PickAsync(w, Pick, "/a.txt", "/Plan.pdf");
        // the consumer hears real names, sizes and types, never -1
        Assert.Equal(("a.txt", 11L, "text/plain"), (picked[0].GetProperty("name").GetString(), picked[0].GetProperty("size").GetInt64(), picked[0].GetProperty("type").GetString()));
        Assert.Equal(("Plan.pdf", (long)pdf.Length, "application/pdf"), (picked[1].GetProperty("name").GetString(), picked[1].GetProperty("size").GetInt64(), picked[1].GetProperty("type").GetString()));

        var plain = await Redeem(w, key, picked[0]);
        Assert.Equal((HttpStatusCode.OK, "plain bytes", "11"), (plain.Status, plain.Body, plain.Headers["Content-Length"]));
        var export = await Redeem(w, key, picked[1]);
        Assert.Equal(HttpStatusCode.OK, export.Status);
        Assert.Equal(pdf, export.Bytes);
        Assert.Equal(pdf.Length.ToString(), export.Headers["Content-Length"]);
        Assert.Equal("UTF-8''Plan.pdf", export.Headers["X-File-Name"]);

        // the consumer's limit holds for an export too
        var again = await PickAsync(w, Pick, "/Plan.pdf");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Redeem(w, key, again[0], max: pdf.Length - 1)).Status);

        // the explorer's download and preview announce the same length
        var download = await w.Host.GetAsync("/api/files/download?place=drive&path=%2FPlan.pdf", w.Host.Member);
        Assert.Equal((HttpStatusCode.OK, pdf.Length.ToString()), (download.Status, download.Headers["Content-Length"]));
        Assert.Equal(pdf, download.Bytes);
        var preview = await w.Host.GetAsync("/api/files/preview?place=drive&path=%2FPlan.pdf", w.Host.Member);
        Assert.Equal((HttpStatusCode.OK, pdf.Length.ToString()), (preview.Status, preview.Headers["Content-Length"]));
        Assert.Equal(pdf, preview.Bytes);
    }

    [Fact]
    public async Task A_drive_file_that_changed_after_it_was_chosen_is_409_changed()
    {
        await using var w = await DriveWorld.StartAsync();
        var key = await ConnectAppAsync(w);
        await w.ConnectAsync(w.Host.MemberId, "ann", "at-ann");
        var file = w.Drive.Add("ann", "FileAAAAAA01", "a.txt", "text/plain", "before");
        var doc = w.Drive.Add("ann", "DocAAAAAA001", "Plan", FakeDrive.Document, "body");
        var picked = await PickAsync(w, Pick, "/a.txt", "/Plan.pdf");
        file.Content = "after, longer"u8.ToArray();
        doc.Modified = "2026-12-21T10:00:00.000Z";          // a document has no size: its time says it
        foreach (var one in picked)
        {
            var answer = await Redeem(w, key, one);
            Assert.Equal(HttpStatusCode.Conflict, answer.Status);
            Assert.Contains("\"changed\"", answer.Body);
        }
    }

    [Fact]
    public async Task Another_file_behind_the_same_path_is_changed_and_is_not_given()
    {
        await using var w = await DriveWorld.StartAsync();
        var key = await ConnectAppAsync(w);
        await w.ConnectAsync(w.Host.MemberId, "ann", "at-ann");
        var chosen = w.Drive.Add("ann", "FileAAAAAA01", "a.txt", "text/plain", "chosen one");
        var picked = (await PickAsync(w, Pick, "/a.txt"))[0];
        Assert.Equal("FileAAAAAA01", await w.Host.Kit.Data.ScalarAsync<string>("select file_id from files_pick_tickets limit 1", CancellationToken.None));
        // the chosen file is renamed and another of the same size and time takes its name
        chosen.Name = "old.txt";
        w.Drive.Add("ann", "FileBBBBBB02", "a.txt", "text/plain", "other  one");
        var answer = await Redeem(w, key, picked);
        Assert.Equal(HttpStatusCode.Conflict, answer.Status);
        Assert.Contains("\"changed\"", answer.Body);
        Assert.DoesNotContain("other", answer.Body);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_part_of_a_file_is_asked_of_google_as_a_range(bool ignored)
    {
        await using var w = await DriveWorld.StartAsync();
        await w.ConnectAsync(w.Host.MemberId, "ann", "at-ann");
        w.Drive.Add("ann", "FileAAAAAA01", "a.pdf", "application/pdf", "%PDF-1.7 0123456789");
        w.Drive.Add("ann", "DocAAAAAA001", "Plan", FakeDrive.Document, "body");
        w.Drive.IgnoreRange = ignored;
        Task<ExplorerHost.R> Part(string path, string range) => w.Host.GetAsync("/api/files/preview?place=drive&path=" + path, w.Host.Member, ("Range", range));

        var part = await Part("%2Fa.pdf", "bytes=9-12");
        Assert.Equal((HttpStatusCode.PartialContent, "0123", "bytes 9-12/19"), (part.Status, part.Body, part.Headers["Content-Range"]));
        Assert.Equal(["bytes=9-12"], w.Drive.Ranges);
        // an exported document has no range: it is made whole and cut here
        var export = await Part("%2FPlan.pdf", "bytes=1-3");
        Assert.Equal((HttpStatusCode.PartialContent, "PDF"), (export.Status, export.Body));
        Assert.Single(w.Drive.Ranges);
    }

    [Fact]
    public async Task A_slow_export_leaves_the_ticket_usable_and_of_two_at_once_one_wins()
    {
        await using var w = await DriveWorld.StartAsync(s => s.AddSingleton(new PickLimits { Open = TimeSpan.FromSeconds(1) }));
        var key = await ConnectAppAsync(w);
        await w.ConnectAsync(w.Host.MemberId, "ann", "at-ann");
        var doc = w.Drive.Add("ann", "DocAAAAAA001", "Plan", FakeDrive.Document, "body");
        var picked = (await PickAsync(w, Pick, "/Plan.pdf"))[0];

        w.Drive.ExportDelay = TimeSpan.FromSeconds(30);
        var slow = await Redeem(w, key, picked);
        Assert.Equal(HttpStatusCode.GatewayTimeout, slow.Status);
        Assert.Contains("\"timeout\"", slow.Body);
        Assert.Equal(0, await w.Host.CountAsync("select count(*) from files_pick_tickets where used_at is not null"));
        Assert.Equal(0, await w.Host.CountAsync("select count(*) from files_audit where action = 'give' and result = 'started'"));

        w.Drive.ExportDelay = TimeSpan.FromMilliseconds(100);          // both are exporting when the first takes the ticket
        var both = await Task.WhenAll(Task.Run(() => Redeem(w, key, picked)), Task.Run(() => Redeem(w, key, picked)));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.NotFound], both.Select(r => r.Status).Order());
        Assert.Equal(FakeDrive.Pdf(doc), both.Single(r => r.Status == HttpStatusCode.OK).Bytes);
        Assert.DoesNotContain("%PDF", both.Single(r => r.Status == HttpStatusCode.NotFound).Body);
    }

    [Fact]
    public async Task At_most_ten_google_documents_at_once_and_two_exports_of_a_person_at_the_same_time()
    {
        await using var w = await DriveWorld.StartAsync();
        await ConnectAppAsync(w);
        await w.ConnectAsync(w.Host.MemberId, "ann", "at-ann");
        for (var i = 0; i < 11; i++) w.Drive.Add("ann", $"DocAAAAAA{i:000}", $"D{i}", FakeDrive.Document, "x");
        var paths = Enumerable.Range(0, 11).Select(i => ("p", $"/D{i}.pdf")).ToArray();
        var tooMany = await w.Host.PostFormAsync(Pick, w.Host.Member, null, paths);
        Assert.DoesNotContain("data-result", tooMany.Body);
        Assert.Contains("At most 10 Google documents at once.", tooMany.Body);
        Assert.DoesNotContain(w.Drive.Seen, r => r.Url.AbsolutePath.EndsWith("/export", StringComparison.Ordinal));
        Assert.Contains("data-result", (await w.Host.PostFormAsync(Pick, w.Host.Member, null, paths[..10])).Body);

        w.Drive.ExportDelay = TimeSpan.FromSeconds(1);
        var sessions = Enumerable.Range(0, 3).Select(_ => w.Session(w.Host.MemberId, "ann")).ToArray();
        foreach (var s in sessions) Assert.NotNull(await s.StatAsync("/D0.pdf", false, CancellationToken.None));
        var first = sessions[0].OpenReadAsync("/D0.pdf", CancellationToken.None);
        var second = sessions[1].OpenReadAsync("/D0.pdf", CancellationToken.None);
        await Task.Delay(200);
        Assert.Equal("busy", (await Assert.ThrowsAsync<Files.Explorer.FileRuleException>(() => sessions[2].OpenReadAsync("/D0.pdf", CancellationToken.None))).Code);
        await using (await first) await using (await second) { }
        await using var after = await sessions[2].OpenReadAsync("/D0.pdf", CancellationToken.None);
    }

    [Fact]
    public async Task A_Drive_that_is_off_in_the_Google_project_is_said_as_that_and_the_way_is_there()
    {
        await using var w = await DriveWorld.StartAsync();
        var h = w.Host;
        await w.SetClientAsync();
        w.Google.ApiOff = true;
        w.Google.Next.Enqueue("at-fresh");
        async Task<string> Finish(string who)
        {
            var start = (await h.GetAsync("/drive/connect?go=1", who)).Body;
            var token = WebUtility.HtmlDecode(Regex.Match(start, "name=\"_token\"[^>]*value=\"([^\"]*)\"").Groups[1].Value);
            var request = new HttpRequestMessage(HttpMethod.Post, "/outside/google/connect") { Content = new FormUrlEncodedContent([new("_token", token)]) };
            request.Headers.Add("Cookie", ExplorerHost.Cookie(who));
            request.Headers.Add("Origin", "http://localhost");
            var begun = await h.SendAsync(request);
            var go = new Uri(WebUtility.HtmlDecode(Regex.Match(begun.Body, "url=([^\"]+)\"").Groups[1].Value));
            var back = new HttpRequestMessage(HttpMethod.Get, "/outside/google/callback?code=code-made-up&state=" + System.Web.HttpUtility.ParseQueryString(go.Query)["state"]);
            back.Headers.Add("Cookie", begun.Headers["Set-Cookie"].Split(';')[0]);
            await h.SendAsync(back);
            return (await h.GetAsync("/drive/connect?outside=google&result=ready", who)).Body;
        }
        var admin = await Finish(h.Admin);
        Assert.Contains("is still turned off in your Google project", admin);
        Assert.Contains("console.cloud.google.com", admin);
        Assert.Contains("123456789012", admin);
        Assert.Contains("Try again", admin);
        Assert.DoesNotContain("did not say which account", admin);
        Assert.Equal(0, await h.CountAsync("select count(*) from outside_accounts where provider = 'google' and user_id is not null"));
        // who may not set it up is told to ask, without the address and the project
        w.Google.Next.Enqueue("at-fresh-2");
        var member = await Finish(h.Member);
        Assert.Contains("is still turned off in your Google project", member);
        Assert.DoesNotContain("123456789012", member);
    }

    [Fact]
    public async Task The_connect_window_starts_finishes_through_bases_doors_and_tells_the_frames()
    {
        await using var w = await DriveWorld.StartAsync();
        var h = w.Host;
        var anonymous = await h.AnonymousGetAsync("/drive/connect");
        Assert.Equal(HttpStatusCode.SeeOther, anonymous.Status);
        Assert.Equal("/sign-in?next=" + Uri.EscapeDataString("/drive/connect"), anonymous.Location);

        var none = (await h.GetAsync("/drive/connect", h.Member)).Body;
        // base says what is missing and gives the one key to who may (decisions 1054 and 1058 of the base); a member is told to ask
        Assert.DoesNotContain("/outside/google/connect", none);
        Assert.DoesNotContain("href=\"/settings/outside", none);
        Assert.Contains("href=\"/settings/outside/google/", (await h.GetAsync("/drive/connect", h.Admin)).Body);

        await w.SetClientAsync();
        // a page of the settings with its key: only the press on "connect" elsewhere (go=1) goes on to Google by itself
        var offer = (await h.GetAsync("/drive/connect", h.Member)).Body;
        Assert.DoesNotContain("<b-autostart", offer);
        Assert.Contains("action=\"/outside/google/connect\"", offer);
        Assert.Contains("href=\"/files/history\"", offer);          // the menu of the settings stands beside it
        var start = (await h.GetAsync("/drive/connect?go=1", h.Member)).Body;
        Assert.Contains("<b-autostart", start);
        Assert.Contains("action=\"/outside/google/connect\"", start);
        Assert.DoesNotContain("<b-autostart", (await h.GetAsync("/drive/connect?outside=google&result=denied", h.Member)).Body);
        Assert.Contains("declined", (await h.GetAsync("/drive/connect?outside=google&result=denied", h.Member)).Body);
        Assert.Contains("could not be connected", (await h.GetAsync("/drive/connect?outside=google&result=failed", h.Member)).Body);
        Assert.DoesNotContain("could not be connected", (await h.GetAsync("/drive/connect?outside=google&result=noclient", h.Member)).Body);
        // "ready" without a flow of this session connects nothing
        Assert.DoesNotContain("data-drive-done", (await h.GetAsync("/drive/connect?outside=google&result=ready", h.Member)).Body);

        var token = WebUtility.HtmlDecode(Regex.Match(start, "name=\"_token\"[^>]*value=\"([^\"]*)\"").Groups[1].Value);
        var request = new HttpRequestMessage(HttpMethod.Post, "/outside/google/connect") { Content = new FormUrlEncodedContent([new("_token", token)]) };
        request.Headers.Add("Cookie", ExplorerHost.Cookie(h.Member));
        request.Headers.Add("Origin", "http://localhost");
        var begun = await h.SendAsync(request);
        var go = new Uri(WebUtility.HtmlDecode(Regex.Match(begun.Body, "url=([^\"]+)\"").Groups[1].Value));
        Assert.Equal("accounts.google.com", go.Host);
        var query = System.Web.HttpUtility.ParseQueryString(go.Query);
        Assert.Equal((DriveGoogle.Scope, "false"), (query["scope"], query["include_granted_scopes"]));

        var back = new HttpRequestMessage(HttpMethod.Get, "/outside/google/callback?code=code-made-up&state=" + query["state"]);
        back.Headers.Add("Cookie", begun.Headers["Set-Cookie"].Split(';')[0]);
        Assert.Contains("/drive/connect?outside=google&amp;result=ready", (await h.SendAsync(back)).Body);
        w.Google.Next.Enqueue("at-fresh");          // the exchange of the code
        w.Google.Account = "account-made-up";
        var done = (await h.GetAsync("/drive/connect?outside=google&result=ready", h.Member)).Body;
        Assert.Contains("data-drive-done", done);
        Assert.Contains("DriveConnectPage.js", done);
        Assert.Equal(1, await h.CountAsync("select count(*) from outside_accounts where user_id = $1 and provider = 'google' and state = 'connected'", h.MemberId));
        Assert.Contains("data-drive-done", (await h.GetAsync("/drive/connect?outside=google&result=ready", h.Member)).Body);          // loaded again
        // connected: which account it is, again or away, and the window does not close itself
        var managed = (await h.GetAsync("/drive/connect", h.Member)).Body;
        Assert.Contains("data-drive-done=\"stay\"", managed);
        Assert.Contains("account-made-up@example.com", managed);
        Assert.Contains("Disconnect<", managed);
        Assert.DoesNotContain("Connect again", managed);          // offered only where the connection ended
        Assert.Contains("Disconnecting changes nothing in your Google Drive.", managed);
        Assert.DoesNotContain("<b-autostart", managed);
    }

    [Fact]
    public async Task A_disconnect_ends_the_place_the_kept_folders_and_the_open_tickets_of_that_person_only()
    {
        await using var w = await DriveWorld.StartAsync();
        var h = w.Host;
        var key = await ConnectAppAsync(w);
        await w.ConnectAsync(h.MemberId, "ann", "at-ann");
        await w.ConnectAsync(h.AdminId, "bob", "at-bob");
        w.Drive.Add("ann", "FileAAAAAA01", "a.txt", "text/plain", "ann's");
        w.Drive.Add("bob", "FileBBBBBB01", "b.txt", "text/plain", "bob's");
        var anns = (await PickAsync(w, Pick, "/a.txt"))[0];
        var bobsPage = await h.PostFormAsync(Pick, h.Admin, null, ("p", "/b.txt"));
        var bobs = JsonDocument.Parse(WebUtility.HtmlDecode(Regex.Match(bobsPage.Body, "data-result=\"([^\"]*)\"").Groups[1].Value)).RootElement.GetProperty("files")[0];
        var cache = w.Get<DriveCache>();
        Assert.NotNull(cache.Find(h.MemberId, "ann", "root"));

        var posted = await h.PostFormAsync("/drive/connect", h.Member, null, ("do", "disconnect"), ("account", w.ConnectionOf(h.MemberId).ToString()));
        Assert.Equal(HttpStatusCode.SeeOther, posted.Status);
        var after = (await h.GetAsync(posted.Location!, h.Member)).Body;
        Assert.Contains("Google Drive is disconnected.", after);
        Assert.DoesNotContain("<b-autostart", after);

        Assert.Null(cache.Find(h.MemberId, "ann", "root"));
        Assert.NotNull(cache.Find(h.AdminId, "bob", "root"));
        Assert.DoesNotContain("\"drive-", (await h.GetAsync("/api/files/places", h.Member)).Body);
        Assert.Contains("\"drive-", (await h.GetAsync("/api/files/places", h.Admin)).Body);
        Assert.Equal(HttpStatusCode.NotFound, (await Redeem(w, key, anns)).Status);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/files/v1/pick/redeem") { Content = new StringContent(JsonSerializer.Serialize(new { ticket = bobs.GetProperty("ticket").GetString(), sub = ExplorerHost.SubOf(h.AdminId) }), Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
        Assert.Equal("bob's", (await h.SendAsync(request)).Body);
    }
}
