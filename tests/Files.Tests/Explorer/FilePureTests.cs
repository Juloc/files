using Files.Explorer;
using Base.Core;

namespace Files.Tests.Explorer;

/// <summary>
/// The rules of the explorer that need no server (decision 6, TEST-01: security-critical and pure logic): where a path may lead (nothing outside the roots, nothing with "..", no hidden name in the shared folder, no link that leaves it), the limits of a
/// tree, the atomic write, the one-time ticket of a read as root. The folders are throwaway directories of the test; nothing here is real (SEC-06).
/// </summary>
public sealed class FilePureTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "files-explorer-" + Guid.NewGuid().ToString("N"));

    public FilePureTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Make(string relative, string? content = null)
    {
        var p = Path.Combine(_dir, relative);
        if (content is null) Directory.CreateDirectory(p);
        else { Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, content); }
        return p;
    }

    // ---- the paths ----

    [Theory]
    [InlineData("/a/../b")]
    [InlineData("/..")]
    [InlineData("a/b")]
    [InlineData("/a/\0b")]
    [InlineData("/a/\nb")]
    public void A_path_with_dotdot_no_root_or_a_control_character_is_refused(string path) => Assert.Null(RemotePath.Normalize(path, "/home/u"));

    [Fact]
    public void A_path_is_made_normal_and_the_home_is_the_start()
    {
        Assert.Equal("/a/b", RemotePath.Normalize("//a/./b/", "/home/u"));
        Assert.Equal("/", RemotePath.Normalize("/", "/home/u"));
        Assert.Equal("/home/u", RemotePath.Normalize("", "/home/u"));
        Assert.Equal("/home/u/x", RemotePath.Normalize("~/x", "/home/u"));
        Assert.Null(RemotePath.Normalize("", null));          // a place without a home (the shared folder's "/" is explicit)
        Assert.Null(RemotePath.Normalize("/" + new string('a', 5000), "/"));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData(".", false)]
    [InlineData("..", false)]
    [InlineData("a/b", false)]
    [InlineData("a\tb", false)]
    [InlineData("   ", false)]
    [InlineData("report 1.txt", true)]
    public void A_new_name_has_no_slash_no_dots_only_no_control_character(string name, bool ok) => Assert.Equal(ok, RemotePath.ValidName(name));

    [Fact]
    public void A_name_that_a_hijacked_place_reports_never_becomes_a_part_of_a_path()
    {
        Assert.False(RemotePath.SafeSegment("../x"));
        Assert.False(RemotePath.SafeSegment("a/b"));
        Assert.True(RemotePath.SafeSegment(".hidden"));
        Assert.True(RemotePath.IsInside("/a", "/a/b"));
        Assert.False(RemotePath.IsInside("/a", "/ab"));
    }

    // ---- the shared folder ----

    [Fact]
    public void The_shared_folder_hides_dot_names_and_refuses_dotdot()
    {
        Make("root/open/file.txt", "x");
        Make("root/.secret/key.txt", "x");
        Make("root/.env", "x");
        var browser = new FileBrowser(Path.Combine(_dir, "root"));
        var names = browser.List("")!.Entries.Select(e => e.Name).ToList();
        Assert.Equal(["open"], names);
        Assert.Null(browser.List(".secret"));
        Assert.Null(browser.Resolve(".env"));
        Assert.Null(browser.Resolve("../root"));
        Assert.Null(browser.Resolve("open/../../x"));
        Assert.Null(FileBrowser.Segments("a/../b"));
        Assert.Null(FileBrowser.Segments("a/\0"));
        Assert.NotNull(browser.OpenRead("open/file.txt"));
    }

    [Fact]
    public void A_link_that_leaves_the_shared_folder_is_neither_listed_nor_opened_and_a_link_inside_is_allowed()
    {
        Make("outside/private.txt", "private");
        Make("root/inside/file.txt", "ok");
        Directory.CreateSymbolicLink(Path.Combine(_dir, "root", "out-dir"), Path.Combine(_dir, "outside"));
        File.CreateSymbolicLink(Path.Combine(_dir, "root", "out-file"), Path.Combine(_dir, "outside", "private.txt"));
        Directory.CreateSymbolicLink(Path.Combine(_dir, "root", "in-dir"), Path.Combine(_dir, "root", "inside"));
        var browser = new FileBrowser(Path.Combine(_dir, "root"));
        var names = browser.List("")!.Entries.Select(e => e.Name).Order().ToList();
        Assert.Equal(["in-dir", "inside"], names);
        Assert.Null(browser.List("out-dir"));
        Assert.Null(browser.OpenRead("out-file"));
        Assert.Null(browser.OpenRead("out-dir/private.txt"));
        Assert.NotNull(browser.OpenRead("in-dir/file.txt"));
    }

    // ---- trees ----

    [Fact]
    public async Task A_copy_merges_folders_never_replaces_without_overwrite_and_skips_links()
    {
        Make("a/dir/one.txt", "1");
        Make("a/dir/two.txt", "2");
        Make("b/dir/one.txt", "old");
        File.CreateSymbolicLink(Path.Combine(_dir, "a", "dir", "link"), "one.txt");
        await using var a = new LocalSession(Path.Combine(_dir, "a"));
        await using var b = new LocalSession(Path.Combine(_dir, "b"));
        var result = await FileTransfer.CopyAsync(a, b, ["/dir"], "/", sameHost: false, overwrite: false, FileLimits.Default, new TransferProgress(), default);
        Assert.Equal("old", File.ReadAllText(Path.Combine(_dir, "b", "dir", "one.txt")));
        Assert.Equal("2", File.ReadAllText(Path.Combine(_dir, "b", "dir", "two.txt")));
        Assert.False(File.Exists(Path.Combine(_dir, "b", "dir", "link")));
        Assert.Equal(1, result.SkippedExisting);
        await FileTransfer.CopyAsync(a, b, ["/dir"], "/", sameHost: false, overwrite: true, FileLimits.Default, new TransferProgress(), default);
        Assert.Equal("1", File.ReadAllText(Path.Combine(_dir, "b", "dir", "one.txt")));
    }

    [Fact]
    public async Task A_folder_cannot_be_copied_or_moved_into_itself()
    {
        Make("a/dir/sub/x.txt", "x");
        await using var a = new LocalSession(Path.Combine(_dir, "a"));
        var e = await Assert.ThrowsAsync<FileRuleException>(() => FileTransfer.CopyAsync(a, a, ["/dir"], "/dir/sub", sameHost: true, overwrite: false, FileLimits.Default, new TransferProgress(), default));
        Assert.Equal("into_itself", e.Code);
        Assert.False(Directory.Exists(Path.Combine(_dir, "a", "dir", "sub", "dir")));
    }

    [Fact]
    public async Task A_move_removes_the_source_only_after_the_copy_arrived()
    {
        Make("a/x.txt", "x");
        Make("b/.keep", "");
        await using var a = new LocalSession(Path.Combine(_dir, "a"));
        await using var b = new LocalSession(Path.Combine(_dir, "b"));
        await FileTransfer.MoveAsync(a, b, ["/x.txt"], "/", sameHost: false, overwrite: false, FileLimits.Default, new TransferProgress(), default);
        Assert.True(File.Exists(Path.Combine(_dir, "b", "x.txt")));
        Assert.False(File.Exists(Path.Combine(_dir, "a", "x.txt")));
    }

    [Fact]
    public async Task The_limits_of_a_tree_are_checked_before_anything_is_done()
    {
        for (var i = 0; i < 12; i++) Make($"a/many/f{i}.txt", "x");
        Make("a/deep/1/2/3/4/x.txt", "x");
        await using var a = new LocalSession(Path.Combine(_dir, "a"));
        var tooMany = await Assert.ThrowsAsync<FileRuleException>(() => FileTransfer.DeleteAsync(a, ["/many"], recursive: true, FileLimits.Default with { MaxItems = 10 }, new TransferProgress(), default));
        Assert.Equal("too_many_items", tooMany.Code);
        Assert.Equal(12, Directory.GetFiles(Path.Combine(_dir, "a", "many")).Length);          // nothing was deleted
        var tooDeep = await Assert.ThrowsAsync<FileRuleException>(() => FileTransfer.DeleteAsync(a, ["/deep"], recursive: true, FileLimits.Default with { MaxDepth = 3 }, new TransferProgress(), default));
        Assert.Equal("too_deep", tooDeep.Code);
        Assert.True(File.Exists(Path.Combine(_dir, "a", "deep", "1", "2", "3", "4", "x.txt")));
    }

    [Fact]
    public async Task A_folder_with_content_is_deleted_only_when_recursive_is_said_and_a_link_goes_as_a_link()
    {
        Make("a/dir/x.txt", "x");
        Make("a/target/keep.txt", "keep");
        Directory.CreateSymbolicLink(Path.Combine(_dir, "a", "dir", "to-target"), Path.Combine(_dir, "a", "target"));
        await using var a = new LocalSession(Path.Combine(_dir, "a"));
        await Assert.ThrowsAnyAsync<Exception>(() => FileTransfer.DeleteAsync(a, ["/dir"], recursive: false, FileLimits.Default, new TransferProgress(), default));
        Assert.True(File.Exists(Path.Combine(_dir, "a", "dir", "x.txt")));
        await FileTransfer.DeleteAsync(a, ["/dir"], recursive: true, FileLimits.Default, new TransferProgress(), default);
        Assert.False(Directory.Exists(Path.Combine(_dir, "a", "dir")));
        Assert.True(File.Exists(Path.Combine(_dir, "a", "target", "keep.txt")));          // the target of the link is untouched
    }

    [Fact]
    public async Task An_upload_arrives_under_a_temporary_name_and_a_too_large_body_leaves_nothing()
    {
        Make("a/.keep", "");
        await using var a = new LocalSession(Path.Combine(_dir, "a"));
        var written = await FileTransfer.WriteAtomicAsync(a, "/ok.bin", new MemoryStream(new byte[1000]), overwrite: false, maxBytes: 2000, 4096, null, default);
        Assert.Equal(1000, written);
        await Assert.ThrowsAsync<FileRuleException>(() => FileTransfer.WriteAtomicAsync(a, "/big.bin", new MemoryStream(new byte[5000]), overwrite: false, maxBytes: 2000, 4096, null, default));
        Assert.False(File.Exists(Path.Combine(_dir, "a", "big.bin")));
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir, "a"), "*.part"));
        await Assert.ThrowsAsync<RemoteFileException>(() => FileTransfer.WriteAtomicAsync(a, "/ok.bin", new MemoryStream(new byte[10]), overwrite: false, maxBytes: 2000, 4096, null, default));
        Assert.Equal(1000, new FileInfo(Path.Combine(_dir, "a", "ok.bin")).Length);          // an existing file stays without overwrite
    }

    [Fact]
    public async Task The_text_of_a_file_is_only_text_and_at_most_the_limit()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "a")); File.WriteAllBytes(Path.Combine(_dir, "a", "bin.dat"), [1, 2, 0, 3]);
        Make("a/t.txt", "hello ä");
        await using var a = new LocalSession(Path.Combine(_dir, "a"));
        Assert.Equal("hello ä", (await FileTransfer.ReadTextAsync(a, "/t.txt", FileLimits.Default, default)).Text);
        var e = await Assert.ThrowsAsync<FileRuleException>(() => FileTransfer.ReadTextAsync(a, "/bin.dat", FileLimits.Default, default));
        Assert.Equal("not_text", e.Code);
    }

    // ---- the preview ----

    [Fact]
    public void Only_the_fixed_list_of_types_is_shown_and_never_html_or_svg()
    {
        Assert.NotNull(FilePreview.ByName("a.PNG"));
        Assert.NotNull(FilePreview.ByName("a.pdf"));
        Assert.Null(FilePreview.ByName("a.html"));
        Assert.Null(FilePreview.ByName("a.svg"));
        Assert.Null(FilePreview.ByName("a.png.html"));
        Assert.Null(FilePreview.ByName("noextension"));
        var png = FilePreview.ByName("a.png")!;
        Assert.True(FilePreview.MatchesContent(png, [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0d, 0x0a, 0x1a, 0x0a]));
        Assert.False(FilePreview.MatchesContent(png, "<html><script>"u8));
    }

    [Fact]
    public void A_range_is_resolved_inside_the_file_and_one_beyond_it_is_unsatisfiable()
    {
        var ok = FilePreview.ResolveRange("bytes=10-19", false, 100, allowed: true);
        Assert.True(ok.Partial);
        Assert.Equal((10L, 19L), (ok.Start, ok.End));
        Assert.True(FilePreview.ResolveRange("bytes=200-300", false, 100, allowed: true).Unsatisfiable);
        var whole = FilePreview.ResolveRange("bytes=10-19", false, 100, allowed: false);          // a root place has no ranges
        Assert.False(whole.Partial);
        Assert.Equal((0L, 99L), (whole.Start, whole.End));
    }

    [Fact]
    public void A_downloaded_name_cannot_break_out_of_its_header()
    {
        var header = FilePreview.ContentDisposition("a\"; filename=\"evil\r\nX: y.txt");
        Assert.DoesNotContain("\r", header);
        Assert.DoesNotContain("\n", header);
        Assert.StartsWith("attachment", header);
    }

    // ---- the ticket of a read as root ----

    [Fact]
    public void A_root_ticket_works_once_for_that_person_place_action_and_path_and_for_a_minute()
    {
        var time = new ManualTime(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
        var tickets = new RootTickets(time);
        var me = Guid.NewGuid();
        var canon = RootTickets.Canon("rootbox", RootActions.Text, "/etc/hosts");
        var t = tickets.Issue(me, canon)!;
        Assert.False(tickets.Take(Guid.NewGuid(), t, canon));          // another person: refused, and used up
        Assert.False(tickets.Take(me, t, canon));
        t = tickets.Issue(me, canon)!;
        Assert.False(tickets.Take(me, t, RootTickets.Canon("rootbox", RootActions.Download, "/etc/hosts")));          // another action
        t = tickets.Issue(me, canon)!;
        Assert.False(tickets.Take(me, t, RootTickets.Canon("rootbox", RootActions.Text, "/etc/passwd")));          // another path
        t = tickets.Issue(me, canon)!;
        Assert.True(tickets.Take(me, t, canon));
        Assert.False(tickets.Take(me, t, canon));          // once
        t = tickets.Issue(me, canon)!;
        time.Advance(TimeSpan.FromSeconds(61));
        Assert.False(tickets.Take(me, t, canon));          // a minute
        Assert.False(tickets.Take(me, null, canon));
        Assert.False(tickets.Take(me, new string('x', 200), canon));
    }

    [Fact]
    public void A_person_has_at_most_twenty_tickets_open()
    {
        var tickets = new RootTickets(new ManualTime(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero)));
        var me = Guid.NewGuid();
        for (var i = 0; i < RootTickets.MaxPerUser; i++) Assert.NotNull(tickets.Issue(me, "c" + i));
        Assert.Null(tickets.Issue(me, "more"));
        Assert.NotNull(tickets.Issue(Guid.NewGuid(), "other person"));
    }

    // ---- the settings ----

    [Fact]
    public void A_missing_or_invalid_setting_never_switches_writing_on_and_falls_back_to_the_default()
    {
        Assert.False(FilesSettings.Parse([]).Write);
        Assert.Equal(2048, FilesSettings.Parse([]).MaxMb);
        Assert.False(FilesSettings.Parse([("files.write", "yes")]).Write);
        Assert.True(FilesSettings.Parse([("files.write", "true")]).Write);
        Assert.Equal(2048, FilesSettings.Parse([("files.max_mb", "0")]).MaxMb);
        Assert.Equal(2048, FilesSettings.Parse([("files.max_mb", "70000")]).MaxMb);
        Assert.Equal(5, FilesSettings.Parse([("files.max_mb", "5")]).MaxMb);
        Assert.Equal(50, FilesSettings.Parse([("files.preview_mb", "-3")]).PreviewMb);
    }

    [Fact]
    public async Task Parallel_starts_never_pass_the_limit_of_running_jobs_and_finished_jobs_stay_an_hour()
    {
        var clock = new StepClock();
        var jobs = new FileJobs(clock);
        var user = Guid.NewGuid();
        var release = new TaskCompletionSource();
        var started = new List<FileJob?>();
        await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => Task.Run(() =>
        {
            var job = jobs.Start(user, "copy", "place", async (_, _) => await release.Task);
            lock (started) started.Add(job);
        })));
        Assert.Equal(FileJobs.MaxRunning, started.Count(j => j is not null));
        release.SetResult();
        foreach (var j in started.Where(j => j is not null)) while (!j!.Final) await Task.Delay(10);
        clock.Now += (TimeSpan.FromMinutes(30));
        jobs.Sweep();
        Assert.NotNull(jobs.Get(user, started.First(j => j is not null)!.Id));
        clock.Now += (TimeSpan.FromMinutes(31));
        jobs.Sweep();
        Assert.Null(jobs.Get(user, started.First(j => j is not null)!.Id));
    }

    /// <summary>A running job is told once when it starts and is on its person's list alone until it ends (decision 126).</summary>
    [Fact]
    public async Task What_runs_is_listed_for_its_person_until_it_ends()
    {
        var began = new List<Guid>();
        var jobs = new FileJobs(new StepClock(), null, j => { began.Add(j.Id); return Task.CompletedTask; });
        Guid user = Guid.NewGuid(), other = Guid.NewGuid();
        var release = new TaskCompletionSource();
        var job = jobs.Start(user, "copy", "place", async (_, _) => await release.Task)!;
        Assert.Equal([job.Id], began);
        Assert.Equal([job.Id], jobs.Running(user).Select(j => j.Id));
        Assert.Empty(jobs.Running(other));
        release.SetResult();
        while (!job.Final) await Task.Delay(10);
        Assert.Empty(jobs.Running(user));
    }

    [Fact]
    public void The_share_of_a_job_goes_by_its_bytes_or_its_entries()
    {
        var p = new TransferProgress();
        Assert.Null(JobNotice.Share(p));
        p.SetTotals(4, 0); p.ItemDone();
        Assert.Equal(0.25, JobNotice.Share(p));
        p.SetTotals(4, 200); p.AddBytes(100);
        Assert.Equal(0.5, JobNotice.Share(p));
    }

    private sealed class StepClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    // ---- the history ----

    [Fact]
    public void A_run_that_was_cut_off_stays_in_the_history_when_the_same_step_succeeds_later()
    {
        FileAuditEntry Line(long id, string result, string path = "/a") => new(id, DateTimeOffset.UnixEpoch.AddMinutes(id), "NAS", "delete", path, result, null, null);
        long[] Shown(params FileAuditEntry[] lines) => [.. HistoryPage.WithoutEnded(lines).Select(e => e.Id)];
        Assert.Equal([2], Shown(Line(2, "ok"), Line(1, "started")));
        Assert.Equal([3, 1], Shown(Line(3, "ok"), Line(2, "started"), Line(1, "started")));          // 1 was cut off, 3 is the end of 2
        Assert.Equal([4, 2], Shown(Line(4, "failed"), Line(3, "started"), Line(2, "ok"), Line(1, "started")));
        Assert.Equal([2, 1], Shown(Line(2, "ok", "/b"), Line(1, "started")));
        Assert.Equal([2, 1], Shown(Line(2, "started"), Line(1, "ok")));
    }

    [Fact]
    public void A_large_photo_may_be_shrunk_and_a_large_picture_of_another_kind_may_not()
    {
        Assert.True(Files.Thumbs.ThumbCache.Allows(16_000, 12_000, "jpegload"));
        Assert.False(Files.Thumbs.ThumbCache.Allows(20_000, 12_000, "jpegload"));
        Assert.True(Files.Thumbs.ThumbCache.Allows(8_000, 5_000, "pngload"));
        Assert.False(Files.Thumbs.ThumbCache.Allows(16_000, 12_000, "pngload"));
        Assert.False(Files.Thumbs.ThumbCache.Allows(16_000, 12_000, null));
    }

    // ---- the search of a machine ----

    [Fact]
    public async Task A_search_of_a_machine_goes_on_behind_a_folder_that_is_too_large_and_one_that_cannot_be_read()
    {
        await using var s = new ListedSession { Limit = 3 }.Folder("/many").Folder("/closed").Folder("/trip").Folder("/trip/2026").File("/trip/2026/sea.txt").File("/closed/sea.txt");
        for (var i = 0; i < 6; i++) s.File($"/many/{i}.txt");
        s.Unlistable.Add("/closed");
        var found = await RemoteSearch.FindAsync(s, "/", "SEA", RemoteSearch.Budget, CancellationToken.None);
        Assert.Equal(["/trip/2026/sea.txt"], found!.Value.Results.Select(e => e.Path).ToArray());
        Assert.True(found.Value.Truncated);          // the large folder was not read whole, and it says so
        // no time: nothing is read, and that is said too
        var none = await RemoteSearch.FindAsync(s, "/", "sea", TimeSpan.Zero, CancellationToken.None);
        Assert.Empty(none!.Value.Results);
        Assert.True(none.Value.Truncated);
        Assert.Null(await RemoteSearch.FindAsync(s, "/", " ", RemoteSearch.Budget, CancellationToken.None));
    }
}
