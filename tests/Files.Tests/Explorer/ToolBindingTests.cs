using Base.Data;
using Files.Explorer;
using Files.Tools;
using Files.Trash;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Explorer;

/// <summary>
/// A person's yes holds for the entries they saw and for nothing else (decision 110): what changes while the question is open, or while the job runs, is never copied, moved, renamed, replaced or deleted. Made-up names (SEC-06).
/// </summary>
public sealed class ToolBindingTests
{
    private static async Task<(ExplorerHost Host, string Token)> StartAsync()
    {
        var h = await ExplorerHost.StartAsync();
        await h.WriteOnAsync();
        await h.ReleaseAsync(h.Admin, "mine", "/");
        foreach (var place in new[] { "host1", "host2" })
        {
            h.Hosts.Dir(place);
            await h.ReleaseAsync(h.Admin, place, "/");
        }
        return (h, await h.TokenAsync(h.AdminId));
    }

    private static async Task<string> AskedAsync(ExplorerHost h, string token, string tool, object arguments, string field = "version")
    {
        var r = await h.CallAsync(token, tool, arguments);
        var said = ToolKit.Json(r.Text);
        Assert.Equal("approval_needed", said.GetProperty("error").GetString());
        var preview = said.GetProperty("preview");
        return field == "note" ? preview.GetProperty("note").GetString()! : preview.GetProperty("items")[0].GetProperty(field).GetString()!;
    }

    private static async Task<FileJob> EndAsync(ExplorerHost h, Guid id)
    {
        var job = h.Kit.App.Services.GetRequiredService<FileJobs>().Get(h.AdminId, id)!;
        for (var i = 0; i < 200 && !job.Final; i++) await Task.Delay(50);
        Assert.True(job.Final);
        return job;
    }

    private static string[] Parts(ExplorerHost h, string place) => Directory.GetFiles(h.Hosts.Dir(place), "*.part", SearchOption.AllDirectories);

    [Fact]
    public async Task A_copy_a_move_and_a_rename_take_only_the_entry_the_person_saw()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        var mine = h.Mine(h.AdminId);
        h.MineFile(h.AdminId, "holiday.jpg", "sea");
        h.MineFile(h.AdminId, "contract.pdf", "do not send this");
        h.HostFile("host1", "a.txt", "a");
        h.HostFile("host1", "b.txt", "the other one");
        var send = new SendArgs("mine", ["/holiday.jpg"], "/", "host1");
        var seen = await AskedAsync(h, token, "copy_on_machine", new { place = "mine", paths = new[] { "/holiday.jpg" }, targetDir = "/", targetPlace = "host1" });
        var named = await AskedAsync(h, token, "rename_on_machine", new { place = "host1", path = "/a.txt", name = "c.txt" });

        // the names change places while the question is open
        File.Move(Path.Combine(mine, "holiday.jpg"), Path.Combine(mine, "x"));
        File.Move(Path.Combine(mine, "contract.pdf"), Path.Combine(mine, "holiday.jpg"));
        File.Move(h.HostPath("host1", "b.txt"), h.HostPath("host1", "a.txt"), overwrite: true);

        Assert.Equal("files.changed", (await h.AsAiAsync<CopyOnMachine, SendArgs, AiSent>(token, send with { Versions = [seen] })).Error!.Code);
        Assert.Equal("files.changed", (await h.AsAiAsync<MoveOnMachine, SendArgs, AiSent>(token, send with { Versions = [seen] })).Error!.Code);
        Assert.Equal("files.changed", (await h.AsAiAsync<RenameOnMachine, RenameOnMachineArgs, AiMade>(token, new RenameOnMachineArgs("host1", "/a.txt", "c.txt", named))).Error!.Code);
        Assert.False(File.Exists(h.HostPath("host1", "holiday.jpg")));
        Assert.False(File.Exists(h.HostPath("host1", "c.txt")));
        Assert.Equal("files.invalid_request", (await h.AsAiAsync<CopyOnMachine, SendArgs, AiSent>(token, send with { Versions = [seen, seen] })).Error!.Code);
    }

    [Fact]
    public async Task What_changes_while_the_job_copies_never_arrives()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        h.HostFile("host1", "a.txt", "aaaa");
        h.HostFile("host1", "z.txt", "zzzz");
        var send = new SendArgs("host1", ["/a.txt", "/z.txt"], "/", "host2");
        var versions = (await h.AsAiAsync<CopyOnMachine, SendArgs, AiSent>(token, send)).Error!.Fields!["versions"].Split(',');

        // the second entry becomes another one while the first is read
        h.Hosts.Reading = () => { h.Hosts.Reading = null; h.HostFile("host1", "z.txt", "secret"); return Task.CompletedTask; };
        var job = await EndAsync(h, (await h.AsAiAsync<CopyOnMachine, SendArgs, AiSent>(token, send with { Versions = versions })).Value.Job);
        Assert.Equal(("failed", "changed"), (job.State, job.Error));
        Assert.Equal("aaaa", File.ReadAllText(h.HostPath("host2", "a.txt")));
        Assert.False(File.Exists(h.HostPath("host2", "z.txt")));

        // the very file that is read is swapped between the look and the opening, for one of the same length
        send = send with { Paths = ["/z.txt"] };
        versions = (await h.AsAiAsync<CopyOnMachine, SendArgs, AiSent>(token, send)).Error!.Fields!["versions"].Split(',');
        h.Hosts.Reading = () => { h.Hosts.Reading = null; h.HostFile("host1", "z.txt", "SECRET"); return Task.CompletedTask; };
        job = await EndAsync(h, (await h.AsAiAsync<CopyOnMachine, SendArgs, AiSent>(token, send with { Versions = versions })).Value.Job);
        Assert.Equal(("failed", "changed"), (job.State, job.Error));
        Assert.False(File.Exists(h.HostPath("host2", "z.txt")));
        Assert.Empty(Parts(h, "host2"));

        // something new in a folder that is being sent
        h.HostFile("host1", "box/sub/one.txt", "1");
        h.HostFile("host1", "box/two.txt", "2");
        send = send with { Paths = ["/box"] };
        versions = (await h.AsAiAsync<CopyOnMachine, SendArgs, AiSent>(token, send)).Error!.Fields!["versions"].Split(',');
        h.Hosts.Reading = () => { h.Hosts.Reading = null; h.HostFile("host1", "box/two.txt", "another"); h.HostFile("host1", "box/sub/one.txt", "another"); return Task.CompletedTask; };
        job = await EndAsync(h, (await h.AsAiAsync<CopyOnMachine, SendArgs, AiSent>(token, send with { Versions = versions })).Value.Job);
        Assert.Equal(("failed", "changed"), (job.State, job.Error));
        Assert.DoesNotContain(Directory.GetFiles(h.HostPath("host2", "box"), "*", SearchOption.AllDirectories), f => File.ReadAllText(f) == "another");
    }

    [Fact]
    public async Task A_move_to_another_place_keeps_a_source_that_changed_after_it_was_copied()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        h.HostFile("host1", "a.txt", "aaaa");
        var send = new SendArgs("host1", ["/a.txt"], "/", "host2");
        var versions = (await h.AsAiAsync<MoveOnMachine, SendArgs, AiSent>(token, send)).Error!.Fields!["versions"].Split(',');
        h.Hosts.Changing = (step, _) => { if (step == "rename") { h.Hosts.Changing = null; h.HostFile("host1", "a.txt", "newer"); } };
        var job = await EndAsync(h, (await h.AsAiAsync<MoveOnMachine, SendArgs, AiSent>(token, send with { Versions = versions })).Value.Job);
        Assert.Equal("done", job.State);
        Assert.Equal(1, job.Progress.Left);
        Assert.Equal("newer", File.ReadAllText(h.HostPath("host1", "a.txt")));
        Assert.Equal("aaaa", File.ReadAllText(h.HostPath("host2", "a.txt")));
    }

    /// <summary>A place whose files say no size until they are read, as Google documents do.</summary>
    private sealed class Unsized(IFileSession inner) : IFileSession
    {
        private static RemoteEntry No(RemoteEntry e) => e.Kind == RemoteKind.File ? e with { Size = -1 } : e;
        public string HomeDirectory => inner.HomeDirectory;
        public async Task<RemoteListing> ListAsync(string directory, int limit, CancellationToken ct) => await inner.ListAsync(directory, limit, ct) is var l ? l with { Entries = [.. l.Entries.Select(No)] } : l;
        public async Task<RemoteEntry?> StatAsync(string path, bool follow, CancellationToken ct) => await inner.StatAsync(path, follow, ct) is { } e ? No(e) : null;
        public Task<Stream> OpenReadAsync(string path, CancellationToken ct) => inner.OpenReadAsync(path, ct);
        public Task<Stream> CreateAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task RenameAsync(string from, string to, bool overwrite, bool fromIsLink, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteFileAsync(string path, bool isLink, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteDirectoryAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task CreateDirectoryAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Fact]
    public async Task A_file_that_does_not_say_its_size_is_copied_when_it_was_approved()
    {
        var root = Directory.CreateTempSubdirectory("files-unsized-").FullName;
        try
        {
            foreach (var dir in new[] { "a/box", "b" }) Directory.CreateDirectory(Path.Combine(root, dir));
            File.WriteAllText(Path.Combine(root, "a", "box", "plan"), "a document");
            var (from, to) = (new Unsized(new LocalSession(Path.Combine(root, "a"))), new LocalSession(Path.Combine(root, "b")));
            await FileTransfer.CopyAsync(from, to, ["/box"], "/", sameHost: false, overwrite: false, FileLimits.Default, new TransferProgress(), default,
                e => AiVersion.LookAsync(from, e.Path, e, follow: false, sent: true, default));
            Assert.Equal("a document", File.ReadAllText(Path.Combine(root, "b", "box", "plan")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task A_folder_on_a_machine_loses_only_what_the_person_saw_in_it()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        foreach (var file in new[] { "big/a.txt", "big/b.txt", "big/sub/c.txt", "big/gone/d.txt" }) h.HostFile("host1", file, file);
        var args = new { place = "host1", paths = new[] { "/big" }, recursive = true };
        var seen = await AskedAsync(h, token, "delete", args);

        string? changed = null;
        h.Hosts.Changing = (step, path) =>
        {
            if (step != "delete" || changed is not null) return;
            // while the first file goes: a file and a folder arrive in what is being deleted, and one that was seen becomes another one
            changed = path == "/big/a.txt" ? "big/b.txt" : "big/a.txt";
            if (File.Exists(h.HostPath("host1", changed))) h.HostFile("host1", changed, "something else"); else h.HostFile("host1", changed, "back again");
            h.HostFile("host1", "big/sub/new.txt", "new");
            h.HostFile("host1", "big/late/x.txt", "late");
        };
        var job = await EndAsync(h, (await h.AsAiAsync<Delete, DeleteArgs, DeleteStarted>(token, new DeleteArgs("host1", ["/big"], true, [seen]))).Value.Job);

        Assert.Equal("done", job.State);
        Assert.True(File.Exists(h.HostPath("host1", "big/late/x.txt")));
        Assert.True(File.Exists(h.HostPath("host1", changed!)));
        Assert.True(job.Progress.Left >= 1);
        // and says so: to the AI and in the history
        Assert.True((await h.CallAsync(token, "read_job", new { id = job.Id })).Text is { } said && said.Contains("\"left\":" + job.Progress.Left), "read_job");
        Assert.Equal(1L, await h.CountAsync("select count(*) from files_audit where action = 'delete' and result = 'ok' and detail like 'left %'"));
    }

    [Fact]
    public async Task A_file_that_comes_into_a_folder_before_its_turn_stays()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        foreach (var file in new[] { "big/one/a.txt", "big/two/b.txt" }) h.HostFile("host1", file, file);
        var seen = await AskedAsync(h, token, "delete", new { place = "host1", paths = new[] { "/big" }, recursive = true });
        string? other = null;
        h.Hosts.Changing = (step, path) =>
        {
            if (step != "delete" || other is not null) return;
            other = path == "/big/one/a.txt" ? "big/two/new.txt" : "big/one/new.txt";          // in the folder that is not listed yet
            h.HostFile("host1", other, "moved in meanwhile");
        };
        var job = await EndAsync(h, (await h.AsAiAsync<Delete, DeleteArgs, DeleteStarted>(token, new DeleteArgs("host1", ["/big"], true, [seen]))).Value.Job);
        Assert.Equal("done", job.State);
        Assert.Equal("moved in meanwhile", File.ReadAllText(h.HostPath("host1", other!)));
        Assert.Equal([h.HostPath("host1", other!)], Directory.GetFiles(h.HostPath("host1", "big"), "*", SearchOption.AllDirectories));
        Assert.Equal(1, job.Progress.Left);
    }

    [Fact]
    public async Task Without_asking_ends_at_a_link_and_at_a_backslash()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        h.HostFile("host1", "data/d.txt", "d");
        h.HostFile("host1", "in/own/o.txt", "o");
        Directory.CreateDirectory(h.HostPath("host1", "in/dst"));
        Directory.CreateSymbolicLink(h.HostPath("host1", "in/door"), h.HostPath("host1", "data"));
        await h.ReleaseAsync(h.Admin, "host1", "/in");
        await h.QuietAsync(h.AdminId, "host1", "/in");
        await h.FreeAsync(h.AdminId, "make_folder", "create_text", "rename", "copy", "move");
        string State() => string.Join('\n', Directory.GetFileSystemEntries(h.Hosts.Dir("host1"), "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
        var before = State();
        foreach (var (tool, args) in new (string, object)[]
        {
            ("make_folder", new { place = "host1", dir = "/in/door", name = "new" }),
            ("create_text", new { place = "host1", dir = "/in/door", name = "new.txt", text = "x" }),
            ("rename", new { place = "host1", path = "/in/door/d.txt", name = "e.txt" }),
            ("rename", new { place = "host1", path = "/in/door", name = "gate" }),
            ("copy", new { place = "host1", paths = new[] { "/in/own/o.txt" }, targetDir = "/in/door" }),
            ("move", new { place = "host1", paths = new[] { "/in/door/d.txt" }, targetDir = "/in/dst" }),
            ("make_folder", new { place = "host1", dir = "/in", name = "a\\..\\..\\data\\new" }),
        })
        {
            var r = await h.CallAsync(token, tool, args);
            Assert.True(r.Error, tool + " " + r.Text);
            Assert.True(r.Text.Contains("files.asks_there") || r.Text.Contains("files.invalid_name"), tool + " " + r.Text);
        }
        Assert.Equal(before, State());
        // a folder on the way with a backslash in its name, which a Windows server would take for steps
        Directory.CreateDirectory(h.HostPath("host1", "in/a\\..\\..\\data"));
        var slash = await h.CallAsync(token, "make_folder", new { place = "host1", dir = "/in/a\\..\\..\\data", name = "new" });
        Assert.Contains("files.asks_there", slash.Text);
        // the folder itself works as before
        Assert.False((await h.CallAsync(token, "make_folder", new { place = "host1", dir = "/in/own", name = "new" })).Error);
        Assert.False((await h.CallAsync(token, "rename", new { place = "host1", path = "/in/own/o.txt", name = "p.txt" })).Error);
    }

    [Fact]
    public async Task A_folder_that_is_swapped_for_a_link_gives_nothing_away()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        await h.ReleaseAsync(h.Admin, "host1", "/", released: false);
        h.HostFile("host1", "outside/x.txt", "not for the AI");
        h.HostFile("host1", "in/p/door/x.txt", "for the AI");
        Directory.CreateDirectory(h.HostPath("host1", "in/q"));
        Directory.CreateSymbolicLink(h.HostPath("host1", "in/q/door"), h.HostPath("host1", "outside"));
        await h.ReleaseAsync(h.Admin, "host1", "/in");
        await h.QuietAsync(h.AdminId, "host1", "/in");
        await h.FreeAsync(h.AdminId, "rename");
        var read = new { place = "host1", path = "/in/p/door/x.txt" };
        Assert.Contains("for the AI", (await h.CallAsync(token, "read_file_text", read)).Text);

        // without a question no folder with a link in it changes its name; one without does
        Assert.Contains("files.asks_there", (await h.CallAsync(token, "rename", new { place = "host1", path = "/in/q", name = "r" })).Text);
        Assert.False((await h.CallAsync(token, "rename", new { place = "host1", path = "/in/p", name = "r" })).Error);
        Assert.False((await h.CallAsync(token, "rename", new { place = "host1", path = "/in/r", name = "p" })).Error);

        // and when the swap happens anyway, between the look and the opening, the opened file is given to nobody
        h.Hosts.Reading = () =>
        {
            h.Hosts.Reading = null;
            Directory.Move(h.HostPath("host1", "in/p"), h.HostPath("host1", "in/away"));
            Directory.Move(h.HostPath("host1", "in/q"), h.HostPath("host1", "in/p"));
            return Task.CompletedTask;
        };
        var swapped = await h.CallAsync(token, "read_file_text", read);
        Assert.True(swapped.Error, swapped.Text);
        Assert.Contains("files.not_released", swapped.Text);
        Assert.DoesNotContain("not for the AI", swapped.Text);
    }

    [Fact]
    public async Task A_text_that_somebody_saves_while_the_new_one_is_written_is_not_replaced()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        h.HostFile("host1", "note.txt", "old");
        var version = await AskedAsync(h, token, "save_text_on_machine", new { place = "host1", path = "/note.txt", text = "new" });
        h.Hosts.Changing = (step, _) => { if (step == "create") { h.Hosts.Changing = null; h.HostFile("host1", "note.txt", "of somebody else"); } };
        var saved = await h.AsAiAsync<SaveTextOnMachine, SaveOnMachineArgs, AiSaved>(token, new SaveOnMachineArgs("host1", "/note.txt", "new", version));
        Assert.Equal("files.changed", saved.Error!.Code);
        Assert.Equal("of somebody else", File.ReadAllText(h.HostPath("host1", "note.txt")));
        Assert.Empty(Parts(h, "host1"));
    }

    [Fact]
    public async Task A_release_of_a_folder_that_is_gone_does_not_hold_for_the_one_that_takes_its_place()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        h.HostFile("host1", "old/x.txt", "x");
        h.HostFile("host1", "new/n.txt", "n");
        h.HostFile("host1", "free/f.txt", "f");
        foreach (var path in new[] { "/old", "/free" })
        {
            await h.ReleaseAsync(h.Admin, "host1", path);
            await h.QuietAsync(h.AdminId, "host1", path);
        }
        Directory.Delete(h.HostPath("host1", "old"), recursive: true);          // outside Files, so its release is still written

        var rename = new { place = "host1", path = "/new", name = "old" };
        Assert.Contains("a release \"without asking\" of an earlier folder is still written", await AskedAsync(h, token, "rename_on_machine", rename, "note"));
        Assert.Contains("from then on it may change this without a question", await AskedAsync(h, token, "move_on_machine", new { place = "host1", paths = new[] { "/new" }, targetDir = "/free" }, "note"));
        Assert.DoesNotContain("without asking", await AskedAsync(h, token, "rename_on_machine", new { place = "host1", path = "/new", name = "other" }, "note"));

        var version = await AskedAsync(h, token, "rename_on_machine", rename);
        Assert.True((await h.AsAiAsync<RenameOnMachine, RenameOnMachineArgs, AiMade>(token, new RenameOnMachineArgs("host1", "/new", "old", version))).Ok);
        Assert.Equal(0L, await h.CountAsync("select count(*) from files_ai_releases where place_id = 'host1' and path = '/old'"));
        Assert.Equal(1L, await h.CountAsync("select count(*) from files_ai_releases where place_id = 'host1' and path = '/free' and no_ask"));
        await h.FreeAsync(h.AdminId, "make_folder");
        Assert.Contains("files.asks_there", (await h.CallAsync(token, "make_folder", new { place = "host1", dir = "/old", name = "sub" })).Text);
    }
}
