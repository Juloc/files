using System.Net;
using System.Text.Json;
using Base.Data;
using Files.Explorer;
using Files.Trash;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Explorer;

/// <summary>
/// Review A3 of the own places, transfers and the recycle bin (decisions 2, 15, 47): a delete is no byte limit, an operation lists up to its own limit and not the page's 2000, a restore under a file says so, leftover temporary files are swept and do not
/// block a folder delete, "empty the bin" empties it, and a move over a mount falls back to copy and delete. Everything is made up (SEC-06).
/// </summary>
public sealed class LocalFixesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "files-fixes-" + Guid.NewGuid().ToString("N"));

    public LocalFixesTests() => Directory.CreateDirectory(Path.Combine(_dir, "root"));

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string P(params string[] parts) => Path.Combine([_dir, "root", .. parts]);

    private static JsonElement J(ExplorerHost.R r) => JsonDocument.Parse(r.Body).RootElement;

    private static readonly TransferProgress None = new();

    [Fact]
    public async Task A_delete_for_good_is_limited_by_count_and_depth_and_never_by_bytes()
    {
        Directory.CreateDirectory(P("big"));
        File.WriteAllBytes(P("big", "a.bin"), new byte[4096]);
        File.WriteAllBytes(P("big", "b.bin"), new byte[4096]);
        await using var s = new LocalFiles(new FileBrowser(P()));
        var small = FileLimits.Default with { MaxBytes = 100 };
        // a copy of this tree is too large for the limit; a delete writes nothing and is not
        var tooLarge = await Assert.ThrowsAsync<FileRuleException>(() => FileTransfer.CountAsync(s, ["/big"], small, default));
        Assert.Equal("too_large", tooLarge.Code);
        var r = await FileTransfer.DeleteAsync(s, ["/big"], recursive: true, small, new TransferProgress(), default);
        Assert.Equal(2, r.Files);
        Assert.False(Directory.Exists(P("big")));
        // the count still limits a delete
        Directory.CreateDirectory(P("many"));
        for (var i = 0; i < 5; i++) File.WriteAllText(P("many", i + ".txt"), "x");
        var many = await Assert.ThrowsAsync<FileRuleException>(() => FileTransfer.DeleteAsync(s, ["/many"], true, FileLimits.Default with { MaxItems = 3 }, new TransferProgress(), default));
        Assert.Equal("too_many_items", many.Code);
        Assert.True(File.Exists(P("many", "0.txt")));
    }

    [Fact]
    public async Task A_page_and_an_operation_list_a_big_folder_up_to_their_own_limits()
    {
        Directory.CreateDirectory(P("src", "big"));
        Directory.CreateDirectory(P("dst", "big"));
        for (var i = 0; i < 2500; i++) { File.WriteAllText(P("src", "big", $"n{i}.txt"), "new"); File.WriteAllText(P("dst", "big", $"n{i}.txt"), "old"); }
        await using var s = new LocalFiles(new FileBrowser(P()));
        var page = await s.ListAsync("/src/big", 10_000, default);
        Assert.Equal(2500, page.Entries.Count);          // all of it (decision 112)
        Assert.False(page.Truncated);
        Assert.True((await s.ListAsync("/src/big", 2000, default)).Truncated);
        Assert.Equal(2500, (await s.ListForOperationAsync("/src/big", 10_000, default)).Entries.Count);
        Assert.Equal(2500, (await FileTransfer.CountAsync(s, ["/src/big"], FileLimits.Default, default)).Files);
        // a copy into the existing big folder: every file that is already there is skipped and counted, none is mistaken for absent
        var r = await FileTransfer.CopyAsync(s, s, ["/src/big"], "/dst", sameHost: true, overwrite: false, FileLimits.Default, new TransferProgress(), default);
        Assert.Equal(0, r.Files);
        Assert.Equal(2500, r.SkippedExisting);
        Assert.Equal("old", File.ReadAllText(P("dst", "big", "n2499.txt")));
        // and the folder is deleted for good although it is longer than a page
        var d = await FileTransfer.DeleteAsync(s, ["/src/big"], true, FileLimits.Default, new TransferProgress(), default);
        Assert.Equal(2500, d.Files);
        Assert.False(Directory.Exists(P("src", "big")));
    }

    [Fact]
    public async Task A_move_over_a_mount_inside_a_place_copies_and_deletes()
    {
        File.WriteAllText(P("a.txt"), "A");
        Directory.CreateDirectory(P("d", "sub"));
        File.WriteAllText(P("d", "sub", "x.txt"), "X");
        Directory.CreateDirectory(P("mnt"));
        await using var s = new CrossMountSession(new LocalFiles(new FileBrowser(P())));
        var r = await FileTransfer.MoveAsync(s, s, ["/a.txt", "/d"], "/mnt", sameHost: true, overwrite: false, FileLimits.Default, new TransferProgress(), default);
        Assert.Equal(2, r.Files);
        Assert.Equal("A", File.ReadAllText(P("mnt", "a.txt")));
        Assert.Equal("X", File.ReadAllText(P("mnt", "d", "sub", "x.txt")));
        Assert.False(File.Exists(P("a.txt")));
        Assert.False(Directory.Exists(P("d")));
        Assert.True(s.Tried >= 2);
    }

    /// <summary>A session whose rename always says "another file system", like a mount below the place.</summary>
    private sealed class CrossMountSession(LocalFiles inner) : IFileSession
    {
        public int Tried;
        public string HomeDirectory => inner.HomeDirectory;
        public Task<RemoteListing> ListAsync(string directory, int limit, CancellationToken ct) => inner.ListAsync(directory, limit, ct);
        public Task<RemoteListing> ListForOperationAsync(string directory, int limit, CancellationToken ct) => inner.ListForOperationAsync(directory, limit, ct);
        public Task<RemoteEntry?> StatAsync(string path, bool follow, CancellationToken ct) => inner.StatAsync(path, follow, ct);
        public Task<Stream> OpenReadAsync(string path, CancellationToken ct) => inner.OpenReadAsync(path, ct);
        public Task<Stream> CreateAsync(string path, CancellationToken ct) => inner.CreateAsync(path, ct);
        public Task RenameAsync(string from, string to, bool overwrite, bool fromIsLink, CancellationToken ct)
        {
            // the temporary name of a copy is renamed in its own folder and works; only a rename into the mount is another file system
            if (from.Contains("/.files-")) return inner.RenameAsync(from, to, overwrite, fromIsLink, ct);
            Tried++;
            throw new RemoteFileException(RemoteFileError.OtherDevice, "The target is on another file system.");
        }
        public Task DeleteFileAsync(string path, bool isLink, CancellationToken ct) => inner.DeleteFileAsync(path, isLink, ct);
        public Task DeleteDirectoryAsync(string path, CancellationToken ct) => inner.DeleteDirectoryAsync(path, ct);
        public Task CreateDirectoryAsync(string path, CancellationToken ct) => inner.CreateDirectoryAsync(path, ct);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Fact]
    public async Task Leftover_temporary_files_are_swept_after_a_day_and_never_block_a_folder_delete()
    {
        const string Old = ".files-0123456789ab.part", Young = ".files-ba9876543210.part";
        Directory.CreateDirectory(P("up", "deep"));
        File.WriteAllText(P("up", "deep", Old), "x");
        File.WriteAllText(P("up", "deep", Young), "y");
        File.SetLastWriteTimeUtc(P("up", "deep", Old), DateTime.UtcNow.AddDays(-2));
        File.WriteAllText(P("up", ".secret"), "s");
        File.SetLastWriteTimeUtc(P("up", ".secret"), DateTime.UtcNow.AddDays(-2));
        var browser = new FileBrowser(P());
        Assert.Equal(1, browser.SweepTemp(DateTime.UtcNow.AddDays(-1)));
        Assert.False(File.Exists(P("up", "deep", Old)));
        Assert.True(File.Exists(P("up", "deep", Young)));
        Assert.True(File.Exists(P("up", ".secret")));          // only the temporary names
        // a permanent delete of the folder takes the young leftover with it ...
        await using var s = new LocalFiles(browser);
        await FileTransfer.DeleteAsync(s, ["/up/deep"], recursive: true, FileLimits.Default, new TransferProgress(), default);
        Assert.False(Directory.Exists(P("up", "deep")));
        // ... but a hidden file that is no temporary name still keeps a folder "not empty"
        var e = await Assert.ThrowsAsync<RemoteFileException>(() => FileTransfer.DeleteAsync(s, ["/up"], true, FileLimits.Default, new TransferProgress(), default));
        Assert.Equal(RemoteFileError.NotEmpty, e.Error);
    }

    [Fact]
    public async Task The_roots_sweep_reaches_shared_and_every_persons_folder()
    {
        await using var h = await ExplorerHost.StartAsync();
        const string Name = ".files-0123456789ab.part";
        h.MineFile(h.AdminId, "d/keep.txt", "k");
        h.SharedFile("s/keep.txt", "k");
        var mine = Path.Combine(h.Mine(h.AdminId), "d", Name);
        var shared = Path.Combine(h.Shared, "s", Name);
        File.WriteAllText(mine, "x"); File.WriteAllText(shared, "x");
        File.SetLastWriteTimeUtc(mine, DateTime.UtcNow.AddDays(-3)); File.SetLastWriteTimeUtc(shared, DateTime.UtcNow.AddDays(-3));
        Assert.Equal(2, h.Kit.App.Services.GetRequiredService<LocalRoots>().SweepTemp(DateTimeOffset.UtcNow, default));
        Assert.False(File.Exists(mine));
        Assert.False(File.Exists(shared));
        Assert.True(File.Exists(Path.Combine(h.Shared, "s", "keep.txt")));
    }

    [Fact]
    public async Task A_restore_under_a_parent_that_is_now_a_file_answers_a_clear_code_and_the_item_stays()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "a/b.txt", "b");
        var file = await DeleteAsync(h, "/a/b.txt");
        var folder = await DeleteAsync(h, "/a", recursive: true);
        File.WriteAllText(Path.Combine(h.Mine(h.AdminId), "a"), "i am a file now");
        var r = await h.PostJsonAsync("/api/files/trash/restore", new { ids = new[] { file } });
        Assert.Equal(HttpStatusCode.Conflict, r.Status);
        Assert.Equal("files.restore_parent_file", J(r).GetProperty("error").GetString());
        Assert.Equal(2, await h.CountAsync("select count(*) from files_trash"));
        Assert.True(File.Exists(Path.Combine(h.Root, "data", "trash", "mine", file.ToString("N"), "b.txt")));
        Assert.Equal("i am a file now", File.ReadAllText(Path.Combine(h.Mine(h.AdminId), "a")));
        // the file goes away: the same item comes back
        File.Delete(Path.Combine(h.Mine(h.AdminId), "a"));
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/trash/restore", new { ids = new[] { file } })).Status);
        Assert.Equal("b", File.ReadAllText(Path.Combine(h.Mine(h.AdminId), "a", "b.txt")));
        Assert.NotEqual(Guid.Empty, folder);
        Assert.Contains("restore_parent_file", File.ReadAllText(FindText("en.txt")));
        Assert.Contains("restore_parent_file", File.ReadAllText(FindText("de.txt")));
    }

    private static string FindText(string name)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "src", "Files", "Texts", name))) d = d.Parent;
        return Path.Combine(d!.FullName, "src", "Files", "Texts", name);
    }

    private static async Task<Guid> DeleteAsync(ExplorerHost h, string path, bool recursive = false)
    {
        var started = await h.PostJsonAsync("/api/files/delete", new { place = "mine", paths = new[] { path }, recursive });
        Assert.Equal(HttpStatusCode.OK, started.Status);
        return J(started).GetProperty("trash").EnumerateArray().Single().GetGuid();
    }

    [Fact]
    public async Task Emptying_the_bin_removes_every_row_not_only_the_first_thousand()
    {
        await using var h = await ExplorerHost.StartAsync();
        await h.Kit.Data.ExecAsync("insert into files_trash (id, user_id, place_id, path, name, is_dir, size, deleted_at) select gen_random_uuid(), $1, 'mine', '/f' || g, 'f' || g, false, 0, now() from generate_series(1, 1100) g", CancellationToken.None, h.AdminId);
        h.MineFile(h.AdminId, "x.txt", "x");
        var keepId = await DeleteAsync(h, "/x.txt");           // a real item with bytes among the made-up rows
        Assert.Equal(1101, await h.CountAsync("select count(*) from files_trash"));
        var r = await h.PostJsonAsync("/api/files/trash/delete", new { place = "mine", all = true });
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.Equal(1101, J(r).GetProperty("deleted").GetInt32());
        Assert.Equal(0, await h.CountAsync("select count(*) from files_trash"));
        Assert.False(Directory.Exists(Path.Combine(h.Root, "data", "trash", "mine", keepId.ToString("N"))));
    }
}
