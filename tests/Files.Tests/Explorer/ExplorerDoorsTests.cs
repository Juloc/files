using Base.Data;
using Base.Service;
using System.Net;
using System.Text.Json;
using Files.Explorer;

namespace Files.Tests.Explorer;

/// <summary>
/// The JSON doors of the explorer's script (decision 16): they hold no rule of their own, so what is tested is the guard, that a change still needs the proof and the switch of the services, and (the rule of this family for a new way to read or
/// write) two people against each other: B never reads, changes, pins or follows what is A's. Everything is made up (SEC-06).
/// </summary>
public sealed class ExplorerDoorsTests
{
    private static JsonElement J(ExplorerHost.R r) => JsonDocument.Parse(r.Body).RootElement;

    private static string[] Names(ExplorerHost.R r) => J(r).GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("name").GetString()!).ToArray();

    [Fact]
    public async Task The_script_gets_the_folder_its_page_has_read_once_and_only_that_one()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("host1", "docs/a.txt", "one");
        var list = "/api/files/list?" + ExplorerHost.Q("host1", "/docs");
        Assert.Equal(HttpStatusCode.OK, (await h.GetAsync("/files?" + ExplorerHost.Q("host1", "/docs"), h.Admin)).Status);
        h.HostFile("host1", "docs/b.txt", "two");
        // another folder and another person get nothing of it; the script of this page gets it, once, and every later question reads the folder
        Assert.DoesNotContain("a.txt", Names(await h.GetAsync("/api/files/list?" + ExplorerHost.Q("host1", "/") + "&head=1", h.Admin)));
        Assert.Equal(["a.txt", "b.txt"], Names(await h.GetAsync(list + "&head=1", h.Member)));
        Assert.Equal(["a.txt"], Names(await h.GetAsync(list + "&head=1", h.Admin)));
        Assert.Equal(["a.txt", "b.txt"], Names(await h.GetAsync(list + "&head=1", h.Admin)));
        Assert.Equal(["a.txt", "b.txt"], Names(await h.GetAsync(list, h.Admin)));
    }

    [Fact]
    public async Task A_page_does_not_wait_for_a_slow_place_but_the_one_without_script_does()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("host1", "docs/a.txt", "one");
        h.Hosts.Listing = ct => Task.Delay(TimeSpan.FromSeconds(4), ct);
        var began = System.Diagnostics.Stopwatch.StartNew();
        var page = await h.GetAsync("/files?" + ExplorerHost.Q("host1", "/docs"), h.Admin);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.True(began.Elapsed < TimeSpan.FromSeconds(3.5), began.Elapsed.ToString());
        Assert.Contains("plain=1", page.Body);
        Assert.DoesNotContain("a.txt", page.Body);
        Assert.Contains("a.txt", (await h.GetAsync("/files?" + ExplorerHost.Q("host1", "/docs") + "&plain=1", h.Admin)).Body);
    }

    /// <summary>A window of the desk has a session of its own: the doors take it as the pages do, and never from another site or when the browser says nothing.</summary>
    [Theory]
    [InlineData("same-origin", HttpStatusCode.OK)]
    [InlineData("cross-site", HttpStatusCode.Forbidden)]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    public async Task The_session_of_a_window_of_the_desk_opens_the_doors(string? site, HttpStatusCode expected)
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "docs/a.txt", "one");
        var ask = new HttpRequestMessage(HttpMethod.Get, "/api/files/list?" + ExplorerHost.Q("mine", "/"));
        ask.Headers.Add("Cookie", Cookies.FramedName(new AppId(FilesHost.AppIdValue), https: false) + "=" + h.Admin);
        if (site is not null) ask.Headers.Add("Sec-Fetch-Site", site);
        Assert.Equal(expected, (await h.Kit.Client.SendAsync(ask, TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task A_folder_is_listed_as_json_and_the_other_person_sees_only_their_own()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "docs/a.txt", "one");
        h.MineFile(h.AdminId, "b.png", "x");
        var a = await h.GetAsync("/api/files/list?" + ExplorerHost.Q("mine", "/"), h.Admin);
        Assert.Equal(HttpStatusCode.OK, a.Status);
        Assert.Equal(["docs", "b.png"], Names(a));
        Assert.Equal("directory", J(a).GetProperty("entries")[0].GetProperty("kind").GetString());
        var b = await h.GetAsync("/api/files/list?" + ExplorerHost.Q("mine", "/"), h.Member);
        Assert.Empty(Names(b));
        Assert.NotEqual(HttpStatusCode.OK, (await h.GetAsync("/api/files/list?" + ExplorerHost.Q("mine", "/docs"), h.Member)).Status);
        Assert.NotEqual(HttpStatusCode.OK, (await h.GetAsync("/api/files/text?" + ExplorerHost.Q("mine", "/docs/a.txt"), h.Member)).Status);
        Assert.Equal("one", J(await h.GetAsync("/api/files/text?" + ExplorerHost.Q("mine", "/docs/a.txt"), h.Admin)).GetProperty("text").GetString());
        var places = J(await h.GetAsync("/api/files/places", h.Admin));
        Assert.Equal("mine", places.GetProperty("places")[0].GetProperty("id").GetString());
    }

    [Fact]
    public async Task The_search_door_finds_below_a_folder_with_full_paths_for_the_caller_only_and_a_machine_is_read_folder_by_folder()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "many/notiz-120.txt", "x");
        h.MineFile(h.AdminId, "many/deep/notiz-121.txt", "x");
        h.MineFile(h.AdminId, "other.txt", "x");
        h.MineFile(h.MemberId, "notiz-999.txt", "x");
        h.HostFile("host1", "notiz-1.txt", "x");
        h.HostFile("host1", "deep/er/Notiz-2.txt", "x");
        h.HostFile("host1", ".hidden/notiz-3.txt", "x");
        var a = await h.GetAsync("/api/files/search?place=mine&path=%2F&q=NOTIZ-12", h.Admin);
        Assert.Equal(HttpStatusCode.OK, a.Status);
        var json = J(a);
        Assert.Equal("mine", json.GetProperty("place").GetString());
        Assert.Equal("/", json.GetProperty("path").GetString());
        Assert.Equal("NOTIZ-12", json.GetProperty("query").GetString());
        Assert.False(json.GetProperty("truncated").GetBoolean());
        var results = json.GetProperty("results").EnumerateArray().ToList();
        Assert.Equal(["/many/deep/notiz-121.txt", "/many/notiz-120.txt"], results.Select(e => e.GetProperty("path").GetString()!).Order().ToArray());
        Assert.All(results, e => { Assert.Equal("file", e.GetProperty("kind").GetString()); Assert.True(e.TryGetProperty("name", out _)); Assert.True(e.TryGetProperty("size", out _)); Assert.True(e.TryGetProperty("modified", out _)); });
        // the other person finds only their own folder's files
        var b = J(await h.GetAsync("/api/files/search?place=mine&path=%2F&q=notiz", h.Member));
        Assert.Equal(["/notiz-999.txt"], b.GetProperty("results").EnumerateArray().Select(e => e.GetProperty("path").GetString()!).ToArray());
        // a stranger and an empty text
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.AnonymousGetAsync("/api/files/search?place=mine&path=%2F&q=a")).Status);
        Assert.NotEqual(HttpStatusCode.OK, (await h.GetAsync("/api/files/search?place=mine&path=%2F&q=", h.Admin)).Status);
        var machine = await h.GetAsync("/api/files/search?place=host1&path=%2F&q=notiz", h.Admin);
        Assert.Equal(HttpStatusCode.OK, machine.Status);
        Assert.Equal(["/deep/er/Notiz-2.txt", "/notiz-1.txt"], J(machine).GetProperty("results").EnumerateArray().Select(e => e.GetProperty("path").GetString()!).ToArray());
        Assert.False(J(machine).GetProperty("truncated").GetBoolean());
        Assert.NotEqual(HttpStatusCode.OK, (await h.GetAsync("/api/files/search?place=host1&path=%2Fmissing&q=notiz", h.Admin)).Status);
    }

    [Fact]
    public async Task The_doors_refuse_a_stranger_a_post_without_the_header_()
    {
        await using var h = await ExplorerHost.StartAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.AnonymousGetAsync("/api/files/list?place=mine&path=%2F")).Status);
        var body = new { place = "mine", dir = "/", name = "x" };
        Assert.Equal(HttpStatusCode.Forbidden, (await h.PostJsonAsync("/api/files/mkdir", body, withHeader: false)).Status);
        Assert.False(Directory.Exists(Path.Combine(h.Mine(h.AdminId), "x")));       // the refused post made nothing
        // a change is no critical step any more (decision 72): with the header and the session it runs
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/mkdir", body)).Status);
        Assert.True(Directory.Exists(Path.Combine(h.Mine(h.AdminId), "x")));
        Assert.Equal(HttpStatusCode.BadRequest, (await h.PostJsonAsync("/api/files/mkdir", "not an object")).Status);
    }

    [Fact]
    public async Task Make_folder_rename_copy_and_delete_work_over_the_doors_and_B_cannot_touch_As_things()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "f.txt", "data");
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/mkdir", new { place = "mine", dir = "/", name = "box" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/rename", new { place = "mine", path = "/f.txt", name = "g.txt" })).Status);
        Assert.True(File.Exists(Path.Combine(h.Mine(h.AdminId), "g.txt")));
        var copy = await h.PostJsonAsync("/api/files/copy", new { place = "mine", paths = new[] { "/g.txt" }, targetPlace = "mine", targetDir = "/box", move = false });
        Assert.Equal(HttpStatusCode.OK, copy.Status);
        var job = J(copy).GetProperty("job").GetString()!;
        await Wait(h, job, h.Admin);
        Assert.True(File.Exists(Path.Combine(h.Mine(h.AdminId), "box", "g.txt")));

        // B names A's paths: they are paths in B's own empty folder, so nothing is found and nothing of A's changes
        Assert.NotEqual(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/rename", new { place = "mine", path = "/g.txt", name = "stolen.txt" }, h.Member)).Status);
        var del = await h.PostJsonAsync("/api/files/delete", new { place = "mine", paths = new[] { "/g.txt", "/box" }, recursive = true }, h.Member);
        if (del.Status == HttpStatusCode.OK) await Wait(h, J(del).GetProperty("job").GetString()!, h.Member);
        Assert.True(File.Exists(Path.Combine(h.Mine(h.AdminId), "g.txt")));
        Assert.True(File.Exists(Path.Combine(h.Mine(h.AdminId), "box", "g.txt")));
        // and A's job is not B's to read or cancel
        Assert.Equal(HttpStatusCode.NotFound, (await h.GetAsync("/api/files/job?id=" + job, h.Member)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await h.PostJsonAsync("/api/files/job-cancel", new { id = job }, h.Member)).Status);

        var gone = await h.PostJsonAsync("/api/files/delete", new { place = "mine", paths = new[] { "/box" }, recursive = true });
        await Wait(h, J(gone).GetProperty("job").GetString()!, h.Admin);
        Assert.False(Directory.Exists(Path.Combine(h.Mine(h.AdminId), "box")));
    }

    private static async Task Wait(ExplorerHost h, string job, string token)
    {
        for (var i = 0; i < 100; i++)
        {
            var state = J(await h.GetAsync("/api/files/job?id=" + job, token)).GetProperty("state").GetString();
            if (state != "running" && state != "queued") return;
            await Task.Delay(50);
        }
        Assert.Fail("The job did not end.");
    }

    [Fact]
    public async Task Save_overwrites_only_an_existing_file_that_has_not_changed_and_never_another_persons()
    {
        await using var h = await ExplorerHost.StartAsync();
        var file = h.MineFile(h.AdminId, "n.txt", "old");
        var save = await h.PostJsonAsync("/api/files/save", new { place = "mine", path = "/n.txt", text = "new text ✓", size = 3 });
        Assert.Equal(HttpStatusCode.OK, save.Status);
        Assert.Equal("new text ✓", File.ReadAllText(file));
        Assert.Empty(Directory.GetFiles(h.Mine(h.AdminId), ".files-*"));
        // the size the editor read is no more the size of the file: somebody changed it meanwhile
        var stale = await h.PostJsonAsync("/api/files/save", new { place = "mine", path = "/n.txt", text = "again", size = 3 });
        Assert.Equal("files.changed", J(stale).GetProperty("error").GetString());
        Assert.Equal("new text ✓", File.ReadAllText(file));
        // no file is made by a save, and a folder is none
        Assert.Equal(HttpStatusCode.NotFound, (await h.PostJsonAsync("/api/files/save", new { place = "mine", path = "/missing.txt", text = "x", size = 0 })).Status);
        Assert.False(File.Exists(Path.Combine(h.Mine(h.AdminId), "missing.txt")));
        // B names the same path: it is B's own folder, where there is no such file
        Assert.Equal(HttpStatusCode.NotFound, (await h.PostJsonAsync("/api/files/save", new { place = "mine", path = "/n.txt", text = "hacked", size = 14 }, h.Member)).Status);
        Assert.Equal("new text ✓", File.ReadAllText(file));
        // too much text
        Assert.NotEqual(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/save", new { place = "mine", path = "/n.txt", text = new string('a', 1024 * 1024 + 1), size = 14 })).Status);
    }

    [Fact]
    public async Task The_widgets_show_the_persons_own_recent_files_and_the_storage()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "docs/reise.txt", "one");
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/opened", new { place = "mine", path = "/docs/reise.txt" })).Status);
        foreach (var size in new[] { "1x1", "2x1", "2x2" }) Assert.Contains("reise.txt", (await h.GetAsync("/widgets/recent?size=" + size)).Body);
        Assert.DoesNotContain("reise.txt", (await h.GetAsync("/widgets/recent?size=2x1", h.Member)).Body);
        var storage = await h.GetAsync("/widgets/storage?size=2x1");
        Assert.Equal(HttpStatusCode.OK, storage.Status);
        Assert.Contains("My files", storage.Body);
        Assert.Contains("meter", storage.Body);
        Assert.NotEqual(HttpStatusCode.OK, (await h.AnonymousGetAsync("/widgets/recent")).Status);
    }

    [Fact]
    public async Task Shared_files_say_who_made_and_who_changed_them_also_after_a_rename()
    {
        await using var h = await ExplorerHost.StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await h.UploadAsync("shared", "/", "plan.txt", "one"u8.ToArray())).Status);
        var probe = Path.Combine(h.Shared, "plan.txt");
        Assert.SkipUnless(FileSign.Read(probe) is not null, "This disk takes no extended attributes.");
        JsonElement Of(string list, string name) => JsonDocument.Parse(list).RootElement.GetProperty("entries").EnumerateArray().Single(e => e.GetProperty("name").GetString() == name);
        var first = Of((await h.GetAsync("/api/files/list?place=shared&path=%2F")).Body, "plan.txt");
        var maker = first.GetProperty("madeBy").GetString();
        Assert.False(string.IsNullOrEmpty(maker));
        Assert.Equal(maker, first.GetProperty("changedBy").GetString());
        // another person changes it: the maker and the time of making stay, also after a rename
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/save", new { place = "shared", path = "/plan.txt", text = "second", size = 3 }, h.Member)).Status);
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/rename", new { place = "shared", path = "/plan.txt", name = "neu.txt" })).Status);
        var then = Of((await h.GetAsync("/api/files/list?place=shared&path=%2F")).Body, "neu.txt");
        Assert.Equal(maker, then.GetProperty("madeBy").GetString());
        // a name is told within the own group only: nobody's of the two strangers, both once they share a group
        Assert.Equal(JsonValueKind.Null, then.GetProperty("changedBy").ValueKind);
        Assert.Equal(JsonValueKind.Null, Of((await h.GetAsync("/api/files/list?place=shared&path=%2F", h.Member)).Body, "neu.txt").GetProperty("madeBy").ValueKind);
        await h.Kit.Data.ExecAsync("insert into person_groups (id, name, created_at, updated_at) values ($1, 'home', now(), now())", CancellationToken.None, h.AdminId);
        await h.Kit.Data.ExecAsync("insert into person_group_members (group_id, user_id, created_at, updated_at) values ($1, $1, now(), now()), ($1, $2, now(), now())", CancellationToken.None, h.AdminId, h.MemberId);
        then = Of((await h.GetAsync("/api/files/list?place=shared&path=%2F")).Body, "neu.txt");
        Assert.NotEqual(maker, then.GetProperty("changedBy").GetString());
        Assert.False(string.IsNullOrEmpty(then.GetProperty("changedBy").GetString()));
        Assert.Equal(maker, Of((await h.GetAsync("/api/files/list?place=shared&path=%2F", h.Member)).Body, "neu.txt").GetProperty("madeBy").GetString());
        Assert.Equal(first.GetProperty("made").GetDateTimeOffset(), then.GetProperty("made").GetDateTimeOffset());
        // changed from outside the app: nobody's name
        await File.WriteAllTextAsync(Path.Combine(h.Shared, "neu.txt"), "outside");
        File.SetLastWriteTimeUtc(Path.Combine(h.Shared, "neu.txt"), DateTime.UtcNow.AddMinutes(5));
        Assert.Equal(JsonValueKind.Null, Of((await h.GetAsync("/api/files/list?place=shared&path=%2F")).Body, "neu.txt").GetProperty("changedBy").ValueKind);
    }

    [Fact]
    public async Task A_big_folder_gives_its_first_entries_by_name_and_says_that_there_are_more()
    {
        await using var h = await ExplorerHost.StartAsync();
        for (var i = 1; i <= 230; i++) h.MineFile(h.AdminId, $"many/datei-{i}.txt", "x");
        h.MineFile(h.AdminId, "many/zz/inside.txt", "x");
        h.MineFile(h.AdminId, "few/a.txt", "x");
        var head = J(await h.GetAsync("/api/files/list?place=mine&path=%2Fmany&head=1"));
        Assert.True(head.GetProperty("partial").GetBoolean());
        Assert.False(head.GetProperty("truncated").GetBoolean());
        var names = head.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("name").GetString()!).ToArray();
        Assert.Equal(200, names.Length);
        Assert.Equal(["zz", "datei-1.txt", "datei-2.txt", "datei-3.txt"], names[..4]);
        // the same entries stand first in the whole folder, so nothing moves when it arrives
        var all = J(await h.GetAsync("/api/files/list?place=mine&path=%2Fmany"));
        Assert.False(all.GetProperty("partial").GetBoolean());
        Assert.Equal(names, all.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("name").GetString()!).Take(200).ToArray());
        Assert.Equal(231, all.GetProperty("entries").GetArrayLength());
        Assert.False(J(await h.GetAsync("/api/files/list?place=mine&path=%2Ffew&head=1")).GetProperty("partial").GetBoolean());
    }

    [Fact]
    public async Task How_a_person_looks_at_their_files_is_kept_with_the_account_and_only_known_values()
    {
        await using var h = await ExplorerHost.StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/look", new { key = "view", value = "tiles" })).Status);
        Assert.Contains("data-look=\"{&quot;view&quot;:&quot;tiles&quot;}\"", (await h.GetAsync("/files")).Body);
        Assert.Contains("data-look=\"{}\"", (await h.GetAsync("/files", h.Member)).Body);          // another person's own
        Assert.NotEqual(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/look", new { key = "view", value = "<b>" })).Status);
        Assert.NotEqual(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/look", new { key = "lang", value = "en" })).Status);
    }

    [Fact]
    public async Task A_folder_and_files_come_as_one_zip_once_and_only_to_the_person_who_asked()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "trip/a.txt", "one");
        h.MineFile(h.AdminId, "trip/deep/ä.txt", "two");
        h.MineFile(h.AdminId, "trip/empty.txt", "");
        h.MineFile(h.AdminId, "b.txt", "three");
        h.MineFile(h.AdminId, "secret.txt", "no");
        File.CreateSymbolicLink(Path.Combine(h.Mine(h.AdminId), "trip", "out"), "/etc/passwd");
        File.CreateSymbolicLink(Path.Combine(h.Mine(h.AdminId), "trip", "in"), Path.Combine(h.Mine(h.AdminId), "secret.txt"));
        var ready = await h.PostJsonAsync("/api/files/zip", new { place = "mine", paths = new[] { "/trip", "/b.txt" } });
        Assert.Equal(HttpStatusCode.OK, ready.Status);
        Assert.Equal(4, J(ready).GetProperty("files").GetInt32());
        Assert.Equal(11, J(ready).GetProperty("bytes").GetInt64());
        Assert.Equal(1, J(ready).GetProperty("left").GetInt32());          // the link inside the place: said, not packed; the one that leads out is not shown anywhere
        var url = "/api/files/zip?ticket=" + J(ready).GetProperty("ticket").GetString();
        // the ticket is this person's, and trying it does not use it up
        Assert.Equal(HttpStatusCode.NotFound, (await h.GetAsync(url, h.Member)).Status);
        var zip = await h.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, zip.Status);
        Assert.Contains("attachment", zip.Headers["Content-Disposition"]);
        using (var a = new System.IO.Compression.ZipArchive(new MemoryStream(zip.Bytes)))
        {
            Assert.Equal(["b.txt", "trip/", "trip/a.txt", "trip/deep/", "trip/deep/ä.txt", "trip/empty.txt"], a.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal).ToArray());      // the links stay out
            using var text = new StreamReader(a.GetEntry("trip/deep/ä.txt")!.Open());
            Assert.Equal("two", await text.ReadToEndAsync());
        }
        // once
        Assert.Equal(HttpStatusCode.NotFound, (await h.GetAsync(url)).Status);
        // another person's path, a path out of the place, nothing chosen
        Assert.NotEqual(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/zip", new { place = "mine", paths = new[] { "/b.txt" } }, h.Member)).Status);
        Assert.NotEqual(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/zip", new { place = "mine", paths = new[] { "/../secret.key" } })).Status);
        Assert.NotEqual(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/zip", new { place = "mine", paths = Array.Empty<string>() })).Status);
    }

    [Fact]
    public async Task Save_refuses_an_existing_file_over_1_MiB_even_when_the_size_matches()
    {
        await using var h = await ExplorerHost.StartAsync();
        var big = new string('a', 1024 * 1024 + 1);
        var file = h.MineFile(h.AdminId, "big.txt", big);
        var refused = await h.PostJsonAsync("/api/files/save", new { place = "mine", path = "/big.txt", text = "small", size = big.Length });
        Assert.Equal("files.too_large", J(refused).GetProperty("error").GetString());
        Assert.Equal(big, File.ReadAllText(file));
    }

    [Fact]
    public async Task Pins_are_the_persons_own_and_are_no_access()
    {
        await using var h = await ExplorerHost.StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/pin", new { place = "mine", path = "/docs", pinned = true })).Status);
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/pin", new { place = "mine", path = "/docs", pinned = true })).Status);
        var a = J(await h.GetAsync("/api/files/pins", h.Admin));
        Assert.Equal(1, a.GetArrayLength());
        Assert.Equal("/docs", a[0].GetProperty("path").GetString());
        Assert.Equal(0, J(await h.GetAsync("/api/files/pins", h.Member)).GetArrayLength());
        // B unpinning the same folder removes nothing of A's
        await h.PostJsonAsync("/api/files/pin", new { place = "mine", path = "/docs", pinned = false }, h.Member);
        Assert.Equal(1, J(await h.GetAsync("/api/files/pins", h.Admin)).GetArrayLength());
        Assert.Equal(HttpStatusCode.BadRequest, (await h.PostJsonAsync("/api/files/pin", new { place = "mine", path = "../x", pinned = true })).Status);
        await h.PostJsonAsync("/api/files/pin", new { place = "mine", path = "/docs", pinned = false });
        Assert.Equal(0, J(await h.GetAsync("/api/files/pins", h.Admin)).GetArrayLength());
    }

    [Fact]
    public async Task The_start_page_lists_every_place_as_a_drive_and_the_recent_files_of_the_person_only()
    {
        await using var h = await ExplorerHost.StartAsync();
        // a recent file is a note of the person's own; the same path of the other person is another row (the files are there: a gone file is not listed)
        h.MineFile(h.AdminId, "docs/a.txt", "a"); h.SharedFile("b.txt", "b"); h.MineFile(h.MemberId, "secret.txt", "s");
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/opened", new { place = "mine", path = "/docs/a.txt" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/opened", new { place = "shared", path = "/b.txt" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/opened", new { place = "mine", path = "/docs/a.txt" })).Status);     // again: one line, newest first
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/opened", new { place = "mine", path = "/secret.txt" }, h.Member)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.PostJsonAsync("/api/files/opened", new { place = "mine", path = "../x" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.PostJsonAsync("/api/files/opened", new { place = "mine", path = "/" })).Status);

        var a = J(await h.GetAsync("/api/files/start", h.Admin));
        var recent = a.GetProperty("recent");
        Assert.Equal(2, recent.GetArrayLength());
        Assert.Equal("/docs/a.txt", recent[0].GetProperty("path").GetString());
        Assert.Equal("/b.txt", recent[1].GetProperty("path").GetString());
        var b = J(await h.GetAsync("/api/files/start", h.Member)).GetProperty("recent");
        Assert.Equal(1, b.GetArrayLength());
        Assert.Equal("/secret.txt", b[0].GetProperty("path").GetString());

        // one drive per own place: the disk of the data folder
        var drives = a.GetProperty("drives").EnumerateArray().ToDictionary(d => d.GetProperty("place").GetString()!);
        Assert.Equal(2, drives.Count);          // no machine is asked here (A4-1)
        Assert.True(drives["mine"].GetProperty("totalBytes").GetInt64() > 0);
        Assert.True(drives["shared"].GetProperty("freeBytes").GetInt64() >= 0);
    }

    [Fact]
    public async Task A_recent_file_that_is_gone_is_not_on_the_start_page()
    {
        await using var h = await ExplorerHost.StartAsync();
        var kept = h.MineFile(h.AdminId, "keep.txt", "k");
        var gone = h.MineFile(h.AdminId, "gone.txt", "g");
        foreach (var p in new[] { "/keep.txt", "/gone.txt" }) Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/opened", new { place = "mine", path = p })).Status);
        File.Delete(gone);        // deleted into the bin, moved or renamed: the note stays, the row must not
        var recent = J(await h.GetAsync("/api/files/start", h.Admin)).GetProperty("recent");
        Assert.Equal(1, recent.GetArrayLength());
        Assert.Equal("/keep.txt", recent[0].GetProperty("path").GetString());
        Assert.True(File.Exists(kept));
    }
}
