using System.Net;
using Base.Data;
using Files.Explorer;

namespace Files.Tests.Explorer;

/// <summary>
/// The releases for the AI (decision 93): a call through the tool door reaches only what lies in a folder its person released, on the cleaned path segment by segment and after links are followed; only a person releases; a release follows a rename and
/// ends with a delete. Made-up names (SEC-06).
/// </summary>
public sealed class ToolReleaseTests
{
    private static async Task<ExplorerHost> FamilyAsync()
    {
        var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "Fotos/sea.txt", "the sea");
        h.MineFile(h.AdminId, "Fotos2/neighbour.txt", "next door");
        h.MineFile(h.AdminId, "Trip/Fotos/inner.txt", "inner");
        h.MineFile(h.AdminId, "Trip/plan.txt", "the plan in the parent");
        return h;
    }

    private static async Task NotReleasedAsync(ExplorerHost h, string token, string tool, object arguments)
    {
        var r = await h.CallAsync(token, tool, arguments);
        Assert.True(r.Error, tool + " " + r.Text);
        Assert.Contains("files.not_released", r.Text);
        Assert.Contains("Release for the AI", r.Text);
    }

    [Fact]
    public async Task Nothing_is_released_at_the_start_and_a_place_shows_only_its_name()
    {
        await using var h = await FamilyAsync();
        h.HostFile("host1", "secret-name.txt", "machine");
        var token = await h.TokenAsync(h.AdminId);

        var places = await h.CallAsync(token, "read_places", new { });
        Assert.False(places.Error, places.Text);
        foreach (var place in ToolKit.Json(places.Text).GetProperty("places").EnumerateArray())
        {
            Assert.False(place.GetProperty("released").GetBoolean());
            Assert.All(place.EnumerateObject().Where(p => p.Name is not ("name" or "released")), p => Assert.Equal(System.Text.Json.JsonValueKind.Null, p.Value.ValueKind));
        }
        await NotReleasedAsync(h, token, "list_folder", new { place = "mine", path = "/" });
        await NotReleasedAsync(h, token, "list_folder", new { place = "host1", path = "/" });
        await NotReleasedAsync(h, token, "search_files", new { place = "mine", path = "/", query = "sea" });
        await NotReleasedAsync(h, token, "read_file_text", new { place = "mine", path = "/Fotos/sea.txt" });
        await NotReleasedAsync(h, token, "read_entry", new { place = "mine", path = "/" });
        await NotReleasedAsync(h, token, "read_recent", new { });
        await NotReleasedAsync(h, token, "list_trash", new { place = "mine" });
        await NotReleasedAsync(h, token, "list_links", new { });
        await NotReleasedAsync(h, token, "read_pins", new { });
        await NotReleasedAsync(h, token, "read_usage", new { });
        await NotReleasedAsync(h, token, "read_place_usage", new { value = "host1" });
        await NotReleasedAsync(h, token, "read_files_audit", new { });
        await NotReleasedAsync(h, token, "read_job", new { id = Guid.NewGuid() });
        await NotReleasedAsync(h, token, "read_machine_mode", new { });
        await NotReleasedAsync(h, token, "read_files_settings", new { });
        await NotReleasedAsync(h, token, "read_nas_wake", new { value = "host1" });
    }

    [Fact]
    public async Task A_folder_opens_neither_its_neighbour_nor_a_name_that_starts_the_same_nor_its_parent()
    {
        await using var h = await FamilyAsync();
        var token = await h.TokenAsync(h.AdminId);
        await h.ReleaseAsync(h.Admin, "mine", "/Fotos");
        await h.ReleaseAsync(h.Admin, "mine", "/Trip/Fotos");

        Assert.Contains("the sea", (await h.CallAsync(token, "read_file_text", new { place = "mine", path = "/Fotos/sea.txt" })).Text);
        await NotReleasedAsync(h, token, "list_folder", new { place = "mine", path = "/Fotos2" });
        await NotReleasedAsync(h, token, "read_file_text", new { place = "mine", path = "/Fotos2/neighbour.txt" });
        await NotReleasedAsync(h, token, "read_file_text", new { place = "mine", path = "/Trip/plan.txt" });
        await NotReleasedAsync(h, token, "read_entry", new { place = "mine", path = "/Trip/plan.txt" });
        await NotReleasedAsync(h, token, "read_file_text", new { place = "shared", path = "/Fotos/sea.txt" });

        // above a release there are only the names on the way, without size or time
        var root = await h.CallAsync(token, "list_folder", new { place = "mine", path = "/" });
        Assert.False(root.Error, root.Text);
        Assert.Equal(["Fotos", "Trip"], ToolKit.Json(root.Text).GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("name").GetString()!).ToArray());
        var parent = await h.CallAsync(token, "list_folder", new { place = "mine", path = "/Trip" });
        Assert.DoesNotContain("plan.txt", parent.Text);
        Assert.Contains("Fotos", parent.Text);

        // a search from above looks only into the released folders
        var search = await h.CallAsync(token, "search_files", new { place = "mine", path = "/", query = ".txt" });
        Assert.Contains("sea.txt", search.Text);
        Assert.Contains("inner.txt", search.Text);
        Assert.DoesNotContain("neighbour", search.Text);
        Assert.DoesNotContain("plan.txt", search.Text);

        // ".." is refused, not resolved; "/Fotos/../Fotos2" never gets there
        var dots = await h.CallAsync(token, "read_file_text", new { place = "mine", path = "/Fotos/../Fotos2/neighbour.txt" });
        Assert.True(dots.Error);
        Assert.DoesNotContain("next door", dots.Text);
    }

    [Fact]
    public async Task A_link_does_not_lead_out_of_a_release()
    {
        await using var h = await FamilyAsync();
        var mine = h.Mine(h.AdminId);
        File.CreateSymbolicLink(Path.Combine(mine, "Fotos", "out.txt"), Path.Combine(mine, "Trip", "plan.txt"));
        Directory.CreateSymbolicLink(Path.Combine(mine, "Fotos", "door"), Path.Combine(mine, "Trip"));
        var token = await h.TokenAsync(h.AdminId);
        await h.ReleaseAsync(h.Admin, "mine", "/Fotos");

        foreach (var path in new[] { "/Fotos/out.txt", "/Fotos/door/plan.txt" })
        {
            var read = await h.CallAsync(token, "read_file_text", new { place = "mine", path });
            Assert.True(read.Error, read.Text);
            Assert.DoesNotContain("the plan in the parent", read.Text);
        }
        await NotReleasedAsync(h, token, "list_folder", new { place = "mine", path = "/Fotos/door" });
        var search = await h.CallAsync(token, "search_files", new { place = "mine", path = "/Fotos", query = "plan" });
        Assert.DoesNotContain("plan.txt", search.Text);
        // the link stands in the list with its name only
        var list = await h.CallAsync(token, "list_folder", new { place = "mine", path = "/Fotos" });
        var link = ToolKit.Json(list.Text).GetProperty("entries").EnumerateArray().Single(e => e.GetProperty("name").GetString() == "out.txt");
        Assert.Equal(0, link.GetProperty("size").GetInt64());

        // on a machine a path through a link is not followed at all, unless the whole machine is released
        h.HostFile("host1", "open/note.txt", "open note");
        h.HostFile("host1", "closed/key.txt", "closed words");
        Directory.CreateSymbolicLink(h.HostPath("host1", "open/door"), h.HostPath("host1", "closed"));
        await h.ReleaseAsync(h.Admin, "host1", "/open");
        Assert.Contains("open note", (await h.CallAsync(token, "read_file_text", new { place = "host1", path = "/open/note.txt" })).Text);
        await NotReleasedAsync(h, token, "read_file_text", new { place = "host1", path = "/open/door/key.txt" });
        await NotReleasedAsync(h, token, "list_folder", new { place = "host1", path = "/open/door" });
        await NotReleasedAsync(h, token, "read_file_text", new { place = "host1", path = "/open/..\\closed/key.txt" });
    }

    [Fact]
    public async Task One_persons_release_opens_nothing_for_another_and_only_a_person_releases()
    {
        await using var h = await FamilyAsync();
        h.SharedFile("Fotos/all.txt", "shared");
        var a = await h.TokenAsync(h.AdminId);
        var b = await h.TokenAsync(h.MemberId);
        await h.ReleaseAsync(h.Member, "shared", "/Fotos");
        await h.ReleaseAsync(h.Member, "mine", "/");

        await NotReleasedAsync(h, a, "read_file_text", new { place = "shared", path = "/Fotos/all.txt" });
        await NotReleasedAsync(h, a, "read_file_text", new { place = "mine", path = "/Fotos/sea.txt" });
        Assert.False((await h.CallAsync(b, "read_file_text", new { place = "shared", path = "/Fotos/all.txt" })).Error);
        Assert.DoesNotContain("the sea", (await h.CallAsync(b, "read_file_text", new { place = "mine", path = "/Fotos/sea.txt" })).Text);
        Assert.Empty(await h.ReleasesAsync(h.Admin));

        // no token releases: not through the browser's door, not through the service, and no tool does it
        var door = new HttpRequestMessage(HttpMethod.Post, "/api/files/ai") { Content = new StringContent("{\"place\":\"mine\",\"path\":\"/\",\"released\":true}", System.Text.Encoding.UTF8, "application/json") };
        door.Headers.Add("Authorization", "Bearer " + a);
        door.Headers.Add("X-Base", "1");
        Assert.NotEqual(HttpStatusCode.OK, (await h.SendAsync(door)).Status);
        var asAi = await h.AsAiAsync<SetAiRelease, AiReleaseInput, Base.Service.None>(a, new AiReleaseInput("mine", "/", true));
        Assert.Equal("files.ai_person_only", asAi.Error!.Code);
        Assert.Empty(await h.ReleasesAsync(h.Admin));
    }

    [Fact]
    public async Task A_release_follows_the_folder_and_ends_with_it()
    {
        await using var h = await FamilyAsync();
        await h.ReleaseAsync(h.Admin, "mine", "/Trip/Fotos");
        await h.ReleaseAsync(h.Admin, "mine", "/Fotos");

        var renamed = await h.ScriptAsync("/api/files/rename", h.Admin, new { place = "mine", path = "/Trip", name = "Journey", overwrite = false });
        Assert.True(renamed.Status == HttpStatusCode.OK, renamed.Body);
        Assert.Equal(["mine:/Fotos", "mine:/Journey/Fotos"], await h.ReleasesAsync(h.Admin));

        var deleted = await h.ScriptAsync("/api/files/delete", h.Admin, new { place = "mine", paths = new[] { "/Journey" }, recursive = true });
        Assert.True(deleted.Status == HttpStatusCode.OK, deleted.Body);
        Assert.Equal(["mine:/Fotos"], await h.ReleasesAsync(h.Admin));

        await h.ReleaseAsync(h.Admin, "mine", "/Fotos", released: false);
        Assert.Empty(await h.ReleasesAsync(h.Admin));
    }

    [Fact]
    public async Task Both_ends_of_a_copy_and_a_move_must_be_released()
    {
        await using var h = await FamilyAsync();
        var token = await h.TokenAsync(h.AdminId);
        await h.ReleaseAsync(h.Admin, "mine", "/Fotos");
        await h.FreeAsync(h.AdminId, "copy", "move");

        await NotReleasedAsync(h, token, "copy", new { place = "mine", paths = new[] { "/Fotos/sea.txt" }, targetDir = "/Fotos2" });
        await NotReleasedAsync(h, token, "copy", new { place = "mine", paths = new[] { "/Fotos2/neighbour.txt" }, targetDir = "/Fotos" });
        await NotReleasedAsync(h, token, "copy", new { place = "mine", paths = new[] { "/Fotos/sea.txt" }, targetDir = "/", targetPlace = "shared" });
        await NotReleasedAsync(h, token, "move", new { place = "mine", paths = new[] { "/Fotos/sea.txt" }, targetDir = "/Trip" });
        Assert.False(File.Exists(Path.Combine(h.Mine(h.AdminId), "Fotos2", "sea.txt")));
        Assert.True(File.Exists(Path.Combine(h.Mine(h.AdminId), "Fotos", "sea.txt")));
    }

    [Fact]
    public async Task On_a_machine_a_rename_or_delete_moves_only_the_releases_of_who_did_it()
    {
        await using var h = await FamilyAsync();
        await h.WriteOnAsync();
        foreach (var file in new[] { "dir/a.txt", "gone/b.txt" }) h.HostFile("host1", file, file);
        h.SharedFile("dir/a.txt", "a");
        h.SharedFile("gone/b.txt", "b");
        foreach (var session in new[] { h.Admin, h.Member })
            foreach (var (place, path) in new[] { ("host1", "/dir"), ("host1", "/gone"), ("shared", "/dir"), ("shared", "/gone") })
                await h.ReleaseAsync(session, place, path);

        foreach (var place in new[] { "host1", "shared" })
        {
            var renamed = await h.ScriptAsync("/api/files/rename", h.Admin, new { place, path = "/dir", name = "moved", overwrite = false });
            Assert.True(renamed.Status == HttpStatusCode.OK, renamed.Body);
        }
        foreach (var place in new[] { "host1", "shared" })
        {
            var deleted = await h.ScriptAsync("/api/files/delete", h.Admin, new { place, paths = new[] { "/gone" }, recursive = true });
            Assert.True(deleted.Status == HttpStatusCode.OK, deleted.Body);
            var job = ToolKit.Json(deleted.Body).GetProperty("job").GetString()!;
            for (var i = 0; i < 100 && (await h.GetAsync("/api/files/job?id=" + job, h.Admin)).Body.Contains("\"running\""); i++) await Task.Delay(50);
        }

        // Shared is one folder of everybody: every release goes with it. A machine's releases are the person's own.
        Assert.Equal(["host1:/moved", "shared:/moved"], await h.ReleasesAsync(h.Admin));
        Assert.Equal(["host1:/dir", "host1:/gone", "shared:/moved"], await h.ReleasesAsync(h.Member));
    }

    [Fact]
    public async Task A_link_that_leads_out_of_the_release_is_not_renamed_copied_or_moved()
    {
        await using var h = await FamilyAsync();
        await h.WriteOnAsync();
        var mine = h.Mine(h.AdminId);
        File.CreateSymbolicLink(Path.Combine(mine, "Fotos", "out.txt"), Path.Combine(mine, "Trip", "plan.txt"));
        Directory.CreateSymbolicLink(Path.Combine(mine, "Fotos", "door"), Path.Combine(mine, "Trip"));
        File.CreateSymbolicLink(Path.Combine(mine, "Fotos", "near.txt"), Path.Combine(mine, "Fotos", "sea.txt"));
        h.HostFile("host1", "open/note.txt", "note");
        h.HostFile("host1", "closed/key.txt", "closed words");
        File.CreateSymbolicLink(h.HostPath("host1", "open/key"), h.HostPath("host1", "closed/key.txt"));
        Directory.CreateDirectory(Path.Combine(mine, "Fotos", "sub"));
        Directory.CreateDirectory(h.HostPath("host1", "open/sub"));
        var token = await h.TokenAsync(h.AdminId);
        await h.ReleaseAsync(h.Admin, "mine", "/Fotos");
        await h.ReleaseAsync(h.Admin, "host1", "/open");
        await h.FreeAsync(h.AdminId, "rename", "copy", "move");

        foreach (var (place, path) in new[] { ("mine", "/Fotos/out.txt"), ("mine", "/Fotos/door"), ("host1", "/open/key") })
        {
            var folder = RemotePath.Parent(path);
            await NotReleasedAsync(h, token, "rename", new { place, path, name = "renamed" });
            await NotReleasedAsync(h, token, "copy", new { place, paths = new[] { path }, targetDir = folder + "/sub" });
            await NotReleasedAsync(h, token, "move", new { place, paths = new[] { path }, targetDir = folder + "/sub" });
        }
        Assert.NotNull(new FileInfo(Path.Combine(mine, "Fotos", "out.txt")).LinkTarget);
        Assert.NotNull(new FileInfo(Path.Combine(mine, "Fotos", "door")).LinkTarget);
        Assert.NotNull(new FileInfo(h.HostPath("host1", "open/key")).LinkTarget);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(mine, "Fotos", "sub")));
        // a link that stays inside is renamed as before
        var near = await h.CallAsync(token, "rename", new { place = "mine", path = "/Fotos/near.txt", name = "close.txt" });
        Assert.False(near.Error, near.Text);
    }

    [Fact]
    public async Task A_rename_or_delete_through_a_link_to_a_folder_counts_where_the_entry_really_lies()
    {
        await using var h = await FamilyAsync();
        var mine = h.Mine(h.AdminId);
        h.MineFile(h.AdminId, "Trip/shared.txt", "shared words");
        Directory.CreateSymbolicLink(Path.Combine(mine, "door"), Path.Combine(mine, "Trip"));
        await h.ReleaseAsync(h.Admin, "mine", "/Trip/Fotos");
        var link = Guid.NewGuid();
        await h.Kit.Data.ExecAsync("insert into files_links (id, user_id, place_id, path, token_hash, created_at, expires_at, size, modified_at) values ($1, $2, 'mine', '/Trip/shared.txt', $3, now(), now() + interval '1 day', 1, now())",
            CancellationToken.None, link, h.AdminId, System.Security.Cryptography.SHA256.HashData(link.ToByteArray()));

        var renamed = await h.ScriptAsync("/api/files/rename", h.Admin, new { place = "mine", path = "/door/Fotos", name = "Album", overwrite = false });
        Assert.True(renamed.Status == HttpStatusCode.OK, renamed.Body);
        Assert.Equal(["mine:/Trip/Album"], await h.ReleasesAsync(h.Admin));

        var deleted = await h.ScriptAsync("/api/files/delete", h.Admin, new { place = "mine", paths = new[] { "/door/Album", "/door/shared.txt" }, recursive = true });
        Assert.True(deleted.Status == HttpStatusCode.OK, deleted.Body);
        Assert.Empty(await h.ReleasesAsync(h.Admin));
        Assert.Equal(0L, await h.CountAsync("select count(*) from files_links"));
    }

    [Fact]
    public async Task Every_caller_that_is_not_the_browser_reaches_only_what_is_released()
    {
        await using var h = await FamilyAsync();
        var token = await h.TokenAsync(h.AdminId);
        await h.ReleaseAsync(h.Admin, "mine", "/Fotos");

        foreach (var via in Enum.GetValues<Base.Service.Via>().Where(v => v != Base.Service.Via.Browser))
        {
            var closed = await h.AsAiAsync<ReadFileText, FileInput, TextView>(token, new FileInput("mine", "/Trip/plan.txt", null), via);
            Assert.False(closed.Ok, via.ToString());
            Assert.Equal("files.not_released", closed.Error!.Code);
            Assert.True((await h.AsAiAsync<ReadFileText, FileInput, TextView>(token, new FileInput("mine", "/Fotos/sea.txt", null), via)).Ok, via.ToString());
            Assert.Equal("files.ai_person_only", (await h.AsAiAsync<SetAiRelease, AiReleaseInput, Base.Service.None>(token, new AiReleaseInput("mine", "/", true), via)).Error!.Code);
        }
    }
}
