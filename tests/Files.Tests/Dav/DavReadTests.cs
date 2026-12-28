using System.Net;
using System.Text;
using System.Xml.Linq;
using Base.Data;
using Base.Web;
using Files.Dav;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Dav;

/// <summary>Step 1 of docs/PLAN-DRIVE.md: the key, OPTIONS, PROPFIND, GET and HEAD.</summary>
public sealed class DavReadTests
{
    private static readonly XNamespace D = "DAV:";

    private static string[] Hrefs(string body) => [.. XDocument.Parse(body).Descendants(D + "href").Select(e => e.Value)];

    [Fact]
    public async Task Only_a_right_key_of_the_drive_over_https_gets_in()
    {
        await using var k = await DavKit.StartAsync();
        var none = await k.Send("PROPFIND", "/dav/", null, null, ("Depth", "0"));
        DavKit.Status(HttpStatusCode.Unauthorized, none);
        Assert.StartsWith("Basic realm=", none.Headers["WWW-Authenticate"]);
        DavKit.Status(HttpStatusCode.Unauthorized, await k.Send("PROPFIND", "/dav/", "bat_" + new string('x', 43), null, ("Depth", "0")));
        var tool = await k.KeyAsync(k.PersonA, scope: "tools");
        DavKit.Status(HttpStatusCode.Unauthorized, await k.Send("PROPFIND", "/dav/", tool, null, ("Depth", "0")));
        var cookie = await k.Send("PROPFIND", "/dav/", null, null, ("Depth", "0"), ("Cookie", Explorer.ExplorerHost.Cookie(k.H.Admin)));
        DavKit.Status(HttpStatusCode.Unauthorized, cookie);

        var plain = new HttpRequestMessage(new HttpMethod("PROPFIND"), "http://localhost/dav/");
        plain.Headers.TryAddWithoutValidation("Authorization", DavKit.Basic(k.A));
        DavKit.Status(HttpStatusCode.Forbidden, await k.H.SendAsync(plain));
        DavKit.Status(HttpStatusCode.Forbidden, await k.Send("PROPFIND", "/dav/", k.A, null, ("Depth", "0"), ("Origin", "https://localhost")));

        var ended = await k.KeyAsync(k.PersonA);
        DavKit.Status(HttpStatusCode.MultiStatus, await k.Send("PROPFIND", "/dav/", ended, null, ("Depth", "0")));
        await k.H.Kit.Data.ExecAsync("update access_tokens set revoked_at = now() where user_id = $1", CancellationToken.None, k.PersonA);
        DavKit.Status(HttpStatusCode.Unauthorized, await k.Send("PROPFIND", "/dav/", ended, null, ("Depth", "0")));
        await k.H.Kit.Data.ExecAsync("update users set state = 'blocked' where id = $1", CancellationToken.None, k.PersonB);
        DavKit.Status(HttpStatusCode.Unauthorized, await k.Send("PROPFIND", "/dav/", k.B, null, ("Depth", "0")));
    }

    [Fact]
    public async Task A_drive_key_opens_nothing_else()
    {
        await using var k = await DavKit.StartAsync();
        DavKit.Status(HttpStatusCode.Unauthorized, await k.Send("GET", "/api/files/places", k.A));
        var tools = new HttpRequestMessage(HttpMethod.Post, "https://localhost/api/mcp/v1") { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        tools.Headers.TryAddWithoutValidation("Authorization", "Bearer " + k.A);
        DavKit.Status(HttpStatusCode.Unauthorized, await k.H.SendAsync(tools));
    }

    [Fact]
    public async Task Options_says_what_the_clients_look_for()
    {
        await using var k = await DavKit.StartAsync();
        foreach (var path in new[] { "/dav", "/dav/", "/dav/My%20files/" })
        {
            var r = await k.Send("OPTIONS", path, k.A);
            DavKit.Status(HttpStatusCode.OK, r);
            Assert.Equal("1, 2", r.Headers["DAV"]);
            Assert.Equal("DAV", r.Headers["MS-Author-Via"]);
            foreach (var m in DavPaths.Methods) Assert.Contains(m, r.Headers["Allow"]);
        }
        DavKit.Status(HttpStatusCode.Unauthorized, await k.Send("OPTIONS", "/dav/", null));
    }

    [Fact]
    public async Task The_drive_shows_my_files_and_shared_and_their_folders()
    {
        await using var k = await DavKit.StartAsync();
        k.H.MineFile(k.PersonA, "Notes & <ideas>.txt", "12345");
        k.H.MineFile(k.PersonA, "Sub/inner.txt", "x");
        k.H.MineFile(k.PersonA, ".env", "hidden");
        var root = await k.Send("PROPFIND", "/dav/", k.A, null, ("Depth", "1"));
        DavKit.Status(HttpStatusCode.MultiStatus, root);
        // no language set: German, the app's first one (the English names stay addresses, as below)
        Assert.Equal(["/dav/", "/dav/Meine%20Dateien/", "/dav/Geteilt/"], Hrefs(root.Body));

        var mine = await k.Send("PROPFIND", "/dav/My%20files", k.A, null, ("Depth", "1"));
        DavKit.Status(HttpStatusCode.MultiStatus, mine);
        Assert.Equal(["/dav/My%20files/", "/dav/My%20files/Sub/", "/dav/My%20files/Notes%20%26%20%3Cideas%3E.txt"], Hrefs(mine.Body));
        var xml = XDocument.Parse(mine.Body);
        var file = xml.Descendants(D + "response").Last();
        Assert.Equal("Notes & <ideas>.txt", file.Descendants(D + "displayname").Single().Value);
        Assert.Equal("5", file.Descendants(D + "getcontentlength").Single().Value);
        Assert.NotEmpty(file.Descendants(D + "getlastmodified"));
        Assert.NotEmpty(file.Descendants(D + "getetag"));
        Assert.Empty(file.Descendants(D + "collection"));

        var one = await k.Send("PROPFIND", "/dav/My%20files/Sub/inner.txt", k.A, null, ("Depth", "0"));
        Assert.Equal(["/dav/My%20files/Sub/inner.txt"], Hrefs(one.Body));
        DavKit.Status(HttpStatusCode.NotFound, await k.Send("PROPFIND", "/dav/My%20files/nothing", k.A, null, ("Depth", "0")));
        foreach (var other in new[] { "/dav/host1/", "/dav/trash/", "/dav/drive/", "/dav/mine/" })
            DavKit.Status(HttpStatusCode.NotFound, await k.Send("PROPFIND", other, k.A, null, ("Depth", "1")));
    }

    [Fact]
    public async Task Asked_for_named_properties_it_answers_each()
    {
        await using var k = await DavKit.StartAsync();
        k.H.MineFile(k.PersonA, "a.txt", "1");
        var body = "<?xml version=\"1.0\"?><D:propfind xmlns:D=\"DAV:\" xmlns:x=\"urn:x\"><D:prop><D:getcontentlength/><x:nothing/></D:prop></D:propfind>";
        var r = await k.Send("PROPFIND", "/dav/My%20files/a.txt", k.A, Encoding.UTF8.GetBytes(body), ("Depth", "0"));
        DavKit.Status(HttpStatusCode.MultiStatus, r);
        var xml = XDocument.Parse(r.Body);
        var stats = xml.Descendants(D + "propstat").ToDictionary(p => p.Element(D + "status")!.Value, p => p.Element(D + "prop")!.Elements().Single().Name);
        Assert.Equal(D + "getcontentlength", stats["HTTP/1.1 200 OK"]);
        Assert.Equal(XName.Get("nothing", "urn:x"), stats["HTTP/1.1 404 Not Found"]);
    }

    [Fact]
    public async Task Infinite_depth_is_refused()
    {
        await using var k = await DavKit.StartAsync();
        foreach (var depth in new (string, string)[][] { [("Depth", "infinity")], [], [("Depth", "2")] })
        {
            var r = await k.Send("PROPFIND", "/dav/", k.A, null, depth);
            DavKit.Status(HttpStatusCode.Forbidden, r);
            Assert.Contains("propfind-finite-depth", r.Body);
        }
    }

    [Fact]
    public async Task Xml_with_a_dtd_entities_great_size_or_depth_is_refused()
    {
        await using var k = await DavKit.StartAsync();
        Task<Explorer.ExplorerHost.R> Ask(string xml) => k.Send("PROPFIND", "/dav/", k.A, Encoding.UTF8.GetBytes(xml), ("Depth", "0"));
        var bomb = "<?xml version=\"1.0\"?><!DOCTYPE l [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;\"><!ENTITY c \"&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;\">]><propfind xmlns=\"DAV:\"><prop><x>&c;</x></prop></propfind>";
        DavKit.Status(HttpStatusCode.BadRequest, await Ask(bomb));
        DavKit.Status(HttpStatusCode.BadRequest, await Ask("<!DOCTYPE p SYSTEM \"http://192.0.2.1/x.dtd\"><propfind xmlns=\"DAV:\"><allprop/></propfind>"));
        DavKit.Status(HttpStatusCode.BadRequest, await Ask("<propfind xmlns=\"DAV:\">" + string.Concat(Enumerable.Repeat("<a>", 500)) + string.Concat(Enumerable.Repeat("</a>", 500)) + "</propfind>"));
        DavKit.Status(HttpStatusCode.BadRequest, await Ask("<propfind xmlns=\"DAV:\">"));
        DavKit.Status(HttpStatusCode.RequestEntityTooLarge, await Ask("<propfind xmlns=\"DAV:\">" + new string(' ', 200_000) + "</propfind>"));
    }

    [Fact]
    public async Task Many_or_long_property_names_are_refused_since_every_entry_would_repeat_them()
    {
        await using var k = await DavKit.StartAsync();
        Task<Explorer.ExplorerHost.R> Ask(string props) => k.Send("PROPFIND", "/dav/", k.A, Encoding.UTF8.GetBytes($"<propfind xmlns=\"DAV:\"><prop>{props}</prop></propfind>"), ("Depth", "1"));
        DavKit.Status(HttpStatusCode.BadRequest, await Ask(string.Concat(Enumerable.Range(0, 200).Select(i => $"<p{i}/>"))));
        DavKit.Status(HttpStatusCode.BadRequest, await Ask($"<a xmlns=\"urn:{new string('n', 8000)}\"/>"));
        DavKit.Status(HttpStatusCode.MultiStatus, await Ask(string.Concat(Enumerable.Range(0, 30).Select(i => $"<p{i}/>"))));
    }

    [Fact]
    public async Task Looking_for_a_name_that_is_not_there_writes_no_history()
    {
        await using var k = await DavKit.StartAsync();
        DavKit.Status(HttpStatusCode.NotFound, await k.Send("PROPFIND", "/dav/My%20files/%C3%A4/%C3%B6/%C3%BC", k.A, null, ("Depth", "0")));
        Assert.Equal(0, await k.H.CountAsync("select count(*) from files_audit"));
    }

    [Fact]
    public async Task A_stored_page_comes_as_a_download_that_runs_nowhere()
    {
        await using var k = await DavKit.StartAsync();
        k.H.MineFile(k.PersonA, "page.html", "<script>alert(1)</script>");
        var r = await k.Send("GET", "/dav/My%20files/page.html", k.A);
        DavKit.Status(HttpStatusCode.OK, r);
        Assert.Equal("application/octet-stream", r.Headers["Content-Type"]);
        Assert.StartsWith("attachment", r.Headers["Content-Disposition"]);
        Assert.Equal("nosniff", r.Headers["X-Content-Type-Options"]);
        Assert.Equal("default-src 'none'; sandbox", r.Headers["Content-Security-Policy"]);
        Assert.Equal("<script>alert(1)</script>", r.Body);
        DavKit.Status(HttpStatusCode.MethodNotAllowed, await k.Send("GET", "/dav/My%20files/", k.A));
        DavKit.Status(HttpStatusCode.NotFound, await k.Send("GET", "/dav/My%20files/none", k.A));
    }

    [Fact]
    public async Task Ranges_and_head_work()
    {
        await using var k = await DavKit.StartAsync();
        k.H.MineFile(k.PersonA, "n.txt", "0123456789");
        async Task Expect(string range, HttpStatusCode status, string body)
        {
            var r = await k.Send("GET", "/dav/My%20files/n.txt", k.A, null, ("Range", range));
            DavKit.Status(status, r);
            Assert.Equal(body, r.Body);
        }
        await Expect("bytes=0-3", HttpStatusCode.PartialContent, "0123");
        await Expect("bytes=4-", HttpStatusCode.PartialContent, "456789");
        await Expect("bytes=-2", HttpStatusCode.PartialContent, "89");
        await Expect("bytes=8-100", HttpStatusCode.PartialContent, "89");
        await Expect("bytes=10-", HttpStatusCode.RequestedRangeNotSatisfiable, "");
        var head = await k.Send("HEAD", "/dav/My%20files/n.txt", k.A);
        DavKit.Status(HttpStatusCode.OK, head);
        Assert.Equal("10", head.Headers["Content-Length"]);
        Assert.Equal("", head.Body);
        DavKit.Status(HttpStatusCode.NotModified, await k.Send("GET", "/dav/My%20files/n.txt", k.A, null, ("If-None-Match", head.Headers["ETag"])));
        DavKit.Status(HttpStatusCode.OK, await k.Send("HEAD", "/dav/Shared/", k.A));
    }

    [Fact]
    public async Task Path_tricks_lead_nowhere()
    {
        await using var k = await DavKit.StartAsync();
        k.H.MineFile(k.PersonA, "a.txt", "mine");
        k.H.MineFile(k.PersonA, ".secret", "hidden");
        var outside = Path.Combine(k.H.Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "o.txt"), "outside");
        File.CreateSymbolicLink(k.MineA("link.txt"), Path.Combine(outside, "o.txt"));
        Directory.CreateSymbolicLink(k.MineA("dir"), outside);
        var b = k.PersonB.ToString("N");
        foreach (var target in new[]
        {
            "/dav/My%20files/../a.txt", "/dav/My%20files/%2e%2e/a.txt", "/dav/My%20files/%2E%2E", "/dav/../api/files/places", "/dav/My%20files/.%2e/x",
            "/dav/My%20files%2Fa.txt", "/dav/My%20files/x%2f..%2fa.txt", "/dav/My%20files/a%00.txt", "/dav/My%20files/a%0d%0a.txt", "/dav/My%20files/%ff%fe", "/dav/My%20files/%zz",
            "/dav/My%20files/.secret", "/dav/My%20files/.files-0123456789ab.part", "/dav/My%20files/link.txt", "/dav/My%20files/dir/o.txt", $"/dav/My%20files/../{b}/a.txt",
        })
        {
            foreach (var method in new[] { "GET", "PUT", "DELETE", "PROPFIND", "MKCOL" })
            {
                var (status, body) = await k.Raw(method, target, k.A, method == "PUT" ? new MemoryStream("new"u8.ToArray()) : null, method == "PUT" ? 3 : null, ("Depth", "0"));
                Assert.True(status is 400 or 403 or 404 or 405 or 409, $"{method} {target}: {status} {body}");
                Assert.DoesNotContain("outside", body);
                Assert.DoesNotContain("hidden", body);
            }
        }
        Assert.Equal("mine", File.ReadAllText(k.MineA("a.txt")));
        Assert.Equal("hidden", File.ReadAllText(k.MineA(".secret")));
        Assert.Equal("outside", File.ReadAllText(Path.Combine(outside, "o.txt")));
        Assert.Equal(["o.txt"], Directory.GetFileSystemEntries(outside).Select(Path.GetFileName));
        var list = await k.Send("PROPFIND", "/dav/My%20files/", k.A, null, ("Depth", "1"));
        Assert.DoesNotContain("link.txt", list.Body);
        Assert.DoesNotContain("/dir/", list.Body);
    }

    /// <summary>"Grüße" composed (ü is one character) and decomposed (u and a combining mark, as macOS sends it), as the bytes of an address. The test process cannot normalise either: it runs invariant like the app.</summary>
    private const string Composed = "Gr%C3%BC%C3%9Fe.txt", Decomposed = "Gru%CC%88%C3%9Fe.txt";

    [Fact]
    public async Task A_name_is_found_in_either_unicode_form()
    {
        await using var k = await DavKit.StartAsync();
        k.H.MineFile(k.PersonA, "Gr\u00fc\u00dfe.txt", "composed on disk");
        k.H.SharedFile("Gru\u0308\u00dfe.txt", "decomposed on disk");
        foreach (var (target, text) in new[] { ("/dav/My%20files/" + Decomposed, "composed on disk"), ("/dav/Shared/" + Composed, "decomposed on disk") })
        {
            var (status, body) = await k.Raw("GET", target, k.A);
            Assert.Equal((200, text), (status, body));
        }
        // written in the other form, it is the same file, not a second one beside it
        Assert.Equal(204, (await k.Raw("PUT", "/dav/My%20files/" + Decomposed, k.A, new MemoryStream("new"u8.ToArray()), 3)).Status);
        Assert.Equal(["Gr\u00fc\u00dfe.txt"], Directory.GetFiles(k.H.Mine(k.PersonA)).Select(Path.GetFileName));
        // a new name is stored composed, and a destination means the same file in either form
        Assert.Equal(201, (await k.Raw("MKCOL", "/dav/My%20files/A%CC%88pfel", k.A)).Status);
        Assert.True(Directory.Exists(k.MineA("\u00c4pfel")));
        k.H.MineFile(k.PersonA, "x.txt", "moved");
        Assert.Equal(204, (await k.Raw("MOVE", "/dav/My%20files/x.txt", k.A, headers: [("Destination", "/dav/My%20files/" + Decomposed)])).Status);
        Assert.Equal("moved", File.ReadAllText(k.MineA("Gr\u00fc\u00dfe.txt")));
    }

    [Fact]
    public async Task A_lock_holds_in_either_unicode_form()
    {
        await using var k = await DavKit.StartAsync();
        Assert.Equal(201, (await k.Raw("LOCK", "/dav/Shared/" + Decomposed, k.A, new MemoryStream(Encoding.UTF8.GetBytes(DavKit.LockBody)))).Status);
        Assert.Equal(423, (await k.Raw("PUT", "/dav/Shared/" + Composed, k.B, new MemoryStream("b"u8.ToArray()), 1)).Status);
        Assert.Equal(423, (await k.Raw("PUT", "/dav/Shared/" + Decomposed, k.B, new MemoryStream("b"u8.ToArray()), 1)).Status);
    }

    [Fact]
    public async Task Five_thousand_files_are_listed_in_reasonable_time()
    {
        await using var k = await DavKit.StartAsync();
        Directory.CreateDirectory(k.MineA("many"));
        for (var i = 0; i < 5000; i++) File.WriteAllText(k.MineA($"many/file {i:0000}.txt"), "x");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var r = await k.Send("PROPFIND", "/dav/My%20files/many/", k.A, null, ("Depth", "1"));
        watch.Stop();
        DavKit.Status(HttpStatusCode.MultiStatus, r);
        Assert.Equal(5001, Hrefs(r.Body).Length);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), watch.Elapsed.ToString());
        TestContext.Current.TestOutputHelper?.WriteLine($"5000 files: {watch.ElapsedMilliseconds} ms, {r.Body.Length} bytes");
    }

    [Fact]
    public async Task Every_mapped_method_under_dav_is_on_the_list_and_the_other_way_round()
    {
        await using var k = await DavKit.StartAsync();
        var mapped = k.H.Kit.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } t && (t == "/dav" || t.StartsWith("/dav/")))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => m + " " + e.RoutePattern.RawText))
            .Order(StringComparer.Ordinal).ToList();
        var listed = RawDoors.Of(FilesHost.Options).Where(d => d.Path == "/dav" || d.Path.StartsWith("/dav/"));
        Assert.All(listed, d => Assert.Equal((DoorProof.ScopedKey, "drive"), (d.Proof, d.Scope)));
        Assert.Equal(listed.Select(d => d.Method + " " + d.Path).Order(StringComparer.Ordinal).ToList(), mapped);
        Assert.Equal(DavPaths.Methods.Length * 2 + 1, mapped.Count);          // and PUT /dav/inbox/{name}
    }
}
