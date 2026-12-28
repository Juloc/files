using System.Net;
using System.Text;
using Base.Data;
using Files.Dav;

namespace Files.Tests.Dav;

/// <summary>Step 2 of docs/PLAN-DRIVE.md: writing, the recycle bin, two people, locks, and what Windows and macOS send.</summary>
public sealed class DavWriteTests
{
    private const string Mine = "/dav/My%20files/", Shared = "/dav/Shared/";

    [Fact]
    public async Task A_put_writes_and_what_it_replaces_is_in_the_bin()
    {
        await using var k = await DavKit.StartAsync();
        DavKit.Status(HttpStatusCode.Created, await k.Put(Mine + "a.txt", k.A, "one"));
        Assert.Equal("one", File.ReadAllText(k.MineA("a.txt")));
        DavKit.Status(HttpStatusCode.NoContent, await k.Put(Mine + "a.txt", k.A, "two"));
        Assert.Equal("two", File.ReadAllText(k.MineA("a.txt")));
        Assert.Equal(1, await k.InBin(k.PersonA, "a.txt"));
        Assert.Equal("one", k.BinText("a.txt"));
        DavKit.Status(HttpStatusCode.Conflict, await k.Put(Mine + "no/such/a.txt", k.A, "x"));
        Directory.CreateDirectory(k.MineA("folder"));
        DavKit.Status(HttpStatusCode.MethodNotAllowed, await k.Put(Mine + "folder", k.A, "x"));
        DavKit.Status(HttpStatusCode.MethodNotAllowed, await k.Put(Mine.TrimEnd('/'), k.A, "x"));
        DavKit.Status(HttpStatusCode.Forbidden, await k.Put("/dav/a.txt", k.A, "x"));
        DavKit.Status(HttpStatusCode.Forbidden, await k.Put(Mine + ".env", k.A, "x"));
        Assert.False(File.Exists(k.MineA(".env")));
        Assert.Empty(k.TempFiles());
    }

    [Fact]
    public async Task Preconditions_and_a_piece_of_a_file_are_refused()
    {
        await using var k = await DavKit.StartAsync();
        k.H.MineFile(k.PersonA, "a.txt", "keep");
        DavKit.Status(HttpStatusCode.PreconditionFailed, await k.Put(Mine + "a.txt", k.A, "x", ("If-None-Match", "*")));
        DavKit.Status(HttpStatusCode.PreconditionFailed, await k.Put(Mine + "a.txt", k.A, "x", ("If-Match", "\"other\"")));
        DavKit.Status(HttpStatusCode.PreconditionFailed, await k.Put(Mine + "b.txt", k.A, "x", ("If-Match", "*")));
        DavKit.Status(HttpStatusCode.BadRequest, await k.Put(Mine + "a.txt", k.A, "x", ("Content-Range", "bytes 0-0/4")));
        Assert.Equal("keep", File.ReadAllText(k.MineA("a.txt")));
        var etag = (await k.Send("HEAD", Mine + "a.txt", k.A)).Headers["ETag"];
        DavKit.Status(HttpStatusCode.NoContent, await k.Put(Mine + "a.txt", k.A, "new", ("If-Match", etag)));
    }

    /// <summary>A body that breaks off: some bytes, then the connection is gone.</summary>
    private sealed class Broken(int bytes) : MemoryStream(new byte[bytes])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            Position >= Length ? throw new IOException("the connection broke") : base.ReadAsync(buffer, ct);
    }

    [Fact]
    public async Task A_broken_upload_leaves_nothing_and_replaces_nothing()
    {
        await using var k = await DavKit.StartAsync();
        k.H.MineFile(k.PersonA, "a.txt", "old");
        foreach (var (target, length) in new (string, long?)[] { ("a.txt", 1000), ("new.txt", 1000), ("a.txt", null) })
        {
            var (status, _) = await k.Raw("PUT", Mine + target, k.A, new Broken(500), length);
            Assert.True(status >= 400, status.ToString());
        }
        // the body just ends before the length it announced
        Assert.True((await k.Raw("PUT", Mine + "a.txt", k.A, new MemoryStream(new byte[10]), 1000)).Status >= 400);
        Assert.True((await k.Raw("PUT", Mine + "new.txt", k.A, new MemoryStream(new byte[10]), null, ("X-Expected-Entity-Length", "1000"))).Status >= 400);
        Assert.Equal(0, await k.H.CountAsync("select count(*) from files_audit where detail = 'too_large'"));
        Assert.Equal("old", File.ReadAllText(k.MineA("a.txt")));
        Assert.False(File.Exists(k.MineA("new.txt")));
        Assert.Equal(0, await k.InBin(k.PersonA, "a.txt"));
        Assert.Empty(k.TempFiles());
    }

    [Fact]
    public async Task The_size_limit_of_the_app_holds()
    {
        await using var k = await DavKit.StartAsync();
        await k.H.LargestAsync(1);
        k.H.MineFile(k.PersonA, "a.txt", "old");
        var large = new byte[2 * 1024 * 1024];
        DavKit.Status(HttpStatusCode.RequestEntityTooLarge, await k.Send("PUT", Mine + "a.txt", k.A, large));
        var (status, _) = await k.Raw("PUT", Mine + "b.bin", k.A, new MemoryStream(large), null);          // chunked: no length
        Assert.Equal(413, status);
        Assert.Equal("old", File.ReadAllText(k.MineA("a.txt")));
        Assert.False(File.Exists(k.MineA("b.bin")));
        Assert.Empty(k.TempFiles());
    }

    [Fact]
    public async Task A_body_above_the_default_of_the_server_goes_through()
    {
        await using var k = await DavKit.StartAsync();
        var bytes = new byte[40 * 1024 * 1024];
        bytes[^1] = 7;
        DavKit.Status(HttpStatusCode.Created, await k.Send("PUT", Mine + "big.bin", k.A, bytes));
        Assert.Equal(bytes.Length, new FileInfo(k.MineA("big.bin")).Length);
    }

    [Fact]
    public async Task More_files_in_a_minute_than_the_browser_uploads()
    {
        await using var k = await DavKit.StartAsync();
        for (var i = 0; i < 130; i++) DavKit.Status(HttpStatusCode.Created, await k.Put(Mine + $"f{i}.txt", k.A, "x"));
        // and the browser's own count is untouched by the drive
        DavKit.Status(HttpStatusCode.OK, await k.H.UploadAsync("mine", "/", "browser.txt", [1]));
    }

    [Fact]
    public async Task Folders_are_made_and_deleted_things_go_to_the_bin()
    {
        await using var k = await DavKit.StartAsync();
        DavKit.Status(HttpStatusCode.Created, await k.Send("MKCOL", Mine + "Trip%202026/", k.A));
        Assert.True(Directory.Exists(k.MineA("Trip 2026")));
        DavKit.Status(HttpStatusCode.MethodNotAllowed, await k.Send("MKCOL", Mine + "Trip%202026", k.A));
        DavKit.Status(HttpStatusCode.Conflict, await k.Send("MKCOL", Mine + "no/such", k.A));
        DavKit.Status(HttpStatusCode.UnsupportedMediaType, await k.Send("MKCOL", Mine + "with-body", k.A, "x"u8.ToArray()));
        k.H.MineFile(k.PersonA, "Trip 2026/p.txt", "photo");
        DavKit.Status(HttpStatusCode.NoContent, await k.Send("DELETE", Mine + "Trip%202026/", k.A));
        Assert.False(Directory.Exists(k.MineA("Trip 2026")));
        Assert.Equal(1, await k.InBin(k.PersonA, "Trip 2026"));
        DavKit.Status(HttpStatusCode.NotFound, await k.Send("DELETE", Mine + "Trip%202026/", k.A));
        foreach (var root in new[] { "/dav/", Mine, Shared }) DavKit.Status(HttpStatusCode.Forbidden, await k.Send("DELETE", root, k.A));
        // many at once, one after the other, as a file manager does: none is "busy"
        for (var i = 0; i < 20; i++) k.H.MineFile(k.PersonA, $"d{i}.txt", "x");
        var all = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => k.Send("DELETE", Mine + $"d{i}.txt", k.A)));
        Assert.All(all, r => DavKit.Status(HttpStatusCode.NoContent, r));
    }

    [Fact]
    public async Task Move_renames_moves_and_keeps_what_it_replaces()
    {
        await using var k = await DavKit.StartAsync();
        k.H.MineFile(k.PersonA, "a.txt", "a");
        DavKit.Status(HttpStatusCode.Created, await k.Move(Mine + "a.txt", Mine + "b.txt", k.A));
        Directory.CreateDirectory(k.MineA("sub"));
        DavKit.Status(HttpStatusCode.Created, await k.Move(Mine + "b.txt", Mine + "sub/c.txt", k.A));
        Assert.Equal("a", File.ReadAllText(k.MineA("sub/c.txt")));
        k.H.MineFile(k.PersonA, "other.txt", "other");
        DavKit.Status(HttpStatusCode.PreconditionFailed, await k.Move(Mine + "other.txt", Mine + "sub/c.txt", k.A, ("Overwrite", "F")));
        DavKit.Status(HttpStatusCode.NoContent, await k.Move(Mine + "other.txt", Mine + "sub/c.txt", k.A));
        Assert.Equal("other", File.ReadAllText(k.MineA("sub/c.txt")));
        Assert.Equal("a", k.BinText("c.txt"));
        // from one place to the other, with a new name
        DavKit.Status(HttpStatusCode.Created, await k.Move(Mine + "sub/c.txt", Shared + "d.txt", k.A));
        Assert.Equal("other", File.ReadAllText(k.Shared("d.txt")));
        Assert.False(File.Exists(k.MineA("sub/c.txt")));
        k.H.MineFile(k.PersonA, "Folder/inside.txt", "in");
        DavKit.Status(HttpStatusCode.Created, await k.Move(Mine + "Folder/", Shared + "Renamed/", k.A));
        Assert.Equal("in", File.ReadAllText(k.Shared("Renamed/inside.txt")));
        Assert.False(Directory.Exists(k.MineA("Folder")));
    }

    [Fact]
    public async Task Move_and_copy_never_replace_or_merge_a_folder_nor_go_into_themselves()
    {
        await using var k = await DavKit.StartAsync();
        k.H.MineFile(k.PersonA, "one/x.txt", "one");
        k.H.MineFile(k.PersonA, "two/y.txt", "two");
        k.H.MineFile(k.PersonA, "f.txt", "f");
        k.H.SharedFile("two/z.txt", "z");
        foreach (var (from, to) in new[] { (Mine + "one", Mine + "two"), (Mine + "f.txt", Mine + "two"), (Mine + "one", Mine + "f.txt"), (Mine + "one", Shared + "two") })
        {
            DavKit.Status(HttpStatusCode.Conflict, await k.Move(from, to, k.A));
            DavKit.Status(HttpStatusCode.Conflict, await k.Copy(from, to, k.A));
        }
        foreach (var to in new[] { Mine + "one", Mine + "one/deeper" })
        {
            DavKit.Status(HttpStatusCode.Forbidden, await k.Move(Mine + "one", to, k.A));
            DavKit.Status(HttpStatusCode.Forbidden, await k.Copy(Mine + "one", to, k.A));
        }
        Assert.Equal("one", File.ReadAllText(k.MineA("one/x.txt")));
        Assert.Equal("two", File.ReadAllText(k.MineA("two/y.txt")));
        Assert.Equal(["z.txt"], Directory.GetFileSystemEntries(k.Shared("two")).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Copy_copies_files_and_folders()
    {
        await using var k = await DavKit.StartAsync();
        k.H.MineFile(k.PersonA, "dir/a.txt", "a");
        k.H.MineFile(k.PersonA, "dir/deep/b.txt", "b");
        DavKit.Status(HttpStatusCode.Created, await k.Copy(Mine + "dir/a.txt", Mine + "dir/a%20(2).txt", k.A));
        Assert.Equal("a", File.ReadAllText(k.MineA("dir/a (2).txt")));
        DavKit.Status(HttpStatusCode.Created, await k.Copy(Mine + "dir", Shared + "copy", k.A));
        Assert.Equal("b", File.ReadAllText(k.Shared("copy/deep/b.txt")));
        DavKit.Status(HttpStatusCode.Created, await k.Copy(Mine + "dir", Mine + "empty", k.A, ("Depth", "0")));
        Assert.Empty(Directory.GetFileSystemEntries(k.MineA("empty")));
        k.H.MineFile(k.PersonA, "new.txt", "new");
        DavKit.Status(HttpStatusCode.PreconditionFailed, await k.Copy(Mine + "new.txt", Mine + "dir/a.txt", k.A, ("Overwrite", "F")));
        DavKit.Status(HttpStatusCode.NoContent, await k.Copy(Mine + "new.txt", Mine + "dir/a.txt", k.A));
        Assert.Equal("new", File.ReadAllText(k.MineA("dir/a.txt")));
        Assert.Equal("a", k.BinText("a.txt"));
        DavKit.Status(HttpStatusCode.NotFound, await k.Copy(Mine + "none", Mine + "x", k.A));
        DavKit.Status(HttpStatusCode.Conflict, await k.Copy(Mine + "new.txt", Mine + "no/x", k.A));
    }

    [Fact]
    public async Task The_destination_is_on_this_door_and_checked_like_a_path()
    {
        await using var k = await DavKit.StartAsync();
        k.H.MineFile(k.PersonA, "a.txt", "a");
        foreach (var to in new[]
        {
            "https://other.example.com/dav/Shared/a.txt", "http://localhost/dav/Shared/a.txt", "https://localhost/files/a.txt", "https://localhost/dav/../Shared/a.txt",
            "https://localhost/dav/Shared/%2e%2e/a.txt", "https://localhost/dav/Shared/x%2Fa.txt", "https://localhost/dav/Shared/a%00", "https://localhost/dav/Shared/.a", "https://localhost/dav/trash/a.txt",
            "https://localhost/dav/a.txt", "https://localhost/dav/Shared", "relative/a.txt", "",
        })
            foreach (var method in new[] { "MOVE", "COPY" })
            {
                var r = await k.Send(method, Mine + "a.txt", k.A, null, ("Destination", to));
                Assert.True((int)r.Status is 400 or 403 or 404 or 409 or 502, $"{method} to '{to}': {(int)r.Status}");
            }
        DavKit.Status(HttpStatusCode.BadRequest, await k.Send("MOVE", Mine + "a.txt", k.A));
        Assert.Equal("a", File.ReadAllText(k.MineA("a.txt")));
        Assert.Empty(Directory.GetFileSystemEntries(k.H.Shared));
    }

    /// <summary>"My files" is always the caller's: whatever B asks, with any method, A's files are not read, changed or told.</summary>
    [Fact]
    public async Task Person_b_never_reaches_what_is_as()
    {
        await using var k = await DavKit.StartAsync();
        k.H.MineFile(k.PersonA, "secret.txt", "only A");
        k.H.MineFile(k.PersonA, "box/inside.txt", "only A");
        k.H.MineFile(k.PersonB, "own.txt", "B");
        foreach (var method in new[] { "GET", "HEAD", "PROPFIND", "DELETE", "PROPPATCH", "UNLOCK" })
            foreach (var path in new[] { Mine + "secret.txt", Mine + "box/", $"/dav/{k.PersonA:N}/secret.txt", $"/dav/people/{k.PersonA:N}/secret.txt" })
            {
                var r = await k.Send(method, path, k.B, null, ("Depth", "1"), ("Lock-Token", "<opaquelocktoken:none>"));
                Assert.True((int)r.Status is 403 or 404 or 409, $"{method} {path}: {(int)r.Status}");
                Assert.DoesNotContain("only A", r.Body);
                Assert.DoesNotContain("inside", r.Body);
            }
        DavKit.Status(HttpStatusCode.NotFound, await k.Move(Mine + "secret.txt", Shared + "taken.txt", k.B));
        DavKit.Status(HttpStatusCode.NotFound, await k.Copy(Mine + "secret.txt", Shared + "taken.txt", k.B));
        // as a destination it is B's own folder
        DavKit.Status(HttpStatusCode.Created, await k.Copy(Mine + "own.txt", Mine + "secret.txt", k.B));
        DavKit.Status(HttpStatusCode.NoContent, await k.Move(Mine + "own.txt", Mine + "secret.txt", k.B));
        DavKit.Status(HttpStatusCode.Conflict, await k.Copy(Mine + "secret.txt", Mine + "box/x", k.B));
        DavKit.Status(HttpStatusCode.NoContent, await k.Put(Mine + "secret.txt", k.B, "B writes"));
        DavKit.Status(HttpStatusCode.Created, await k.Send("MKCOL", Mine + "box", k.B));
        DavKit.Status(HttpStatusCode.Created, await k.Lock(Mine + "box/new.txt", k.B));
        var list = await k.Send("PROPFIND", Mine, k.B, null, ("Depth", "1"));
        Assert.DoesNotContain("inside", list.Body);
        Assert.Equal("only A", File.ReadAllText(k.MineA("secret.txt")));
        Assert.Equal("only A", File.ReadAllText(k.MineA("box/inside.txt")));
        Assert.Equal(["box", "secret.txt"], Directory.GetFileSystemEntries(k.H.Mine(k.PersonA)).Select(Path.GetFileName).Order());
        Assert.Equal(0, await k.H.CountAsync("select count(*) from files_trash where user_id = $1", k.PersonA));
        Assert.False(File.Exists(k.Shared("taken.txt")));
        // and a lock of A on the same name in A's own files is none for B
        DavKit.Status(HttpStatusCode.OK, await k.Lock(Mine + "secret.txt", k.A));
        DavKit.Status(HttpStatusCode.NoContent, await k.Put(Mine + "secret.txt", k.B, "still B"));
    }

    [Fact]
    public async Task A_key_that_may_only_read_changes_nothing()
    {
        await using var k = await DavKit.StartAsync();
        var key = await k.KeyAsync(k.PersonA, readOnly: true);
        k.H.MineFile(k.PersonA, "a.txt", "a");
        DavKit.Status(HttpStatusCode.OK, await k.Send("GET", Mine + "a.txt", key));
        DavKit.Status(HttpStatusCode.MultiStatus, await k.Send("PROPFIND", Mine, key, null, ("Depth", "1")));
        DavKit.Status(HttpStatusCode.Forbidden, await k.Put(Mine + "a.txt", key, "x"));
        DavKit.Status(HttpStatusCode.Forbidden, await k.Put(Mine + "b.txt", key, "x"));
        foreach (var method in new[] { "DELETE", "MKCOL", "PROPPATCH", "LOCK", "UNLOCK" }) DavKit.Status(HttpStatusCode.Forbidden, await k.Send(method, Mine + "a.txt", key));
        DavKit.Status(HttpStatusCode.Forbidden, await k.Move(Mine + "a.txt", Mine + "c.txt", key));
        DavKit.Status(HttpStatusCode.Forbidden, await k.Copy(Mine + "a.txt", Mine + "c.txt", key));
        Assert.Equal(["a.txt"], Directory.GetFileSystemEntries(k.H.Mine(k.PersonA)).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_lock_keeps_other_keys_out_and_never_the_browser()
    {
        await using var k = await DavKit.StartAsync();
        var second = await k.KeyAsync(k.PersonA);
        k.H.SharedFile("plan.txt", "v1");
        k.H.SharedFile("other.txt", "o");
        var locked = await k.Lock(Shared + "plan.txt", k.A, ("Timeout", "Second-600"));
        DavKit.Status(HttpStatusCode.OK, locked);
        var token = locked.Headers["Lock-Token"];
        Assert.StartsWith("<opaquelocktoken:", token);
        Assert.Contains("Second-600", locked.Body);
        Assert.Contains("a &amp; b", locked.Body);
        foreach (var key in new[] { k.B, second })
        {
            var locks = (HttpStatusCode)423;
            DavKit.Status(locks, await k.Put(Shared + "plan.txt", key, "v2", ("If", $"({token})")));
            DavKit.Status(locks, await k.Lock(Shared + "plan.txt", key));
            DavKit.Status(locks, await k.Send("DELETE", Shared + "plan.txt", key));
            DavKit.Status(locks, await k.Send("PROPPATCH", Shared + "plan.txt", key));
            DavKit.Status(locks, await k.Move(Shared + "plan.txt", Shared + "moved.txt", key));
            DavKit.Status(locks, await k.Move(Shared + "other.txt", Shared + "plan.txt", key));
            DavKit.Status(locks, await k.Copy(Shared + "other.txt", Shared + "plan.txt", key));
            DavKit.Status(HttpStatusCode.Conflict, await k.Send("UNLOCK", Shared + "plan.txt", key, null, ("Lock-Token", token)));
            var seen = await k.Send("PROPFIND", Shared + "plan.txt", key, null, ("Depth", "0"));
            Assert.DoesNotContain(token.Trim('<', '>'), seen.Body);
        }
        Assert.Equal("v1", File.ReadAllText(k.Shared("plan.txt")));
        DavKit.Status(HttpStatusCode.NoContent, await k.Put(Shared + "plan.txt", k.A, "v2", ("If", $"({token})")));
        // the browser is never locked out
        DavKit.Status(HttpStatusCode.OK, await k.H.UploadAsync("shared", "/", "plan.txt", "browser"u8.ToArray(), overwrite: true));
        DavKit.Status(HttpStatusCode.OK, await k.Send("LOCK", Shared + "plan.txt", k.A, null, ("If", $"({token})")));          // refresh
        DavKit.Status(HttpStatusCode.NoContent, await k.Send("UNLOCK", Shared + "plan.txt", k.A, null, ("Lock-Token", token)));
        DavKit.Status(HttpStatusCode.NoContent, await k.Put(Shared + "plan.txt", k.B, "B's turn"));
    }

    [Fact]
    public async Task A_lock_on_a_folder_covers_what_is_in_it()
    {
        await using var k = await DavKit.StartAsync();
        k.H.SharedFile("box/a.txt", "a");
        DavKit.Status(HttpStatusCode.OK, await k.Lock(Shared + "box/", k.A, ("Depth", "infinity")));
        var locks = (HttpStatusCode)423;
        DavKit.Status(locks, await k.Put(Shared + "box/a.txt", k.B, "b"));
        DavKit.Status(locks, await k.Put(Shared + "box/new.txt", k.B, "b"));
        DavKit.Status(locks, await k.Send("DELETE", Shared + "box/", k.B));
        DavKit.Status(locks, await k.Lock(Shared + "box/a.txt", k.B));
        DavKit.Status(HttpStatusCode.NoContent, await k.Put(Shared + "box/a.txt", k.A, "mine"));
        // and a lock inside a folder keeps the folder where it is
        k.H.SharedFile("case/b.txt", "b");
        DavKit.Status(HttpStatusCode.OK, await k.Lock(Shared + "case/b.txt", k.A));
        DavKit.Status(locks, await k.Send("DELETE", Shared + "case/", k.B));
        DavKit.Status(locks, await k.Move(Shared + "case/", Shared + "case2/", k.B));
        DavKit.Status(locks, await k.Lock(Shared + "case/", k.B, ("Depth", "infinity")));
    }

    [Fact]
    public async Task Locking_a_new_name_makes_an_empty_file_which_leaves_no_rest_in_the_bin()
    {
        await using var k = await DavKit.StartAsync();
        var locked = await k.Lock(Mine + "new.docx", k.A);
        DavKit.Status(HttpStatusCode.Created, locked);
        Assert.Equal(0, new FileInfo(k.MineA("new.docx")).Length);
        DavKit.Status(HttpStatusCode.NoContent, await k.Put(Mine + "new.docx", k.A, "content", ("If", $"({locked.Headers["Lock-Token"]})")));
        Assert.Equal(0, await k.InBin(k.PersonA, "new.docx"));
        DavKit.Status(HttpStatusCode.Conflict, await k.Lock(Mine + "no/such.docx", k.A));
    }

    [Fact]
    public void Locks_end_by_themselves_and_a_person_has_only_so_many()
    {
        var clock = new Clock();
        var locks = new DavLocks(clock);
        Guid person = Guid.NewGuid(), key = Guid.NewGuid(), other = Guid.NewGuid();
        var one = locks.Acquire(Guid.Empty, "/a", true, key, person, "", null);
        Assert.Equal(DavLocks.DefaultSeconds, one.Lock!.Seconds);
        Assert.Equal(DavLocks.MaxSeconds, locks.Acquire(Guid.Empty, "/b", true, key, person, "", 999_999).Lock!.Seconds);
        Assert.True(locks.Blocked(Guid.Empty, "/a", other));
        clock.Now = clock.Now.AddSeconds(DavLocks.DefaultSeconds + 1);
        Assert.False(locks.Blocked(Guid.Empty, "/a", other));
        clock.Now = clock.Now.AddSeconds(DavLocks.MaxSeconds);
        for (var i = 0; i < DavLocks.MaxPerPerson; i++) Assert.NotNull(locks.Acquire(Guid.Empty, "/n" + i, false, key, person, "", null).Lock);
        Assert.True(locks.Acquire(Guid.Empty, "/one-more", false, key, person, "", null).Full);
        Assert.NotNull(locks.Acquire(Guid.Empty, "/theirs", false, other, other, "", null).Lock);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task Two_writers_at_once_lose_nothing()
    {
        await using var k = await DavKit.StartAsync();
        var texts = Enumerable.Range(0, 3).Select(i => "writer " + i).ToArray();
        var answers = await Task.WhenAll(texts.Select((t, i) => k.Put(Shared + "race.txt", i % 2 == 0 ? k.A : k.B, t)));
        var written = answers.Zip(texts).Where(p => (int)p.First.Status < 300).Select(p => p.Second).ToList();
        Assert.NotEmpty(written);
        var kept = Directory.GetFiles(Path.Combine(k.H.Root, "data"), "race.txt", SearchOption.AllDirectories).Select(File.ReadAllText).ToList();
        Assert.All(written, t => Assert.Contains(t, kept));
    }

    [Fact]
    public async Task What_windows_sends_is_answered()
    {
        await using var k = await DavKit.StartAsync();
        k.H.MineFile(k.PersonA, "a.txt", "a");
        var patch = "<?xml version=\"1.0\"?><D:propertyupdate xmlns:D=\"DAV:\" xmlns:Z=\"urn:schemas-microsoft-com:\"><D:set><D:prop><Z:Win32CreationTime>Thu, 01 Jan 2026 00:00:00 GMT</Z:Win32CreationTime><Z:Win32LastModifiedTime>Thu, 01 Jan 2026 00:00:00 GMT</Z:Win32LastModifiedTime><Z:Win32FileAttributes>00000020</Z:Win32FileAttributes></D:prop></D:set></D:propertyupdate>";
        var r = await k.Send("PROPPATCH", Mine + "a.txt", k.A, Encoding.UTF8.GetBytes(patch), ("Translate", "f"), ("User-Agent", "Microsoft-WebDAV-MiniRedir/10.0"));
        DavKit.Status(HttpStatusCode.MultiStatus, r);
        Assert.Equal(3, System.Xml.Linq.XDocument.Parse(r.Body).Descendants(System.Xml.Linq.XName.Get("prop", "DAV:")).Single().Elements().Count());
        Assert.Contains("200 OK", r.Body);
        DavKit.Status(HttpStatusCode.NotFound, await k.Send("PROPPATCH", Mine + "none", k.A, Encoding.UTF8.GetBytes(patch)));
        DavKit.Status(HttpStatusCode.NotFound, await k.Send("PROPFIND", Mine + "desktop.ini", k.A, null, ("Depth", "0")));
        DavKit.Status(HttpStatusCode.Created, await k.Put(Mine + "desktop.ini", k.A, "[.ShellClassInfo]"));
    }

    [Fact]
    public async Task The_side_files_of_macos_are_taken_and_not_kept()
    {
        await using var k = await DavKit.StartAsync();
        foreach (var name in new[] { "._photo.jpg", ".DS_Store" })
        {
            DavKit.Status(HttpStatusCode.Created, await k.Lock(Mine + name, k.A));
            DavKit.Status(HttpStatusCode.Created, await k.Put(Mine + name, k.A, "meta"));
            DavKit.Status(HttpStatusCode.NotFound, await k.Send("PROPFIND", Mine + name, k.A, null, ("Depth", "0")));
            DavKit.Status(HttpStatusCode.NotFound, await k.Send("GET", Mine + name, k.A));
            DavKit.Status(HttpStatusCode.NoContent, await k.Send("DELETE", Mine + name, k.A));
            Assert.False(File.Exists(k.MineA(name)));
        }
        // chunked, with the length in a header of its own (Finder)
        var (status, _) = await k.Raw("PUT", Mine + "finder.txt", k.A, new MemoryStream("abc"u8.ToArray()), null, ("X-Expected-Entity-Length", "3"));
        Assert.Equal(201, status);
    }
}
