using System.Net;
using System.Security.Cryptography;
using Base.Data;
using System.Text;
using System.Text.Json;
using Files.Explorer;
using Files.Links;

namespace Files.Tests.Explorer;

/// <summary>
/// The thumbnail door and the share links (decisions 31 and 32): what protects (no path outside the place, no thumbnail of a non-picture, the token only as a hash, a link that ends when the file or its maker does, an attachment and never a page) and what is pure
/// logic (the days, a folder, the cache, the tag). Everything is made up (SEC-06).
/// </summary>
public sealed class LinksTests
{
    private static JsonElement J(ExplorerHost.R r) => JsonDocument.Parse(r.Body).RootElement;

    /// <summary>A real picture: 600 x 400 pixels, as a PNG made by the same library the server uses.</summary>
    private static byte[] Png() => global::NetVips.Image.Black(600, 400).PngsaveBuffer();

    /// <summary>The width and height of a JPEG, read from its start-of-frame marker.</summary>
    private static (int W, int H) JpegSize(byte[] b)
    {
        for (var i = 2; i + 9 < b.Length;)
        {
            if (b[i] != 0xFF) { i++; continue; }
            var marker = b[i + 1];
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC)) return ((b[i + 7] << 8) | b[i + 8], (b[i + 5] << 8) | b[i + 6]);
            i += 2 + ((b[i + 2] << 8) | b[i + 3]);
        }
        throw new InvalidOperationException("no frame");
    }

    private static string Thumb(string place, string path) => "/api/files/thumb?" + ExplorerHost.Q(place, path);

    private static Task<ExplorerHost.R> Anon(ExplorerHost h, string url, bool html = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Accept-Language", "en");
        if (html) request.Headers.Add("Accept", "text/html");
        return h.SendAsync(request);
    }

    private static Task<ExplorerHost.R> Delete(ExplorerHost h, string url, string? token = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Delete, url);
        request.Headers.Add("Cookie", ExplorerHost.Cookie(token ?? h.Admin));
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("X-Base", "1");
        return h.SendAsync(request);
    }

    /// <summary>Makes a link as the page /files/link does (decision 72): the form of the dialog is posted with its purpose, the press. The answer page shows the address once.</summary>
    private static Task<ExplorerHost.R> MakeLink(ExplorerHost h, string place, string path, int days, string? session = null, bool press = true) =>
        h.PostFormAsync("/files/link?" + ExplorerHost.Q(place, path), session, press ? CreateLink.Purpose : null, ("days", days.ToString()));

    /// <summary>Makes a link as the person and returns its token (the part of the address after <c>/s/</c>) and its id.</summary>
    private static async Task<(string Token, string Id)> LinkAsync(ExplorerHost h, string place, string path, int days = 7, Guid? person = null, string? session = null)
    {
        var made = await MakeLink(h, place, path, days, session);
        Assert.Equal(HttpStatusCode.OK, made.Status);
        // base's CopyText breaks a long address with <wbr>, which is no character of the text; without them the field holds the address and nothing else, and that is what its button copies
        var field = System.Text.RegularExpressions.Regex.Match(made.Body, "<code class=\"[^\"]*copy-text[^\"]*\">(.*?)</code>").Groups[1].Value.Replace("<wbr>", "");
        var token = System.Text.RegularExpressions.Regex.Match(field, "^https?://[^/<>\\s]+/s/([A-Za-z0-9_-]{43})$").Groups[1].Value;
        Assert.Equal(43, token.Length);
        var id = await h.Kit.Data.ScalarAsync<Guid>("select id from files_links where token_hash = $1", CancellationToken.None, SHA256.HashData(Encoding.ASCII.GetBytes(token)));
        return (token, id.ToString());
    }

    [Fact]
    public async Task One_press_makes_one_link_and_the_answer_is_a_card_of_the_dialog()
    {
        await using var h = await ExplorerHost.StartAsync();
        await File.WriteAllTextAsync(Path.Combine(h.Shared, "a.txt"), "a");
        var made = await MakeLink(h, "shared", "/a.txt", 7);
        Assert.Equal(1L, await h.Kit.Data.ScalarAsync<long>("select count(*) from files_links", CancellationToken.None));
        // the question brings the script of the answer's copy button
        Assert.Contains("Copy.js", (await h.GetAsync("/files/link?" + ExplorerHost.Q("shared", "/a.txt"))).Body);
        // base's dialog script sends a post again when its answer holds no card: this one does
        Assert.Contains("<dialog class=\"sheet as-page", made.Body);
    }

    // ---- thumbnails ----

    [Fact]
    public async Task A_thumbnail_is_a_small_jpeg_kept_in_the_cache_outside_every_place_and_answered_with_a_tag_and_a_304()
    {
        await using var h = await ExplorerHost.StartAsync();
        await File.WriteAllBytesAsync(Path.Combine(h.Shared, "big.png"), Png());
        var first = await h.GetAsync(Thumb("shared", "/big.png"));
        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal("image/jpeg", first.Headers["Content-Type"]);
        Assert.Contains("private", first.Headers["Cache-Control"]);
        Assert.Contains("max-age=86400", first.Headers["Cache-Control"]);
        Assert.Equal("nosniff", first.Headers["X-Content-Type-Options"]);
        Assert.Equal((256, 171), JpegSize(first.Bytes));
        var tag = first.Headers["ETag"];
        // the file is under the data folder's cache, never in a place, so the explorer never lists it
        var cached = Directory.GetFiles(Path.Combine(h.Root, "data", "cache", "thumbs"), "*.jpg");
        Assert.Single(cached);
        Assert.Matches("^[0-9a-f]{64}\\.jpg$", Path.GetFileName(cached[0]));
        Assert.DoesNotContain("cache", J(await h.GetAsync("/api/files/list?" + ExplorerHost.Q("shared", "/"))).GetProperty("entries").ToString());
        // the second request is served from the cache, and the browser's tag gets a 304 with no body
        var again = await h.GetAsync(Thumb("shared", "/big.png"), null, ("If-None-Match", tag));
        Assert.Equal(HttpStatusCode.NotModified, again.Status);
        Assert.Empty(again.Bytes);
        Assert.Single(Directory.GetFiles(Path.Combine(h.Root, "data", "cache", "thumbs"), "*.jpg"));
        // a changed file is a new thumbnail with a new tag
        await File.WriteAllBytesAsync(Path.Combine(h.Shared, "big.png"), global::NetVips.Image.Black(300, 300).PngsaveBuffer());
        var changed = await h.GetAsync(Thumb("shared", "/big.png"), null, ("If-None-Match", tag));
        Assert.Equal(HttpStatusCode.OK, changed.Status);
        Assert.NotEqual(tag, changed.Headers["ETag"]);
    }

    [Fact]
    public async Task A_thumbnail_is_refused_for_a_path_outside_the_place_a_folder_a_non_image_and_a_name_that_only_looks_like_one()
    {
        await using var h = await ExplorerHost.StartAsync();
        await File.WriteAllBytesAsync(Path.Combine(h.Shared, "ok.png"), Png());
        h.SharedFile("page.html", "<html><script>alert(1)</script></html>");
        h.SharedFile("fake.png", "<html><script>alert(1)</script></html>");        // named like a picture, is a page: judged by its bytes
        h.SharedFile("vector.svg", "<svg xmlns='http://www.w3.org/2000/svg'/>");
        Directory.CreateDirectory(Path.Combine(h.Shared, "folder.png"));
        h.MineFile(h.AdminId, "mine.png", "x");
        foreach (var path in new[] { "/../../etc/passwd", "/docs/../../x", "/.hidden", "relative", "/", "/page.html", "/fake.png", "/vector.svg", "/folder.png", "/missing.png" })
            Assert.Equal(HttpStatusCode.NotFound, (await h.GetAsync(Thumb("shared", path))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await h.GetAsync(Thumb("nowhere", "/ok.png"))).Status);
        // another person's folder is not reachable: B's "mine" is B's own (empty) folder
        await File.WriteAllBytesAsync(Path.Combine(h.Mine(h.AdminId), "secret.png"), Png());
        Assert.Equal(HttpStatusCode.OK, (await h.GetAsync(Thumb("mine", "/secret.png"), h.Admin)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await h.GetAsync(Thumb("mine", "/secret.png"), h.Member)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.AnonymousGetAsync(Thumb("shared", "/ok.png"))).Status);
        // nothing of the refusals was cached
        var cache = Path.Combine(h.Root, "data", "cache", "thumbs");
        Assert.Single(Directory.GetFiles(cache, "*.jpg"));
    }

    // ---- links: making and listing ----

    [Fact]
    public async Task A_link_needs_the_press_of_the_button_only_one_seven_or_thirty_days_a_file_and_one_of_the_own_places()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.SharedFile("a.txt", "hello");
        Directory.CreateDirectory(Path.Combine(h.Shared, "dir"));
        // the input is checked before the question is asked, so a wrong number of days is a 400 and not a "Really?"
        foreach (var days in new[] { 0, 2, 5, 8, 31, 90, -1 })
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await MakeLink(h, "shared", "/a.txt", days)).Status);
        // without the press (no purpose in the form) the page asks "Really?" and nothing is made; the header of a script does not press either (the JSON door is gone)
        var asked = await MakeLink(h, "shared", "/a.txt", 7, press: false);
        Assert.True(ExplorerHost.IsReally(asked));
        Assert.NotEqual(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/links", new { place = "shared", path = "/a.txt", days = 7 })).Status);
        Assert.Equal(0, await h.CountAsync("select count(*) from files_links"));
        foreach (var days in new[] { 1, 7, 30 })
            Assert.Equal(HttpStatusCode.OK, (await MakeLink(h, "shared", "/a.txt", days)).Status);
        // a folder cannot be shared, nor a path that is not there, nor a place that is a machine
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await MakeLink(h, "shared", "/dir", 7)).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await MakeLink(h, "shared", "/missing.txt", 7)).Status);
        Assert.NotEqual(HttpStatusCode.OK, (await MakeLink(h, "shared", "/../../etc/passwd", 7)).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await MakeLink(h, "host1", "/a.txt", 7)).Status);
        Assert.Equal(3, await h.CountAsync("select count(*) from files_links"));
    }

    [Fact]
    public async Task The_token_is_shown_once_stored_only_as_a_hash_and_never_written_to_the_history_and_a_list_never_has_it()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.SharedFile("a.txt", "hello");
        var (token, id) = await LinkAsync(h, "shared", "/a.txt", 30);
        Assert.Equal(43, token.Length);                                   // 32 random bytes as base64url
        var hash = await h.Kit.Data.ScalarAsync<byte[]>("select token_hash from files_links where id = $1", CancellationToken.None, Guid.Parse(id));
        Assert.Equal(SHA256.HashData(Encoding.ASCII.GetBytes(token)), hash);
        // no column of the row and no line of the history holds the token
        Assert.Equal(0, await h.CountAsync("select count(*) from files_links l where l::text like '%' || $1 || '%'", token));
        Assert.Equal(0, await h.CountAsync("select count(*) from files_audit a where a::text like '%' || $1 || '%'", token));
        Assert.Equal(0, await h.CountAsync("select count(*) from account_audit a where a::text like '%' || $1 || '%'", token));
        // the history has the making of it, with the file and the days
        Assert.Equal(1, await h.CountAsync("select count(*) from files_audit where action = 'link' and result = 'ok' and path = '/a.txt' and detail = '30d'"));
        var list = await h.GetAsync("/api/files/links?" + ExplorerHost.Q("shared", "/a.txt"));
        Assert.Equal(HttpStatusCode.OK, list.Status);
        Assert.DoesNotContain(token, list.Body);
        var row = J(list)[0];
        Assert.Equal(id, row.GetProperty("id").GetString());
        Assert.False(row.TryGetProperty("url", out _));
        Assert.Equal(0, row.GetProperty("downloads").GetInt32());
        // another person has no links for the same path
        Assert.Equal(0, J(await h.GetAsync("/api/files/links?" + ExplorerHost.Q("shared", "/a.txt"), h.Member)).GetArrayLength());
    }

    [Fact]
    public async Task The_list_of_links_without_a_path_holds_all_of_my_live_links_and_only_mine()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.SharedFile("team.txt", "t");
        h.MineFile(h.AdminId, "docs/a.txt", "a");
        h.MineFile(h.MemberId, "b.txt", "b");
        var (_, shared) = await LinkAsync(h, "shared", "/team.txt", 1);
        var (_, mine) = await LinkAsync(h, "mine", "/docs/a.txt", 7);
        var (_, theirs) = await LinkAsync(h, "mine", "/b.txt", 7, h.MemberId, h.Member);
        // a link that ran out is not live and not listed
        var (_, old) = await LinkAsync(h, "mine", "/docs/a.txt", 1);
        await h.Kit.Data.ExecAsync("update files_links set expires_at = now() - interval '1 hour' where id = $1", CancellationToken.None, Guid.Parse(old));
        var all = J(await h.GetAsync("/api/files/links"));
        Assert.Equal(new[] { mine, shared }.Order().ToArray(), all.EnumerateArray().Select(e => e.GetProperty("id").GetString()!).Order().ToArray());
        var row = all.EnumerateArray().First(e => e.GetProperty("id").GetString() == mine);
        Assert.Equal("a.txt", row.GetProperty("name").GetString());
        Assert.Equal("mine", row.GetProperty("place").GetString());
        Assert.Equal("/docs/a.txt", row.GetProperty("path").GetString());
        Assert.Equal(0, row.GetProperty("downloads").GetInt32());
        Assert.True(row.TryGetProperty("expires", out _));
        Assert.False(row.TryGetProperty("url", out _));
        // one place only; the other person sees their own link and not mine
        Assert.Equal([shared], J(await h.GetAsync("/api/files/links?place=shared")).EnumerateArray().Select(e => e.GetProperty("id").GetString()!).ToArray());
        Assert.Equal([theirs], J(await h.GetAsync("/api/files/links", h.Member)).EnumerateArray().Select(e => e.GetProperty("id").GetString()!).ToArray());
        // taking one back removes it from the list; a path without a place is not valid
        Assert.Equal(HttpStatusCode.OK, (await Delete(h, "/api/files/links/" + mine)).Status);
        Assert.Equal([shared], J(await h.GetAsync("/api/files/links")).EnumerateArray().Select(e => e.GetProperty("id").GetString()!).ToArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await h.GetAsync("/api/files/links?path=%2Fa.txt")).Status);
    }

    [Fact]
    public async Task A_file_has_twenty_live_links_at_most()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.SharedFile("a.txt", "hello");
        for (var i = 0; i < 20; i++) Assert.Equal(HttpStatusCode.OK, (await MakeLink(h, "shared", "/a.txt", 1)).Status);
        var more = await MakeLink(h, "shared", "/a.txt", 1);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, more.Status);
        Assert.Equal(20, await h.CountAsync("select count(*) from files_links"));
    }

    // ---- links: the public page and the bytes ----

    [Fact]
    public async Task The_public_page_shows_the_name_the_size_and_a_download_and_a_picture_only_for_a_picture()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.SharedFile("notes.txt", "hello");
        await File.WriteAllBytesAsync(Path.Combine(h.Shared, "pic.png"), Png());
        var text = await LinkAsync(h, "shared", "/notes.txt");
        var pic = await LinkAsync(h, "shared", "/pic.png");
        var page = await Anon(h, "/s/" + text.Token, html: true);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("notes.txt", page.Body);
        Assert.Matches("5\\sB · ", page.Body);          // one quiet line "size · works until"; the unit may be set off by a no-break space
        Assert.Contains($"/s/{text.Token}/file", page.Body);
        Assert.Contains("Download", page.Body);
        Assert.DoesNotContain("<img", page.Body.Replace("<img class=\"icon", ""));            // no picture of a text (the icon sprite is a <svg>)
        var picture = await Anon(h, "/s/" + pic.Token, html: true);
        Assert.Equal(HttpStatusCode.OK, picture.Status);
        Assert.True(picture.Body.Contains($"src=\"/s/{pic.Token}/file?inline=1\""), picture.Body);
        Assert.Equal("no-store", picture.Headers["Cache-Control"]);
    }

    [Fact]
    public async Task The_bytes_are_an_attachment_with_nosniff_and_a_sandbox_and_inline_is_for_a_picture_by_its_bytes_only()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.SharedFile("notes.txt", "hello");
        h.SharedFile("page.html", "<html><script>alert(1)</script></html>");
        h.SharedFile("fake.png", "<html><script>alert(1)</script></html>");
        var png = Png();
        await File.WriteAllBytesAsync(Path.Combine(h.Shared, "pic.png"), png);
        var text = await LinkAsync(h, "shared", "/notes.txt");
        var html = await LinkAsync(h, "shared", "/page.html");
        var fake = await LinkAsync(h, "shared", "/fake.png");
        var pic = await LinkAsync(h, "shared", "/pic.png");
        foreach (var (link, inline) in new[] { (text, ""), (text, "?inline=1"), (html, "?inline=1"), (fake, "?inline=1"), (pic, "") })
        {
            var r = await Anon(h, $"/s/{link.Token}/file{inline}");
            Assert.Equal(HttpStatusCode.OK, r.Status);
            Assert.StartsWith("attachment", r.Headers["Content-Disposition"]);
            Assert.Equal("application/octet-stream", r.Headers["Content-Type"]);
            Assert.Equal("nosniff", r.Headers["X-Content-Type-Options"]);
            Assert.Contains("sandbox", r.Headers["Content-Security-Policy"]);
            Assert.Contains("default-src 'none'", r.Headers["Content-Security-Policy"]);
        }
        Assert.Equal("hello", (await Anon(h, $"/s/{text.Token}/file")).Body);
        // the picture may be shown, and it is still a sandboxed answer of the type the BYTES say
        var shown = await Anon(h, $"/s/{pic.Token}/file?inline=1");
        Assert.StartsWith("inline", shown.Headers["Content-Disposition"]);
        Assert.Equal("image/png", shown.Headers["Content-Type"]);
        Assert.Equal("nosniff", shown.Headers["X-Content-Type-Options"]);
        Assert.StartsWith("sandbox", shown.Headers["Content-Security-Policy"]);
        Assert.Equal(png, shown.Bytes);
        // every request of the bytes is counted
        Assert.Equal(7, await h.CountAsync("select coalesce(sum(downloads), 0) from files_links"));
    }

    // ---- links: what ends a link ----

    [Fact]
    public async Task An_expired_link_a_taken_back_link_and_a_wrong_token_are_the_same_404_and_a_taken_back_link_is_a_line_of_the_history()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.SharedFile("a.txt", "hello");
        var expired = await LinkAsync(h, "shared", "/a.txt", 1);
        var taken = await LinkAsync(h, "shared", "/a.txt", 7);
        var kept = await LinkAsync(h, "shared", "/a.txt", 30);
        Assert.Equal(HttpStatusCode.OK, (await Anon(h, $"/s/{expired.Token}/file")).Status);
        await h.Kit.Data.ExecAsync("update files_links set expires_at = now() - interval '1 minute' where id = $1", CancellationToken.None, Guid.Parse(expired.Id));
        var gone = await Anon(h, $"/s/{expired.Token}/file");
        var gonePage = await Anon(h, $"/s/{expired.Token}", html: true);
        Assert.Equal(HttpStatusCode.NotFound, gone.Status);
        Assert.Equal(HttpStatusCode.NotFound, gonePage.Status);
        Assert.DoesNotContain("a.txt", gonePage.Body);
        var unknown = await Anon(h, "/s/" + new string('A', 43) + "/file");
        Assert.Equal(HttpStatusCode.NotFound, unknown.Status);
        Assert.Equal(gone.Body, unknown.Body);
        Assert.Equal(HttpStatusCode.NotFound, (await Anon(h, "/s/short/file")).Status);
        // taking one back needs the proof, belongs to its maker only, and writes a line
        Assert.Equal(HttpStatusCode.NotFound, (await Delete(h, "/api/files/links/" + taken.Id, h.Member)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Anon(h, $"/s/{taken.Token}/file")).Status);
        Assert.Equal(HttpStatusCode.OK, (await Delete(h, "/api/files/links/" + taken.Id)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Anon(h, $"/s/{taken.Token}/file")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Anon(h, $"/s/{taken.Token}", html: true)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Delete(h, "/api/files/links/" + taken.Id)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Delete(h, "/api/files/links/not-an-id")).Status);
        Assert.Equal(1, await h.CountAsync("select count(*) from files_audit where action = 'unlink' and result = 'ok' and path = '/a.txt'"));
        Assert.Equal(HttpStatusCode.OK, (await Anon(h, $"/s/{kept.Token}/file")).Status);
    }

    [Fact]
    public async Task A_link_dies_with_its_file_when_it_is_moved_or_replaced_by_a_folder_and_with_its_maker_when_they_are_blocked()
    {
        await using var h = await ExplorerHost.StartAsync();
        var path = h.MineFile(h.MemberId, "docs/report.txt", "numbers");
        h.MineFile(h.MemberId, "other.txt", "other");
        var link = await LinkAsync(h, "mine", "/docs/report.txt", 7, h.MemberId, h.Member);
        var second = await LinkAsync(h, "mine", "/other.txt", 7, h.MemberId, h.Member);
        Assert.Equal("numbers", (await Anon(h, $"/s/{link.Token}/file")).Body);
        // moved: the path is no longer a file
        File.Move(path, Path.Combine(Path.GetDirectoryName(path)!, "renamed.txt"));
        Assert.Equal(HttpStatusCode.NotFound, (await Anon(h, $"/s/{link.Token}/file")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Anon(h, $"/s/{link.Token}", html: true)).Status);
        // replaced by a folder of the same name: still no file
        Directory.CreateDirectory(path);
        Assert.Equal(HttpStatusCode.NotFound, (await Anon(h, $"/s/{link.Token}/file")).Status);
        // the maker is blocked: they can no longer read anything, so the link ends at once
        Assert.Equal(HttpStatusCode.OK, (await Anon(h, $"/s/{second.Token}/file")).Status);
        await h.Kit.Data.ExecAsync("update users set state = 'blocked' where id = $1", CancellationToken.None, h.MemberId);
        Assert.Equal(HttpStatusCode.NotFound, (await Anon(h, $"/s/{second.Token}/file")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Anon(h, $"/s/{second.Token}", html: true)).Status);
    }

    [Fact]
    public async Task A_link_of_a_file_the_maker_can_no_longer_read_is_a_404()
    {
        await using var h = await ExplorerHost.StartAsync();
        var path = h.SharedFile("secret.txt", "classified");
        var link = await LinkAsync(h, "shared", "/secret.txt");
        Assert.Equal(HttpStatusCode.OK, (await Anon(h, $"/s/{link.Token}/file")).Status);
        // the file cannot be opened for reading any more (a read error is no reason to hand out anything); not as root, who reads everything
        if (!OperatingSystem.IsWindows() && Environment.UserName != "root")
        {
            var original = File.GetUnixFileMode(path);
            File.SetUnixFileMode(path, UnixFileMode.None);
            try { Assert.Equal(HttpStatusCode.NotFound, (await Anon(h, $"/s/{link.Token}/file")).Status); }
            finally { File.SetUnixFileMode(path, original); }
        }
        // and a person who is gone takes their links with them
        await h.Kit.Data.ExecAsync("delete from users where id = $1", CancellationToken.None, h.AdminId);
        Assert.Equal(0, await h.CountAsync("select count(*) from files_links"));
        Assert.Equal(HttpStatusCode.NotFound, (await Anon(h, $"/s/{link.Token}/file")).Status);
    }

    [Fact]
    public async Task Guessing_is_slow_ten_misses_a_minute_and_then_the_door_says_wait_and_a_real_link_is_not_in_the_way()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.SharedFile("a.txt", "hello");
        var link = await LinkAsync(h, "shared", "/a.txt");
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 12; i++) statuses.Add((await Anon(h, "/s/" + new string((char)('a' + i), 43) + "/file")).Status);
        Assert.Equal(10, statuses.Count(s => s == HttpStatusCode.NotFound));
        Assert.Equal(2, statuses.Count(s => s == HttpStatusCode.TooManyRequests));
        // a hit does not count as a miss
        Assert.Equal(HttpStatusCode.OK, (await Anon(h, $"/s/{link.Token}/file")).Status);
    }

    // ---- a link shares THAT file (decision 32): the app ends it when it removes or replaces the path, the stored size and time end it for anything else ----

    private static async Task JobAsync(ExplorerHost h, string path, object body, string? session = null)
    {
        var started = await h.PostJsonAsync(path, body, session);
        Assert.Equal(HttpStatusCode.OK, started.Status);
        var job = J(started).GetProperty("job").GetString()!;
        for (var i = 0; i < 100; i++)
        {
            var state = J(await h.GetAsync("/api/files/job?id=" + job, session)).GetProperty("state").GetString();
            if (state != "running" && state != "queued") return;
            await Task.Delay(50);
        }
        Assert.Fail("The job did not end.");
    }

    private static async Task<HttpStatusCode> Opens(ExplorerHost h, (string Token, string Id) link) => (await Anon(h, $"/s/{link.Token}/file")).Status;

    [Fact]
    public async Task A_link_ends_when_the_app_deletes_its_file_and_a_new_file_at_the_same_path_is_not_shared()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "a.txt", "first");
        var link = await LinkAsync(h, "mine", "/a.txt");
        Assert.Equal(HttpStatusCode.OK, await Opens(h, link));
        await JobAsync(h, "/api/files/delete", new { place = "mine", paths = new[] { "/a.txt" }, recursive = false });
        Assert.Equal(0, await h.CountAsync("select count(*) from files_links"));
        Assert.Equal(HttpStatusCode.OK, (await h.UploadAsync("mine", "/", "a.txt", Encoding.UTF8.GetBytes("second"))).Status);
        Assert.Equal(HttpStatusCode.NotFound, await Opens(h, link));
    }

    [Fact]
    public async Task A_link_ends_when_its_file_is_renamed_away_and_another_file_comes_to_the_old_path()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "a.txt", "first");
        var link = await LinkAsync(h, "mine", "/a.txt");
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/rename", new { place = "mine", path = "/a.txt", name = "b.txt" })).Status);
        Assert.Equal(0, await h.CountAsync("select count(*) from files_links"));
        h.MineFile(h.AdminId, "a.txt", "other content");
        Assert.Equal(HttpStatusCode.NotFound, await Opens(h, link));
    }

    [Fact]
    public async Task A_link_ends_when_a_copy_a_move_an_upload_or_a_save_replaces_its_file()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "box/a.txt", "old a");
        h.MineFile(h.AdminId, "box/b.txt", "old b");
        h.MineFile(h.AdminId, "box/keep.txt", "keep");
        h.MineFile(h.AdminId, "c.txt", "old c");
        h.MineFile(h.AdminId, "t.txt", "text");
        var a = await LinkAsync(h, "mine", "/box/a.txt");
        var b = await LinkAsync(h, "mine", "/box/b.txt");
        var keep = await LinkAsync(h, "mine", "/box/keep.txt");
        var c = await LinkAsync(h, "mine", "/c.txt");
        var t = await LinkAsync(h, "mine", "/t.txt");
        // overwrite by copy
        h.MineFile(h.AdminId, "tmp/a.txt", "from tmp");
        await JobAsync(h, "/api/files/copy", new { place = "mine", paths = new[] { "/tmp/a.txt" }, targetPlace = "mine", targetDir = "/box", move = false, overwrite = true });
        Assert.Equal(HttpStatusCode.NotFound, await Opens(h, a));
        // overwrite by move
        h.MineFile(h.AdminId, "tmp/b.txt", "moved in");
        await JobAsync(h, "/api/files/copy", new { place = "mine", paths = new[] { "/tmp/b.txt" }, targetPlace = "mine", targetDir = "/box", move = true, overwrite = true });
        Assert.Equal(HttpStatusCode.NotFound, await Opens(h, b));
        Assert.Equal(HttpStatusCode.OK, await Opens(h, keep));
        // overwrite by upload
        Assert.Equal(HttpStatusCode.OK, await Opens(h, c));
        Assert.Equal(HttpStatusCode.OK, (await h.UploadAsync("mine", "/", "c.txt", Encoding.UTF8.GetBytes("uploaded"), overwrite: true)).Status);
        Assert.Equal(HttpStatusCode.NotFound, await Opens(h, c));
        // overwrite by save text
        Assert.Equal(HttpStatusCode.OK, await Opens(h, t));
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/save", new { place = "mine", path = "/t.txt", text = "edited", size = 4 })).Status);
        Assert.Equal(HttpStatusCode.NotFound, await Opens(h, t));
    }

    [Fact]
    public async Task Deleting_or_moving_a_folder_ends_the_links_of_everything_below_it_and_wildcards_in_a_name_match_nothing_else()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "dir/sub/a.txt", "a");
        h.MineFile(h.AdminId, "dir/b.txt", "b");
        h.MineFile(h.AdminId, "dir2/c.txt", "c");
        h.MineFile(h.AdminId, "50%_off/d.txt", "d");
        h.MineFile(h.AdminId, "50xxoff/e.txt", "e");
        var a = await LinkAsync(h, "mine", "/dir/sub/a.txt");
        var b = await LinkAsync(h, "mine", "/dir/b.txt");
        var c = await LinkAsync(h, "mine", "/dir2/c.txt");
        var d = await LinkAsync(h, "mine", "/50%_off/d.txt");
        var e = await LinkAsync(h, "mine", "/50xxoff/e.txt");
        await JobAsync(h, "/api/files/delete", new { place = "mine", paths = new[] { "/dir" }, recursive = true });
        Assert.Equal(HttpStatusCode.NotFound, await Opens(h, a));
        Assert.Equal(HttpStatusCode.NotFound, await Opens(h, b));
        Assert.Equal(HttpStatusCode.OK, await Opens(h, c));
        // a folder that is moved away takes its links with it, and "%" and "_" are plain characters
        await JobAsync(h, "/api/files/copy", new { place = "mine", paths = new[] { "/50%_off" }, targetPlace = "mine", targetDir = "/dir2", move = true, overwrite = false });
        Assert.Equal(HttpStatusCode.NotFound, await Opens(h, d));
        Assert.Equal(HttpStatusCode.OK, await Opens(h, e));
        Assert.Equal(HttpStatusCode.OK, await Opens(h, c));
    }

    [Fact]
    public async Task An_edit_that_changes_the_size_or_the_time_ends_the_link_even_outside_the_app()
    {
        await using var h = await ExplorerHost.StartAsync();
        var one = h.MineFile(h.AdminId, "one.txt", "content");
        var two = h.MineFile(h.AdminId, "two.txt", "content");
        var linkOne = await LinkAsync(h, "mine", "/one.txt");
        var linkTwo = await LinkAsync(h, "mine", "/two.txt");
        Assert.Equal(HttpStatusCode.OK, await Opens(h, linkOne));
        // another size
        await File.WriteAllTextAsync(one, "content and more");
        Assert.Equal(HttpStatusCode.NotFound, await Opens(h, linkOne));
        Assert.Equal(HttpStatusCode.NotFound, (await Anon(h, $"/s/{linkOne.Token}", html: true)).Status);
        // the same size, another time
        File.SetLastWriteTimeUtc(two, File.GetLastWriteTimeUtc(two).AddMinutes(5));
        Assert.Equal(HttpStatusCode.NotFound, await Opens(h, linkTwo));
    }

    [Fact]
    public async Task A_link_made_by_another_person_on_the_shared_place_ends_when_a_different_person_deletes_the_file()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.SharedFile("team.txt", "for all");
        var link = await LinkAsync(h, "shared", "/team.txt", 7, h.MemberId, h.Member);
        Assert.Equal(HttpStatusCode.OK, await Opens(h, link));
        await JobAsync(h, "/api/files/delete", new { place = "shared", paths = new[] { "/team.txt" }, recursive = false });
        Assert.Equal(0, await h.CountAsync("select count(*) from files_links"));
        h.SharedFile("team.txt", "someone else's file");
        Assert.Equal(HttpStatusCode.NotFound, await Opens(h, link));
    }
}
