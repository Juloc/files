using System.Net;
using System.Text;
using Base.Data;
using Base.Service;
using Files.Explorer;

namespace Files.Tests.Dav;

/// <summary>Two writers, and what changes between two steps of a request. Each test holds the request at the step and does the other thing itself, so nothing is left to chance.</summary>
public sealed class DavRaceTests
{
    private const string Mine = "/dav/My%20files/", Shared = "/dav/Shared/";

    [Fact]
    public async Task Two_writers_of_a_new_name_lose_nothing()
    {
        await using var k = await DavKit.StartAsync();
        await using var gate = await k.HoldAsync("files_audit", "new.action = 'upload' and new.result = 'started'");
        var first = k.Put(Shared + "race.txt", k.A, "writer A");
        Assert.True(await gate.ReachedAsync(first));
        File.WriteAllText(k.Shared("race.txt"), "writer B");
        await gate.ReleaseAsync();
        await first;
        var kept = k.Everywhere("race.txt");
        Assert.Contains("writer A", kept);
        Assert.Contains("writer B", kept);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_move_onto_a_free_name_never_replaces_what_came_meanwhile(bool browser)
    {
        await using var k = await DavKit.StartAsync();
        k.H.MineFile(k.PersonA, "a.txt", "mine");
        await using var gate = await k.HoldAsync("files_audit", "new.action = 'rename' and new.result = 'started'");
        var move = browser
            ? k.H.PostJsonAsync("/api/files/rename", new { place = "mine", path = "/a.txt", name = "b.txt", overwrite = true })
            : k.Move(Mine + "a.txt", Mine + "b.txt", k.A);
        Assert.True(await gate.ReachedAsync(move));
        File.WriteAllText(k.MineA("b.txt"), "theirs");
        await gate.ReleaseAsync();
        var answer = await move;
        Assert.Contains("theirs", k.Everywhere("b.txt"));
        Assert.True((int)answer.Status >= 400, answer.Body);
        Assert.Equal("mine", File.ReadAllText(k.MineA("a.txt")));
    }

    [Fact]
    public async Task A_former_file_that_was_empty_a_moment_ago_still_goes_to_the_bin()
    {
        await using var k = await DavKit.StartAsync();
        k.H.MineFile(k.PersonA, "a.txt", "");
        await using var gate = await k.HoldAsync("files_trash", "true");
        var put = k.Put(Mine + "a.txt", k.A, "new");
        // the empty file goes into the bin first; only what really lies there decides whether it is nothing
        Assert.True(await gate.ReachedAsync(put));
        File.WriteAllText(k.MineA("a.txt"), "written by another in between");
        await gate.ReleaseAsync();
        DavKit.Status(HttpStatusCode.NoContent, await put);
        Assert.Contains("written by another in between", k.Everywhere("a.txt"));
        Assert.Equal(1, await k.InBin(k.PersonA, "a.txt"));
    }

    /// <summary>A source that is changed by somebody else while its copy is read.</summary>
    private sealed class ChangedWhileRead(IFileSession inner, string path, string onDisk, string added = " and more") : IFileSession
    {
        public string HomeDirectory => inner.HomeDirectory;
        public Task<RemoteListing> ListAsync(string directory, int limit, CancellationToken ct) => inner.ListAsync(directory, limit, ct);
        public Task<RemoteEntry?> StatAsync(string p, bool follow, CancellationToken ct) => inner.StatAsync(p, follow, ct);
        public async Task<Stream> OpenReadAsync(string p, CancellationToken ct)
        {
            var copy = new MemoryStream();
            await using (var real = await inner.OpenReadAsync(p, ct)) await real.CopyToAsync(copy, ct);
            if (p == path) await File.AppendAllTextAsync(onDisk, added, ct);
            copy.Position = 0;
            return copy;
        }
        public Task<Stream> CreateAsync(string p, CancellationToken ct) => inner.CreateAsync(p, ct);
        public Task RenameAsync(string from, string to, bool overwrite, bool fromIsLink, CancellationToken ct) => inner.RenameAsync(from, to, overwrite, fromIsLink, ct);
        public Task DeleteFileAsync(string p, bool isLink, CancellationToken ct) => inner.DeleteFileAsync(p, isLink, ct);
        public Task DeleteDirectoryAsync(string p, CancellationToken ct) => inner.DeleteDirectoryAsync(p, ct);
        public Task CreateDirectoryAsync(string p, CancellationToken ct) => inner.CreateDirectoryAsync(p, ct);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Theory]
    [InlineData("/a.txt", "a.txt")]
    [InlineData("/box", "box/a.txt")]
    public async Task A_move_across_places_leaves_a_source_that_changed_meanwhile(string moved, string file)
    {
        var root = Directory.CreateTempSubdirectory("files-explorertest-move-").FullName;
        try
        {
            var from = Path.Combine(root, "from");
            var to = Path.Combine(root, "to");
            Directory.CreateDirectory(Path.Combine(from, "box"));
            Directory.CreateDirectory(to);
            File.WriteAllText(Path.Combine(from, file), "first");
            await using var source = new ChangedWhileRead(new LocalFiles(new FileBrowser(from)), "/" + file, Path.Combine(from, file));
            await using var target = new LocalFiles(new FileBrowser(to));
            var progress = new TransferProgress();
            await FileTransfer.MoveAsync(source, target, [moved], "/", sameHost: false, overwrite: false, FileLimits.Default, progress, CancellationToken.None);
            Assert.Equal("first and more", File.ReadAllText(Path.Combine(from, file)));
            Assert.True(progress.Left > 0);          // and the answer can say it
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task A_file_that_comes_into_a_folder_during_its_move_stays_and_is_said()
    {
        var root = Directory.CreateTempSubdirectory("files-explorertest-move-").FullName;
        try
        {
            var from = Path.Combine(root, "from");
            var to = Path.Combine(root, "to");
            Directory.CreateDirectory(Path.Combine(from, "box"));
            Directory.CreateDirectory(to);
            File.WriteAllText(Path.Combine(from, "box", "a.txt"), "a");
            await using var source = new ChangedWhileRead(new LocalFiles(new FileBrowser(from)), "/box/a.txt", Path.Combine(from, "box", "new.txt"), "came meanwhile");
            await using var target = new LocalFiles(new FileBrowser(to));
            var progress = new TransferProgress();
            await FileTransfer.MoveAsync(source, target, ["/box"], "/", sameHost: false, overwrite: false, FileLimits.Default, progress, CancellationToken.None);
            Assert.Equal("came meanwhile", File.ReadAllText(Path.Combine(from, "box", "new.txt")));
            Assert.True(progress.Left > 0);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task What_a_move_across_places_takes_away_goes_to_the_bin()
    {
        await using var k = await DavKit.StartAsync();
        k.H.MineFile(k.PersonA, "a.txt", "a");
        k.H.MineFile(k.PersonA, "box/deep/b.txt", "b");
        DavKit.Status(HttpStatusCode.Created, await k.Move(Mine + "a.txt", Shared + "a.txt", k.A));
        DavKit.Status(HttpStatusCode.Created, await k.Move(Mine + "box", Shared + "box", k.A));
        Assert.Equal(1, await k.InBin(k.PersonA, "a.txt"));
        Assert.Equal(1, await k.InBin(k.PersonA, "box"));          // one folder to bring back, not every file of it
        Assert.False(Directory.Exists(k.MineA("box")));
        Assert.Equal("b", File.ReadAllText(k.Shared("box/deep/b.txt")));
    }

    [Theory]
    [InlineData("lock", 423)]
    [InlineData("key", 401)]
    public async Task A_put_asks_again_for_lock_and_key_after_the_body_has_arrived(string what, int status)
    {
        await using var k = await DavKit.StartAsync();
        k.H.SharedFile("a.txt", "old");
        var body = new DavKit.Paused("new content"u8.ToArray());
        var put = k.Raw("PUT", Shared + "a.txt", k.A, body, 11);
        await body.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(20));
        if (what == "lock") DavKit.Status(HttpStatusCode.OK, await k.Lock(Shared + "a.txt", k.B));
        else await k.H.Kit.Data.ExecAsync("update access_tokens set revoked_at = now() where user_id = $1", CancellationToken.None, k.PersonA);
        body.Go();
        Assert.Equal(status, (await put).Status);
        Assert.Equal("old", File.ReadAllText(k.Shared("a.txt")));
        Assert.Empty(k.TempFiles());
    }

    [Theory]
    [InlineData("COPY", "lock", 423)]
    [InlineData("COPY", "key", 401)]
    [InlineData("MOVE", "lock", 423)]
    [InlineData("MOVE", "key", 401)]
    public async Task A_copy_or_move_asks_again_for_lock_and_key_on_the_way(string method, string what, int status)
    {
        await using var k = await DavKit.StartAsync();
        k.H.MineFile(k.PersonA, "box/a.txt", "a");
        await using var gate = await k.HoldAsync("files_audit", "new.action in ('copy', 'move') and new.result = 'started'");
        var copy = method == "COPY" ? k.Copy(Mine + "box", Shared + "box", k.A) : k.Move(Mine + "box", Shared + "box", k.A);
        Assert.True(await gate.ReachedAsync(copy));
        if (what == "lock") DavKit.Status(HttpStatusCode.Created, await k.Lock(Shared + "box", k.B));
        else await k.H.Kit.Data.ExecAsync("update access_tokens set revoked_at = now() where user_id = $1", CancellationToken.None, k.PersonA);
        await gate.ReleaseAsync();
        Assert.Equal(status, (int)(await copy).Status);
        Assert.Equal("a", File.ReadAllText(k.MineA("box/a.txt")));
        Assert.False(File.Exists(k.Shared("box/a.txt")));
    }
}
