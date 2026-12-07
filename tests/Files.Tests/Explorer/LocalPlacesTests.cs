using System.Net;
using Base.Data;
using Files.Explorer;

namespace Files.Tests.Explorer;

/// <summary>
/// The app's own two places (decision 15): "My files" (one folder per person, derived from the caller's id) and "Shared" (one folder for everybody), both writable without the switch "Write files". Two people against each other (the rule of this family for
/// a new way to read or write), the escapes of a write, and the temporary name. Everything is made up (SEC-06).
/// </summary>
public sealed class LocalPlacesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "files-local-" + Guid.NewGuid().ToString("N"));

    public LocalPlacesTests() => Directory.CreateDirectory(Path.Combine(_dir, "root"));

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private FileBrowser Browser() => new(Path.Combine(_dir, "root"));

    // ---- the folder of a person ----

    [Fact]
    public async Task One_person_writes_in_my_files_and_the_other_cannot_list_read_or_change_it()
    {
        await using var h = await ExplorerHost.StartAsync();
        await h.ProofAsync(h.AdminId);
        await h.ProofAsync(h.MemberId);
        h.MineFile(h.AdminId, "secret/plan.txt", "made-up plan");
        var up = await h.UploadAsync("mine", "/", "own.txt", "mine"u8.ToArray());
        Assert.True(up.Status == HttpStatusCode.OK, up.Body);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(h.Mine(h.AdminId), "own.txt")));

        // the member's "mine" is the member's own and empty; naming the admin's path or id gets nothing
        var list = await h.GetAsync("/files?place=mine", h.Member);
        Assert.Equal(HttpStatusCode.OK, list.Status);
        Assert.DoesNotContain("own.txt", list.Body);
        Assert.DoesNotContain("secret", list.Body);
        Assert.DoesNotContain("own.txt", (await h.GetAsync("/files?place=mine&path=%2Fsecret", h.Member)).Body);
        foreach (var url in new[] { "/files/entry?", "/files/text?", "/files/view?" })
            Assert.NotEqual(HttpStatusCode.OK, (await h.GetAsync(url + ExplorerHost.Q("mine", "/secret/plan.txt"), h.Member)).Status);
        Assert.NotEqual(HttpStatusCode.OK, (await h.GetAsync("/api/files/download?" + ExplorerHost.Q("mine", "/own.txt"), h.Member)).Status);
        Assert.NotEqual(HttpStatusCode.OK, (await h.GetAsync("/api/files/preview?" + ExplorerHost.Q("mine", "/own.txt"), h.Member)).Status);
        Assert.DoesNotContain("own.txt", (await h.GetAsync("/files?place=mine&path=%2F&q=own", h.Member)).Body);
        // the id of the other person is no place and no path: it is "no such place" and nothing
        Assert.DoesNotContain("own.txt", (await h.GetAsync("/files?place=" + h.AdminId.ToString("N") + "&path=%2F", h.Member)).Body);
        Assert.DoesNotContain("own.txt", (await h.GetAsync("/files?place=mine&path=" + Uri.EscapeDataString("/../" + h.AdminId.ToString("N")), h.Member)).Body);

        // changes by the member hit the member's own folder only
        Assert.NotEqual(HttpStatusCode.SeeOther, (await h.PostAsync("/files/rename?" + ExplorerHost.Q("mine", "/own.txt"), h.Member, ("name", "x.txt"))).Status);
        var made = await h.PostAsync("/files/new-folder?place=mine&dir=%2F", h.Member, ("name", "memberdir"));
        Assert.Equal(HttpStatusCode.SeeOther, made.Status);
        Assert.True(Directory.Exists(Path.Combine(h.Mine(h.MemberId), "memberdir")));
        Assert.False(Directory.Exists(Path.Combine(h.Mine(h.AdminId), "memberdir")));
        var del = await h.PostAsync("/files/bulk?place=mine&dir=%2F", h.Member, ("do", "delete_go"), ("p", "/own.txt"), ("p", "/secret"), ("recursive", "1"));
        await h.JobEndAsync(del, h.Member);
        Assert.True(File.Exists(Path.Combine(h.Mine(h.AdminId), "own.txt")));
        Assert.True(File.Exists(Path.Combine(h.Mine(h.AdminId), "secret", "plan.txt")));

        // and the admin still sees all of theirs
        Assert.Contains("own.txt", (await h.GetAsync("/files?place=mine", h.Admin)).Body);
    }

    [Fact]
    public async Task A_subfolder_with_a_file_lists_that_file_in_my_files_and_in_shared()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "Trip 2026/beach.png", "x");
        h.SharedFile("Photos/team.png", "y");
        var mine = await h.GetAsync("/files?place=mine&path=" + Uri.EscapeDataString("/Trip 2026"));
        Assert.Equal(HttpStatusCode.OK, mine.Status);
        Assert.Contains("beach.png", mine.Body);
        Assert.DoesNotContain("team.png", mine.Body);
        var shared = await h.GetAsync("/files?place=shared&path=%2FPhotos");
        Assert.Equal(HttpStatusCode.OK, shared.Status);
        Assert.Contains("team.png", shared.Body);
    }

    [Fact]
    public async Task The_places_are_my_files_then_shared_then_machines_and_the_explorer_opens_my_files()
    {
        await using var h = await ExplorerHost.StartAsync();
        var page = await h.GetAsync("/files");
        Assert.Equal(HttpStatusCode.OK, page.Status);
        var mine = page.Body.IndexOf("My files", StringComparison.Ordinal);
        var shared = page.Body.IndexOf("Shared", mine + 1, StringComparison.Ordinal);
        var machine = page.Body.IndexOf("host1", StringComparison.Ordinal);
        Assert.True(mine >= 0 && shared > mine && machine > shared, "order My files, Shared, machines");
        Assert.Contains("aria-current=\"page\"", page.Body);
        h.MineFile(h.AdminId, "first.txt", "x");
        Assert.Contains("first.txt", (await h.GetAsync("/files")).Body);        // no place named: "mine"
        var german = new HttpRequestMessage(HttpMethod.Get, "/files");
        german.Headers.Add("Cookie", ExplorerHost.Cookie(h.Admin));
        german.Headers.Add("Accept-Language", "de");
        Assert.Contains("Meine Dateien", (await h.SendAsync(german)).Body);
    }

    // ---- shared ----

    [Fact]
    public async Task Both_people_write_in_the_shared_folder_and_see_each_other()
    {
        await using var h = await ExplorerHost.StartAsync();
        await h.ProofAsync(h.AdminId);
        await h.ProofAsync(h.MemberId);
        Assert.Equal(HttpStatusCode.OK, (await h.UploadAsync("shared", "/", "from-admin.txt", [1])).Status);
        Assert.Equal(HttpStatusCode.OK, (await h.UploadAsync("shared", "/", "from-member.txt", [2], h.Member)).Status);
        Assert.True(File.Exists(Path.Combine(h.Shared, "from-admin.txt")) && File.Exists(Path.Combine(h.Shared, "from-member.txt")));
        var list = await h.GetAsync("/files?place=shared", h.Member);
        Assert.Contains("from-admin.txt", list.Body);
        Assert.Contains("from-member.txt", list.Body);
        Assert.Contains("New folder", list.Body);
        var renamed = await h.PostAsync("/files/rename?" + ExplorerHost.Q("shared", "/from-admin.txt"), h.Member, ("name", "renamed.txt"));
        Assert.Equal(HttpStatusCode.SeeOther, renamed.Status);
        Assert.True(File.Exists(Path.Combine(h.Shared, "renamed.txt")));
        Assert.Contains("renamed.txt", (await h.GetAsync("/files?place=shared&path=%2F&q=renamed")).Body);
    }

    [Fact]
    public async Task Local_places_change_with_the_switch_off_and_a_machine_is_still_refused()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("host1", "a.txt", "x");
        await h.WriteOnAsync(false);
        await h.ProofAsync(h.AdminId);
        Assert.Equal(HttpStatusCode.OK, (await h.UploadAsync("mine", "/", "n.txt", [1])).Status);
        Assert.Equal(HttpStatusCode.OK, (await h.UploadAsync("shared", "/", "n.txt", [1])).Status);
        Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync("/files/new-folder?place=mine&dir=%2F", h.Admin, ("name", "d"))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.UploadAsync("host1", "/", "n.txt", [1])).Status);
        Assert.Contains("switched off", (await h.PostAsync("/files/rename?" + ExplorerHost.Q("host1", "/a.txt"), h.Admin, ("name", "b.txt"))).Body);
        Assert.True(File.Exists(h.HostPath("host1", "a.txt")));
        Assert.Contains("Changing files on machines is switched off", (await h.GetAsync("/files?place=host1")).Body);
        // a change on a local place still needs the proof of the person and still leaves its history
        await h.Kit.Data.ExecAsync("update sessions set confirmed_at = null where user_id = $1", CancellationToken.None, h.AdminId);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.UploadAsync("mine", "/", "n2.txt", [1])).Status);
        Assert.True(await h.CountAsync("select count(*) from files_audit where place_id = 'mine' and result = 'ok'") >= 2);
    }

    [Fact]
    public async Task Copy_and_move_between_my_files_and_shared_work_as_jobs()
    {
        await using var h = await ExplorerHost.StartAsync();
        await h.ProofAsync(h.AdminId);
        h.MineFile(h.AdminId, "docs/a.txt", "A");
        h.MineFile(h.AdminId, "move-me.txt", "M");
        var copy = await h.JobEndAsync(await h.PostAsync("/files/bulk?place=mine&dir=%2F", h.Admin, ("do", "copy_go"), ("p", "/docs"), ("target_place", "shared"), ("target_dir", "/")));
        Assert.Contains("Done", copy);
        Assert.Equal("A", File.ReadAllText(Path.Combine(h.Shared, "docs", "a.txt")));
        Assert.True(File.Exists(Path.Combine(h.Mine(h.AdminId), "docs", "a.txt")));
        await h.JobEndAsync(await h.PostAsync("/files/bulk?place=mine&dir=%2F", h.Admin, ("do", "move_go"), ("p", "/move-me.txt"), ("target_place", "shared"), ("target_dir", "/docs")));
        Assert.Equal("M", File.ReadAllText(Path.Combine(h.Shared, "docs", "move-me.txt")));
        Assert.False(File.Exists(Path.Combine(h.Mine(h.AdminId), "move-me.txt")));
        Assert.Empty(Directory.GetFiles(h.Shared, ".files-*", SearchOption.AllDirectories));
        // the question page offers both local places as targets
        var ask = await h.PostAsync("/files/bulk?place=shared&dir=%2F", h.Admin, ("do", "copy"), ("p", "/docs"));
        Assert.Contains("My files", ask.Body);
    }

    [Fact]
    public async Task A_download_and_a_search_work_in_both_local_places_and_a_temporary_file_is_never_listed()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "inv/Invoice-1.pdf", "x");
        h.SharedFile("b/Invoice-2.pdf", "x");
        Assert.Contains("Invoice-1.pdf", (await h.GetAsync("/files?place=mine&path=%2F&q=invoice")).Body);
        Assert.Contains("Invoice-2.pdf", (await h.GetAsync("/files?place=shared&path=%2F&q=invoice")).Body);
        Assert.Equal(HttpStatusCode.OK, (await h.GetAsync("/api/files/download?" + ExplorerHost.Q("mine", "/inv/Invoice-1.pdf"))).Status);
        File.WriteAllText(Path.Combine(h.Mine(h.AdminId), ".files-0123456789ab.part"), "half");
        var list = await h.GetAsync("/files?place=mine");
        Assert.DoesNotContain(".files-", list.Body);
        Assert.NotEqual(HttpStatusCode.OK, (await h.GetAsync("/api/files/download?" + ExplorerHost.Q("mine", "/.files-0123456789ab.part"))).Status);
        Assert.DoesNotContain(".files-", (await h.GetAsync("/files?place=mine&path=%2F&q=files-")).Body);
    }

    // ---- the browser: escapes of a write ----

    [Fact]
    public async Task A_write_never_leaves_the_root_names_nothing_hidden_and_never_follows_a_link()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "outside"));
        File.WriteAllText(Path.Combine(_dir, "outside", "private.txt"), "private");
        Directory.CreateDirectory(Path.Combine(_dir, "root", "inside"));
        File.WriteAllText(Path.Combine(_dir, "root", "keep.txt"), "keep");
        Directory.CreateSymbolicLink(Path.Combine(_dir, "root", "out-dir"), Path.Combine(_dir, "outside"));
        File.CreateSymbolicLink(Path.Combine(_dir, "root", "out-file"), Path.Combine(_dir, "outside", "private.txt"));
        File.CreateSymbolicLink(Path.Combine(_dir, "root", "dangling"), Path.Combine(_dir, "outside", "not-there.txt"));
        await using var s = new LocalFiles(Browser());
        var outside = Path.Combine(_dir, "outside");

        // "..", a hidden name, a link as the parent
        await Assert.ThrowsAsync<RemoteFileException>(() => s.CreateAsync("/../outside/x.txt", default));
        await Assert.ThrowsAsync<RemoteFileException>(() => s.CreateAsync("/inside/../../outside/x.txt", default));
        await Assert.ThrowsAsync<RemoteFileException>(() => s.CreateAsync("/.hidden", default));
        await Assert.ThrowsAsync<RemoteFileException>(() => s.CreateAsync("/.files-notatempname", default));
        await Assert.ThrowsAsync<RemoteFileException>(() => s.CreateAsync("/out-dir/x.txt", default));
        await Assert.ThrowsAsync<RemoteFileException>(() => s.CreateDirectoryAsync("/out-dir/made", default));
        await Assert.ThrowsAsync<RemoteFileException>(() => s.CreateDirectoryAsync("/.hidden-dir", default));
        await Assert.ThrowsAsync<RemoteFileException>(() => s.RenameAsync("/keep.txt", "/out-dir/keep.txt", false, false, default));
        await Assert.ThrowsAsync<RemoteFileException>(() => s.RenameAsync("/keep.txt", "/.hidden", false, false, default));
        await Assert.ThrowsAsync<RemoteFileException>(() => s.RenameAsync("/out-dir/private.txt", "/p.txt", false, false, default));
        await Assert.ThrowsAsync<RemoteFileException>(() => s.DeleteFileAsync("/out-dir/private.txt", false, default));
        Assert.Equal(["private.txt"], Directory.GetFiles(outside).Select(Path.GetFileName).ToArray());
        Assert.Equal("private", File.ReadAllText(Path.Combine(outside, "private.txt")));

        // a link as the FINAL component: never written through, never replaced, never followed
        await Assert.ThrowsAsync<RemoteFileException>(() => s.CreateAsync("/out-file", default));
        await Assert.ThrowsAsync<RemoteFileException>(() => s.CreateAsync("/dangling", default));
        Assert.False(File.Exists(Path.Combine(outside, "not-there.txt")));
        await Assert.ThrowsAsync<RemoteFileException>(() => s.RenameAsync("/keep.txt", "/out-file", true, false, default));
        Assert.Equal("private", File.ReadAllText(Path.Combine(outside, "private.txt")));

        // deleting a link deletes the link and never what it points to
        await s.DeleteFileAsync("/out-file", isLink: true, default);
        await s.DeleteFileAsync("/dangling", isLink: true, default);
        await s.DeleteFileAsync("/out-dir", isLink: true, default);
        Assert.False(File.Exists(Path.Combine(_dir, "root", "out-file")) || Directory.Exists(Path.Combine(_dir, "root", "out-dir")));
        Assert.Equal("private", File.ReadAllText(Path.Combine(outside, "private.txt")));
    }

    [Fact]
    public async Task The_operations_of_a_local_session_do_what_they_say()
    {
        File.WriteAllText(Path.Combine(_dir, "root", "a.txt"), "A");
        File.WriteAllText(Path.Combine(_dir, "root", "b.txt"), "B");
        Directory.CreateDirectory(Path.Combine(_dir, "root", "dir"));
        File.CreateSymbolicLink(Path.Combine(_dir, "root", "link-to-a"), "a.txt");
        await using var s = new LocalFiles(Browser());

        await s.CreateDirectoryAsync("/new", default);
        await Assert.ThrowsAsync<RemoteFileException>(() => s.CreateDirectoryAsync("/new", default));        // Exists
        await using (var w = await s.CreateAsync("/new/c.txt", default)) await w.WriteAsync("C"u8.ToArray());
        Assert.Equal("C", File.ReadAllText(Path.Combine(_dir, "root", "new", "c.txt")));
        var again = await Assert.ThrowsAsync<RemoteFileException>(() => s.CreateAsync("/new/c.txt", default));
        Assert.Equal(RemoteFileError.Exists, again.Error);
        Assert.Equal("C", File.ReadAllText(Path.Combine(_dir, "root", "new", "c.txt")));

        // rename: Exists without overwrite, a file replaces a file only with it, a folder is never replaced by a file
        Assert.Equal(RemoteFileError.Exists, (await Assert.ThrowsAsync<RemoteFileException>(() => s.RenameAsync("/a.txt", "/b.txt", false, false, default))).Error);
        await Assert.ThrowsAsync<RemoteFileException>(() => s.RenameAsync("/a.txt", "/dir", true, false, default));
        await Assert.ThrowsAsync<RemoteFileException>(() => s.RenameAsync("/dir", "/b.txt", true, false, default));
        Assert.True(Directory.Exists(Path.Combine(_dir, "root", "dir")));
        await s.RenameAsync("/a.txt", "/b.txt", true, false, default);
        Assert.Equal("A", File.ReadAllText(Path.Combine(_dir, "root", "b.txt")));
        await s.RenameAsync("/dir", "/dir2", false, false, default);
        Assert.True(Directory.Exists(Path.Combine(_dir, "root", "dir2")));

        // a link is seen as a link, renamed as a link and deleted as a link
        File.WriteAllText(Path.Combine(_dir, "root", "a.txt"), "A2");
        var stat = await s.StatAsync("/link-to-a", follow: false, default);
        Assert.Equal(RemoteKind.Link, stat!.Kind);
        Assert.Equal(RemoteKind.File, stat.Resolved);
        Assert.Equal(RemoteKind.File, (await s.StatAsync("/link-to-a", follow: true, default))!.Kind);
        await s.RenameAsync("/link-to-a", "/link2", false, true, default);
        Assert.NotNull(new FileInfo(Path.Combine(_dir, "root", "link2")).LinkTarget);
        await s.DeleteFileAsync("/link2", true, default);
        Assert.Equal("A2", File.ReadAllText(Path.Combine(_dir, "root", "a.txt")));

        // folders: only an empty one goes
        Assert.Equal(RemoteFileError.NotEmpty, (await Assert.ThrowsAsync<RemoteFileException>(() => s.DeleteDirectoryAsync("/new", default))).Error);
        await s.DeleteFileAsync("/new/c.txt", false, default);
        await s.DeleteDirectoryAsync("/new", default);
        Assert.False(Directory.Exists(Path.Combine(_dir, "root", "new")));
        await Assert.ThrowsAsync<RemoteFileException>(() => s.DeleteFileAsync("/dir2", false, default));         // a folder is no file
    }

    [Fact]
    public async Task The_temporary_name_is_creatable_and_renameable_but_never_listed_or_made_by_hand()
    {
        await using var s = new LocalFiles(Browser());
        var temp = "/.files-0123456789ab.part";
        Assert.True(FileBrowser.IsTempName(RemotePath.NameOf(temp)));
        Assert.False(RemotePath.ValidName(RemotePath.NameOf(temp)));         // nobody names a file like that
        await using (var w = await s.CreateAsync(temp, default)) await w.WriteAsync("data"u8.ToArray());
        Assert.Equal(4, (await s.StatAsync(temp, follow: false, default))!.Size);
        Assert.Empty((await s.ListAsync("/", 100, default)).Entries);
        Assert.Null(Browser().List("")!.Entries.FirstOrDefault());
        await s.RenameAsync(temp, "/final.txt", false, false, default);
        Assert.Equal(["final.txt"], (await s.ListAsync("/", 100, default)).Entries.Select(e => e.Name).ToArray());
        // a whole write through the transfer layer leaves no temporary file
        await FileTransfer.WriteAtomicAsync(s, "/viaWriter.txt", new MemoryStream("hello"u8.ToArray()), false, 1000, 4096, null, default);
        Assert.Equal("hello", File.ReadAllText(Path.Combine(_dir, "root", "viaWriter.txt")));
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir, "root"), ".files-*"));
        // a too large write cleans up
        await Assert.ThrowsAsync<FileRuleException>(() => FileTransfer.WriteAtomicAsync(s, "/big.txt", new MemoryStream(new byte[100]), false, 10, 4096, null, default));
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir, "root"), ".files-*"));
        Assert.False(File.Exists(Path.Combine(_dir, "root", "big.txt")));
    }
}
