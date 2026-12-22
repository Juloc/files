using System.Net;
using Base.Data;
using Files.Explorer;

namespace Files.Tests.Explorer;

/// <summary>
/// With only a folder released, every list of the AI shows that folder's things and nothing of the rest (decisions 93 and 104); and a release belongs to the folder it was given for. Made-up names (SEC-06).
/// </summary>
public sealed class ToolFilterTests
{
    /// <summary>The person has the same things in the released folder "/Fotos" and in "/Trip", which is not released; the released folder is the only release.</summary>
    private static async Task<(ExplorerHost Host, string Token)> StartAsync()
    {
        var h = await ExplorerHost.StartAsync();
        foreach (var file in new[] { "Fotos/in.txt", "Fotos/in-bin.txt", "Trip/out.txt", "Trip/out-bin.txt" }) h.MineFile(h.AdminId, file, file);
        Directory.CreateDirectory(Path.Combine(h.Mine(h.AdminId), "Fotos", "copies"));
        Directory.CreateDirectory(Path.Combine(h.Mine(h.AdminId), "Trip", "copies"));
        await h.ReleaseAsync(h.Admin, "mine", "/Fotos");
        return (h, await h.TokenAsync(h.AdminId));
    }

    private static async Task<string> SaysAsync(ExplorerHost h, string token, string tool, object arguments)
    {
        var r = await h.CallAsync(token, tool, arguments);
        Assert.False(r.Error, tool + " " + r.Text);
        return r.Text;
    }

    private static async Task RefusedAsync(ExplorerHost h, string token, string tool, object arguments)
    {
        var r = await h.CallAsync(token, tool, arguments);
        Assert.True(r.Error, tool + " " + r.Text);
        Assert.Contains("not_released", r.Text);
    }

    private static async Task ScriptedAsync(ExplorerHost h, string url, object body)
    {
        var r = await h.ScriptAsync(url, h.Admin, body);
        Assert.True(r.Status == HttpStatusCode.OK, r.Body);
    }

    [Fact]
    public async Task The_recycle_bin_shows_only_what_was_in_a_released_folder()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        await ScriptedAsync(h, "/api/files/delete", new { place = "mine", paths = new[] { "/Fotos/in-bin.txt", "/Trip/out-bin.txt" }, recursive = false });

        var bin = await SaysAsync(h, token, "list_trash", new { place = "mine" });

        Assert.Contains("in-bin.txt", bin);
        Assert.DoesNotContain("out-bin.txt", bin);
    }

    [Fact]
    public async Task The_links_shown_and_ended_are_those_of_released_files()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        var ids = new Dictionary<string, Guid>();
        foreach (var path in new[] { "/Fotos/in.txt", "/Trip/out.txt" })
        {
            var id = ids[path] = Guid.NewGuid();
            await h.Kit.Data.ExecAsync("insert into files_links (id, user_id, place_id, path, token_hash, created_at, expires_at, size, modified_at) values ($1, $2, 'mine', $3, $4, now(), now() + interval '1 day', 1, now())",
                CancellationToken.None, id, h.AdminId, path, System.Security.Cryptography.SHA256.HashData(id.ToByteArray()));
        }

        var links = await SaysAsync(h, token, "list_links", new { });

        Assert.Contains("in.txt", links);
        Assert.DoesNotContain("out.txt", links);
        await h.FreeAsAsync(h.AdminId, "free", "end_link");
        await RefusedAsync(h, token, "end_link", new { id = ids["/Trip/out.txt"] });
        Assert.Equal(2L, await h.CountAsync("select count(*) from files_links"));
    }

    [Fact]
    public async Task The_recent_files_are_those_of_released_folders()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        foreach (var path in new[] { "/Fotos/in.txt", "/Trip/out.txt" }) await ScriptedAsync(h, "/api/files/opened", new { place = "mine", path });

        var recent = await SaysAsync(h, token, "read_recent", new { });

        Assert.Contains("in.txt", recent);
        Assert.DoesNotContain("out.txt", recent);
    }

    [Fact]
    public async Task The_favourites_are_those_of_released_folders()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        foreach (var path in new[] { "/Fotos/copies", "/Trip/copies" }) await ScriptedAsync(h, "/api/files/pin", new { place = "mine", path, pinned = true });

        var pins = await SaysAsync(h, token, "read_pins", new { });

        Assert.Contains("/Fotos/copies", pins);
        Assert.DoesNotContain("Trip", pins);
    }

    [Fact]
    public async Task A_job_is_told_only_when_all_it_works_on_is_released()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        async Task<string> CopyAsync(string path, string dir)
        {
            var r = await h.ScriptAsync("/api/files/copy", h.Admin, new { place = "mine", paths = new[] { path }, targetPlace = "mine", targetDir = dir, move = false, overwrite = false });
            return ToolKit.Json(r.Body).GetProperty("job").GetString()!;
        }
        var inside = await CopyAsync("/Fotos/in.txt", "/Fotos/copies");
        var outside = await CopyAsync("/Trip/out.txt", "/Trip/copies");

        await SaysAsync(h, token, "read_job", new { id = inside });
        await RefusedAsync(h, token, "read_job", new { id = outside });
        await h.FreeAsAsync(h.AdminId, "free", "cancel_job");
        await RefusedAsync(h, token, "cancel_job", new { id = outside });
    }

    [Fact]
    public async Task The_history_tells_only_of_released_folders()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        foreach (var folder in new[] { "Fotos", "Trip" }) await ScriptedAsync(h, "/api/files/mkdir", new { place = "mine", dir = "/" + folder, name = "made-in-" + folder });

        var history = await SaysAsync(h, token, "read_files_audit", new { limit = 200 });

        Assert.Contains("made-in-Fotos", history);
        Assert.DoesNotContain("made-in-Trip", history);
    }

    [Fact]
    public async Task The_numbers_of_a_place_are_told_only_when_it_is_released_as_a_whole()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        h.HostFile("host1", "open/a.txt", "a");
        await h.ReleaseAsync(h.Admin, "host1", "/open");

        Assert.Equal("[]", await SaysAsync(h, token, "read_usage", new { }));
        await RefusedAsync(h, token, "read_place_usage", new { value = "host1" });

        await h.ReleaseAsync(h.Admin, "mine", "/");
        await h.ReleaseAsync(h.Admin, "host1", "/");
        Assert.Contains("\"mine\"", await SaysAsync(h, token, "read_usage", new { }));
        Assert.Contains("600000000000", await SaysAsync(h, token, "read_place_usage", new { value = "host1" }));
    }

    [Fact]
    public async Task A_release_does_not_come_back_with_another_folder_at_its_path()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        var mine = h.Mine(h.AdminId);
        var fotos = Path.Combine(mine, "Fotos");
        await SaysAsync(h, token, "read_file_text", new { place = "mine", path = "/Fotos/in.txt" });

        // another folder renamed into the path, outside Files
        Directory.Move(fotos, Path.Combine(mine, "former"));
        Directory.Move(Path.Combine(mine, "Trip"), fotos);
        await RefusedAsync(h, token, "read_file_text", new { place = "mine", path = "/Fotos/out.txt" });
        await RefusedAsync(h, token, "list_folder", new { place = "mine", path = "/Fotos" });
        Assert.Empty(await h.ReleasesAsync(h.Admin));

        // deleted and made again, outside Files
        Directory.Delete(fotos, recursive: true);
        await Task.Delay(50);
        h.MineFile(h.AdminId, "Fotos/new.txt", "made again");
        await RefusedAsync(h, token, "read_file_text", new { place = "mine", path = "/Fotos/new.txt" });

        // released again, it is this folder
        await h.ReleaseAsync(h.Admin, "mine", "/Fotos");
        await SaysAsync(h, token, "read_file_text", new { place = "mine", path = "/Fotos/new.txt" });
    }
}
