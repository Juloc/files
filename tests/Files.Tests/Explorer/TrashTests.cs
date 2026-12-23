using Base.Data;
using System.Net;
using System.Text.Json;
using Files.Trash;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Explorer;

/// <summary>
/// The recycle bin of the app's own places (decision 47): a delete moves the item to the bin and the list no longer shows it, a restore brings it back (a taken name gets " (2)"), the bin of My files is the person's own and the one of Shared is for everybody,
/// "delete forever" removes the bytes, the sweep removes only what is older than 30 days, and a forged row cannot make a restore leave the place. Everything is made up (SEC-06).
/// </summary>
public sealed class TrashTests
{
    private static JsonElement J(ExplorerHost.R r) => JsonDocument.Parse(r.Body).RootElement;

    private static async Task<Guid[]> DeleteAsync(ExplorerHost h, string place, string[] paths, bool recursive = false, string? session = null)
    {
        var started = await h.PostJsonAsync("/api/files/delete", new { place, paths, recursive }, session);
        Assert.Equal(HttpStatusCode.OK, started.Status);
        var job = J(started).GetProperty("job").GetString()!;
        for (var i = 0; i < 100; i++)
        {
            var state = J(await h.GetAsync("/api/files/job?id=" + job, session)).GetProperty("state").GetString();
            if (state != "running") { Assert.Equal("done", state); break; }
            await Task.Delay(50);
        }
        return J(started).GetProperty("trash").EnumerateArray().Select(e => e.GetGuid()).ToArray();
    }

    private static async Task<JsonElement[]> ItemsAsync(ExplorerHost h, string place, string? session = null)
    {
        var r = await h.GetAsync("/api/files/trash?place=" + place, session);
        Assert.Equal(HttpStatusCode.OK, r.Status);
        return [.. J(r).GetProperty("items").EnumerateArray()];
    }

    private static string[] Names(ExplorerHost.R r) => [.. J(r).GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("name").GetString()!)];

    private static string Bin(ExplorerHost h, string place) => Path.Combine(h.Root, "data", "trash", place);

    [Fact]
    public async Task A_delete_moves_the_item_to_the_bin_and_it_is_gone_from_the_list()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "docs/a.txt", "one");
        h.MineFile(h.AdminId, "keep.txt", "k");
        var ids = await DeleteAsync(h, "mine", ["/docs"], recursive: true);
        Assert.Single(ids);
        Assert.Equal(["keep.txt"], Names(await h.GetAsync("/api/files/list?place=mine&path=%2F")));
        Assert.False(Directory.Exists(Path.Combine(h.Mine(h.AdminId), "docs")));
        var item = (await ItemsAsync(h, "mine")).Single();
        Assert.Equal(ids[0], item.GetProperty("id").GetGuid());
        Assert.Equal("docs", item.GetProperty("name").GetString());
        Assert.Equal("/docs", item.GetProperty("path").GetString());
        Assert.True(item.GetProperty("dir").GetBoolean());
        Assert.Equal(3, item.GetProperty("size").GetInt64());
        Assert.True(item.GetProperty("purge").GetDateTimeOffset() > item.GetProperty("deleted").GetDateTimeOffset().AddDays(29));
        // the bytes are in the bin, outside both places
        Assert.True(File.Exists(Path.Combine(Bin(h, "mine"), ids[0].ToString("N"), "docs", "a.txt")));
        // a folder with content still needs the word "recursive"; the file stays where it is
        h.MineFile(h.AdminId, "full/x.txt", "x");
        var refused = await h.PostJsonAsync("/api/files/delete", new { place = "mine", paths = new[] { "/full" }, recursive = false });
        Assert.Equal(HttpStatusCode.OK, refused.Status);
        Assert.Empty(J(refused).GetProperty("trash").EnumerateArray());
        Assert.True(File.Exists(Path.Combine(h.Mine(h.AdminId), "full", "x.txt")));
    }

    [Fact]
    public async Task What_a_save_or_an_upload_replaces_goes_to_the_bin_and_comes_back_beside_the_new_one()
    {
        await using var h = await ExplorerHost.StartAsync();
        var file = h.MineFile(h.AdminId, "n.txt", "old");
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/save", new { place = "mine", path = "/n.txt", text = "second", size = 3 })).Status);
        Assert.Equal("second", File.ReadAllText(file));
        var kept = Assert.Single(await ItemsAsync(h, "mine"));
        Assert.Equal("/n.txt", kept.GetProperty("path").GetString());
        Assert.Equal(3, kept.GetProperty("size").GetInt64());
        // an upload that may replace does the same, one that may not leaves everything
        Assert.NotEqual(HttpStatusCode.OK, (await h.UploadAsync("mine", "/", "n.txt", "third"u8.ToArray())).Status);
        Assert.Single(await ItemsAsync(h, "mine"));
        Assert.Equal(HttpStatusCode.OK, (await h.UploadAsync("mine", "/", "n.txt", "third"u8.ToArray(), overwrite: true)).Status);
        Assert.Equal("third", File.ReadAllText(file));
        Assert.Equal(2, (await ItemsAsync(h, "mine")).Length);
        // a new file has no former one
        Assert.Equal(HttpStatusCode.OK, (await h.UploadAsync("mine", "/", "new.txt", "x"u8.ToArray(), overwrite: true)).Status);
        Assert.Equal(2, (await ItemsAsync(h, "mine")).Length);
        // a save that is refused keeps the file where it is and puts nothing into the bin
        Assert.NotEqual(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/save", new { place = "mine", path = "/n.txt", text = "late", size = 3 })).Status);
        Assert.Equal("third", File.ReadAllText(file));
        Assert.Equal(2, (await ItemsAsync(h, "mine")).Length);
        // the former one comes back beside the new one
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/trash/restore", new { ids = new[] { kept.GetProperty("id").GetGuid() } })).Status);
        Assert.Equal("old", File.ReadAllText(Path.Combine(h.Mine(h.AdminId), "n (2).txt")));
        Assert.Equal("third", File.ReadAllText(file));
    }

    private static async Task PasteAsync(ExplorerHost h, object what, string? session = null)
    {
        var started = await h.PostJsonAsync("/api/files/copy", what, session);
        Assert.Equal(HttpStatusCode.OK, started.Status);
        for (var i = 0; i < 200; i++)
        {
            var job = J(await h.GetAsync("/api/files/job?id=" + J(started).GetProperty("job").GetString(), session));
            if (job.GetProperty("state").GetString() != "running") { Assert.Equal("done", job.GetProperty("state").GetString()); return; }
            await Task.Delay(50);
        }
        Assert.Fail("the job did not end");
    }

    /// <summary>A folder pasted onto a folder of the same name is merged, and every file it replaces is counted before and lies in the bin after (decision 127).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_folder_pasted_onto_its_namesake_keeps_every_replaced_file_in_the_bin(bool move)
    {
        await using var h = await ExplorerHost.StartAsync();
        string Mine(string path) => Path.Combine(h.Mine(h.AdminId), path);
        h.MineFile(h.AdminId, "from/Fotos/a.jpg", "new a"); h.MineFile(h.AdminId, "from/Fotos/deep/b.jpg", "new b"); h.MineFile(h.AdminId, "from/Fotos/c.jpg", "new c");
        h.MineFile(h.AdminId, "Fotos/a.jpg", "old a"); h.MineFile(h.AdminId, "Fotos/deep/b.jpg", "old b"); h.MineFile(h.AdminId, "Fotos/d.jpg", "stays");
        var what = new { place = "mine", paths = new[] { "/from/Fotos" }, targetPlace = "mine", targetDir = "/", move };
        var taken = J(await h.PostJsonAsync("/api/files/taken", what));
        Assert.Equal((2, true, true), (taken.GetProperty("files").GetInt32(), taken.GetProperty("merges").GetBoolean(), taken.GetProperty("bin").GetBoolean()));
        Assert.Empty(await ItemsAsync(h, "mine"));          // the question alone changes nothing
        await PasteAsync(h, new { what.place, what.paths, what.targetPlace, what.targetDir, move, overwrite = true });
        Assert.Equal(["new a", "new b", "new c", "stays"], new[] { "Fotos/a.jpg", "Fotos/deep/b.jpg", "Fotos/c.jpg", "Fotos/d.jpg" }.Select(x => File.ReadAllText(Mine(x))));
        Assert.Equal(!move, File.Exists(Mine("from/Fotos/a.jpg")));
        var kept = await ItemsAsync(h, "mine");
        Assert.Equal(["/Fotos/a.jpg", "/Fotos/deep/b.jpg"], kept.Select(k => k.GetProperty("path").GetString()!).Order(StringComparer.Ordinal));
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/trash/restore", new { ids = kept.Select(k => k.GetProperty("id").GetGuid()).ToArray() })).Status);
        Assert.Equal(["old a", "old b"], new[] { "Fotos/a (2).jpg", "Fotos/deep/b (2).jpg" }.Select(x => File.ReadAllText(Mine(x))));
    }

    /// <summary>In Shared the replaced file may be another person's: it lies in the bin of Shared, where its owner finds it too.</summary>
    [Fact]
    public async Task A_paste_in_shared_keeps_the_file_of_another_person_in_the_bin()
    {
        await using var h = await ExplorerHost.StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/mkdir", new { place = "shared", dir = "/", name = "Fotos" }, h.Member)).Status);
        Assert.Equal(HttpStatusCode.OK, (await h.UploadAsync("shared", "/Fotos", "a.jpg", "of the member"u8.ToArray(), token: h.Member)).Status);
        h.MineFile(h.AdminId, "Fotos/a.jpg", "of the admin"); h.MineFile(h.AdminId, "one.txt", "one");
        await PasteAsync(h, new { place = "mine", paths = new[] { "/Fotos", "/one.txt" }, targetPlace = "shared", targetDir = "/", move = false, overwrite = true });
        Assert.Equal("of the admin", File.ReadAllText(Path.Combine(h.Shared, "Fotos", "a.jpg")));
        var kept = Assert.Single(await ItemsAsync(h, "shared", h.Member));
        Assert.Equal("/Fotos/a.jpg", kept.GetProperty("path").GetString());
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/trash/restore", new { ids = new[] { kept.GetProperty("id").GetGuid() } }, h.Member)).Status);
        Assert.Equal("of the member", File.ReadAllText(Path.Combine(h.Shared, "Fotos", "a (2).jpg")));
    }

    /// <summary>One file cut onto its namesake is a rename on the disk, and a rename onto a taken name may replace too: both keep the former file.</summary>
    [Fact]
    public async Task A_move_and_a_rename_onto_a_taken_name_keep_the_former_file_in_the_bin()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "from/n.txt", "new"); var file = h.MineFile(h.AdminId, "n.txt", "old"); h.MineFile(h.AdminId, "m.txt", "third");
        var what = new { place = "mine", paths = new[] { "/from/n.txt" }, targetPlace = "mine", targetDir = "/", move = true, overwrite = true };
        var taken = J(await h.PostJsonAsync("/api/files/taken", what));
        Assert.Equal((1, "n.txt", false), (taken.GetProperty("files").GetInt32(), taken.GetProperty("first").GetString(), taken.GetProperty("merges").GetBoolean()));
        await PasteAsync(h, what);
        Assert.Equal("new", File.ReadAllText(file));
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/rename", new { place = "mine", path = "/m.txt", name = "n.txt", overwrite = true })).Status);
        Assert.Equal("third", File.ReadAllText(file));
        Assert.Equal([3L, 3L], (await ItemsAsync(h, "mine")).Select(k => k.GetProperty("size").GetInt64()));
    }

    [Fact]
    public async Task A_machine_keeps_the_permanent_delete_and_has_no_bin()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("host1", "gone.txt", "x");
        await h.WriteOnAsync();
        var started = await h.PostJsonAsync("/api/files/delete", new { place = "host1", paths = new[] { "/gone.txt" }, recursive = false });
        Assert.Equal(HttpStatusCode.OK, started.Status);
        Assert.Empty(J(started).GetProperty("trash").EnumerateArray());
        for (var i = 0; i < 100 && File.Exists(h.HostPath("host1", "gone.txt")); i++) await Task.Delay(50);
        Assert.False(File.Exists(h.HostPath("host1", "gone.txt")));
        Assert.Equal(0, await h.CountAsync("select count(*) from files_trash"));
        var list = await h.GetAsync("/api/files/trash?place=host1");
        Assert.Equal(HttpStatusCode.BadRequest, list.Status);
        Assert.Equal("files.trash_place", J(list).GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_restore_brings_the_item_back_at_its_path_and_a_taken_name_gets_a_number()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "sub/a.txt", "old");
        h.MineFile(h.AdminId, "b.txt", "b");
        var ids = await DeleteAsync(h, "mine", ["/sub/a.txt", "/b.txt"]);
        Assert.Equal(2, ids.Length);
        // a.txt comes back at its path
        var back = await h.PostJsonAsync("/api/files/trash/restore", new { ids = new[] { ids[0] } });
        Assert.Equal(HttpStatusCode.OK, back.Status);
        var restored = J(back).GetProperty("restored")[0];
        Assert.Equal("/sub/a.txt", restored.GetProperty("path").GetString());
        Assert.Equal("old", File.ReadAllText(Path.Combine(h.Mine(h.AdminId), "sub", "a.txt")));
        Assert.Single(await ItemsAsync(h, "mine"));
        // the name b.txt is taken by a new file: the old one comes back as "b (2).txt"
        h.MineFile(h.AdminId, "b.txt", "new");
        var second = J(await h.PostJsonAsync("/api/files/trash/restore", new { ids = new[] { ids[1] } })).GetProperty("restored")[0];
        Assert.Equal("/b (2).txt", second.GetProperty("path").GetString());
        Assert.Equal("new", File.ReadAllText(Path.Combine(h.Mine(h.AdminId), "b.txt")));
        Assert.Equal("b", File.ReadAllText(Path.Combine(h.Mine(h.AdminId), "b (2).txt")));
        Assert.Empty(await ItemsAsync(h, "mine"));
        Assert.Empty(Directory.GetFileSystemEntries(Bin(h, "mine")));
        // a folder whose parent is gone is made again; a second restore of the same id is not there
        h.MineFile(h.AdminId, "gone/deep/f.txt", "f");
        var f = await DeleteAsync(h, "mine", ["/gone/deep/f.txt"]);
        await DeleteAsync(h, "mine", ["/gone"], recursive: true);
        Assert.Equal("/gone/deep/f.txt", J(await h.PostJsonAsync("/api/files/trash/restore", new { ids = f })).GetProperty("restored")[0].GetProperty("path").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await h.PostJsonAsync("/api/files/trash/restore", new { ids = f })).Status);
    }

    [Fact]
    public async Task Another_person_can_neither_list_nor_restore_nor_remove_my_bin()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "secret.txt", "s");
        var ids = await DeleteAsync(h, "mine", ["/secret.txt"]);
        Assert.Empty(await ItemsAsync(h, "mine", h.Member));
        Assert.Equal(HttpStatusCode.NotFound, (await h.PostJsonAsync("/api/files/trash/restore", new { ids }, h.Member)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await h.PostJsonAsync("/api/files/trash/delete", new { ids }, h.Member)).Status);
        var all = await h.PostJsonAsync("/api/files/trash/delete", new { place = "mine", all = true }, h.Member);
        Assert.Equal(0, J(all).GetProperty("deleted").GetInt32());
        Assert.Single(await ItemsAsync(h, "mine"));
        Assert.False(File.Exists(Path.Combine(h.Mine(h.MemberId), "secret.txt")));
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.AnonymousGetAsync("/api/files/trash?place=mine")).Status);
        // a row of "mine" that is named as shared is no way in: the place is part of the row
        Assert.Equal(1, await h.CountAsync("select count(*) from files_trash where place_id = 'mine'"));
    }

    [Fact]
    public async Task The_bin_of_Shared_is_seen_and_restored_by_everybody_who_may_write_Shared()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.SharedFile("team/plan.txt", "p");
        var ids = await DeleteAsync(h, "shared", ["/team/plan.txt"]);
        var seen = await ItemsAsync(h, "shared", h.Member);
        Assert.Equal("/team/plan.txt", seen.Single().GetProperty("path").GetString());
        var back = await h.PostJsonAsync("/api/files/trash/restore", new { ids }, h.Member);
        Assert.Equal(HttpStatusCode.OK, back.Status);
        Assert.Equal("p", File.ReadAllText(Path.Combine(h.Shared, "team", "plan.txt")));
        Assert.Empty(await ItemsAsync(h, "shared"));
    }

    [Fact]
    public async Task Delete_forever_removes_the_bytes()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "a.txt", "a");
        h.MineFile(h.AdminId, "b.txt", "b");
        h.MineFile(h.AdminId, "c.txt", "c");
        var ids = await DeleteAsync(h, "mine", ["/a.txt", "/b.txt", "/c.txt"]);
        var one = await h.PostJsonAsync("/api/files/trash/delete", new { ids = new[] { ids[0] } });
        Assert.Equal(1, J(one).GetProperty("deleted").GetInt32());
        Assert.False(Directory.Exists(Path.Combine(Bin(h, "mine"), ids[0].ToString("N"))));
        Assert.Equal(2, (await ItemsAsync(h, "mine")).Length);
        var rest = await h.PostJsonAsync("/api/files/trash/delete", new { place = "mine", all = true });
        Assert.Equal(2, J(rest).GetProperty("deleted").GetInt32());
        Assert.Empty(await ItemsAsync(h, "mine"));
        Assert.Empty(Directory.GetFileSystemEntries(Bin(h, "mine")));
        Assert.Equal(HttpStatusCode.NotFound, (await h.PostJsonAsync("/api/files/trash/restore", new { ids })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.PostJsonAsync("/api/files/trash/restore", new { ids = Array.Empty<Guid>() })).Status);
    }

    [Fact]
    public async Task The_sweep_removes_only_what_is_older_than_thirty_days()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "old.txt", "o");
        h.MineFile(h.AdminId, "young.txt", "y");
        var ids = await DeleteAsync(h, "mine", ["/old.txt", "/young.txt"]);
        await h.Kit.Data.ExecAsync("update files_trash set deleted_at = now() - interval '31 days' where id = $1", CancellationToken.None, ids[0]);
        await h.Kit.Data.ExecAsync("update files_trash set deleted_at = now() - interval '29 days' where id = $1", CancellationToken.None, ids[1]);
        var removed = await h.Kit.App.Services.GetRequiredService<TrashBin>().SweepAsync(DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Equal(1, removed);
        Assert.False(Directory.Exists(Path.Combine(Bin(h, "mine"), ids[0].ToString("N"))));
        Assert.True(File.Exists(Path.Combine(Bin(h, "mine"), ids[1].ToString("N"), "young.txt")));
        Assert.Equal(ids[1], (await ItemsAsync(h, "mine")).Single().GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task A_forged_row_cannot_make_a_restore_leave_the_place()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "a.txt", "a");
        var ids = await DeleteAsync(h, "mine", ["/a.txt"]);
        var outside = Path.Combine(h.Root, "outside");
        Directory.CreateDirectory(outside);
        // a path with ".." and a name with a slash (rows nobody writes through the app): both are refused and nothing moves
        await h.Kit.Data.ExecAsync("update files_trash set path = '/../../outside/a.txt' where id = $1", CancellationToken.None, ids[0]);
        var escape = await h.PostJsonAsync("/api/files/trash/restore", new { ids });
        Assert.Equal(HttpStatusCode.BadRequest, escape.Status);
        Assert.Equal("files.invalid_path", J(escape).GetProperty("error").GetString());
        await h.Kit.Data.ExecAsync("update files_trash set path = '/a.txt', name = '../../../outside/a.txt' where id = $1", CancellationToken.None, ids[0]);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.PostJsonAsync("/api/files/trash/restore", new { ids })).Status);
        // a hidden name is no place for a restore either
        await h.Kit.Data.ExecAsync("update files_trash set path = '/.hidden/a.txt', name = 'a.txt' where id = $1", CancellationToken.None, ids[0]);
        Assert.NotEqual(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/trash/restore", new { ids })).Status);
        Assert.Empty(Directory.GetFileSystemEntries(outside));
        Assert.True(File.Exists(Path.Combine(Bin(h, "mine"), ids[0].ToString("N"), "a.txt")));
        Assert.False(Directory.Exists(Path.Combine(h.Mine(h.AdminId), ".hidden")));
    }

    [Fact]
    public async Task The_bytes_of_a_removed_person_and_folders_without_a_row_are_swept_when_old()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.MemberId, "m.txt", "m");
        var ids = await DeleteAsync(h, "mine", ["/m.txt"], session: h.Member);
        // a stray folder: bytes that no row knows (a crash), one old and one young
        var oldStray = Path.Combine(Bin(h, "mine"), Guid.NewGuid().ToString("N"));
        var youngStray = Path.Combine(Bin(h, "mine"), Guid.NewGuid().ToString("N"));
        foreach (var d in new[] { oldStray, youngStray }) { Directory.CreateDirectory(d); File.WriteAllText(Path.Combine(d, "x"), "x"); }
        Directory.SetLastWriteTimeUtc(oldStray, DateTime.UtcNow.AddDays(-31));
        // the person is removed: the row stays (no cascade), so does the item, until it is 30 days old
        await h.Kit.Data.ExecAsync("delete from users where id = $1", CancellationToken.None, h.MemberId);
        var bin = h.Kit.App.Services.GetRequiredService<TrashBin>();
        Assert.Equal(1, await bin.SweepAsync(DateTimeOffset.UtcNow, CancellationToken.None));
        Assert.False(Directory.Exists(oldStray));
        Assert.True(Directory.Exists(youngStray));
        Assert.Equal(1, await h.CountAsync("select count(*) from files_trash"));
        Assert.True(Directory.Exists(Path.Combine(Bin(h, "mine"), ids[0].ToString("N"))));
        await h.Kit.Data.ExecAsync("update files_trash set deleted_at = now() - interval '31 days'", CancellationToken.None);
        Assert.Equal(1, await bin.SweepAsync(DateTimeOffset.UtcNow, CancellationToken.None));
        Assert.Equal(0, await h.CountAsync("select count(*) from files_trash"));
        Assert.False(Directory.Exists(Path.Combine(Bin(h, "mine"), ids[0].ToString("N"))));
    }

    [Fact]
    public async Task A_restore_that_fails_on_a_later_item_still_answers_what_came_back_and_the_code()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "a.txt", "a");
        h.MineFile(h.AdminId, "b.txt", "b");
        var ids = await DeleteAsync(h, "mine", ["/a.txt", "/b.txt"]);
        await h.Kit.Data.ExecAsync("update files_trash set path = '/../x' where id = $1", CancellationToken.None, ids[1]);
        var r = await h.PostJsonAsync("/api/files/trash/restore", new { ids });
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.Equal(1, J(r).GetProperty("restored").GetArrayLength());
        Assert.Equal(1, J(r).GetProperty("missing").GetInt32());
        Assert.Equal("files.invalid_path", J(r).GetProperty("error").GetString());
        Assert.True(File.Exists(Path.Combine(h.Mine(h.AdminId), "a.txt")));
    }

    [Fact]
    public async Task A_permanent_delete_in_an_own_place_skips_the_bin_and_only_when_asked()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "p.txt", "p");
        var started = await h.PostJsonAsync("/api/files/delete", new { place = "mine", paths = new[] { "/p.txt" }, recursive = false, permanent = true });
        Assert.Equal(HttpStatusCode.OK, started.Status);
        Assert.Empty(J(started).GetProperty("trash").EnumerateArray());
        for (var i = 0; i < 100 && File.Exists(Path.Combine(h.Mine(h.AdminId), "p.txt")); i++) await Task.Delay(50);
        Assert.False(File.Exists(Path.Combine(h.Mine(h.AdminId), "p.txt")));
        Assert.Equal(0, await h.CountAsync("select count(*) from files_trash"));
    }

    [Fact]
    public void A_taken_name_is_numbered_before_the_extension_of_a_file_and_after_a_folder_name()
    {
        Assert.Equal("a (2).txt", TrashBin.Numbered("a.txt", 2, isDir: false));
        Assert.Equal("a.tar (3).gz", TrashBin.Numbered("a.tar.gz", 3, isDir: false));
        Assert.Equal("Notes (2)", TrashBin.Numbered("Notes", 2, isDir: false));
        Assert.Equal("v1.2 (2)", TrashBin.Numbered("v1.2", 2, isDir: true));
        Assert.Equal(".env (2)", TrashBin.Numbered(".env", 2, isDir: false));
    }
}
