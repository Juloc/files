using Base.Data;
using Base.Service;
using Files.Explorer;
using Files.Tools;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Explorer;

/// <summary>
/// On machines and the NAS the AI asks before every change, unless the release says "without asking" (decision 105): the routine tools are refused there and their asked twins are used. Made-up names (SEC-06).
/// </summary>
public sealed class ToolAskTests
{
    private static async Task<(ExplorerHost Host, string Token)> StartAsync()
    {
        var h = await ExplorerHost.StartAsync();
        foreach (var place in new[] { "host1", "host2" })
        {
            foreach (var file in new[] { "open/a.txt", "open/b.txt", "quiet/q.txt" }) h.HostFile(place, file, file);
            Directory.CreateDirectory(h.HostPath(place, "open/dst"));
            Directory.CreateDirectory(h.HostPath(place, "quiet/dst"));
        }
        h.MineFile(h.AdminId, "box/mine.txt", "mine");
        Directory.CreateDirectory(Path.Combine(h.Mine(h.AdminId), "box", "dst"));
        await h.ReleaseAsync(h.Admin, "mine", "/box");
        foreach (var path in new[] { "/open", "/quiet" }) await h.ReleaseAsync(h.Admin, "host1", path);
        await h.QuietAsync(h.AdminId, "host1", "/quiet");
        await h.FreeAsync(h.AdminId, "make_folder", "create_text", "rename", "copy", "move", "undo_file_change");
        return (h, await h.TokenAsync(h.AdminId));
    }

    /// <summary>Everything on the machine with its content, to see that nothing of it changed.</summary>
    private static string Machine(ExplorerHost h, string place = "host1")
    {
        var root = h.Hosts.Dir(place);
        return string.Join('\n', Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(p => Path.GetRelativePath(root, p) + (File.Exists(p) ? "=" + File.ReadAllText(p) : "/")));
    }

    private static async Task<JsonDone> RunAsync(ExplorerHost h, string token, string tool, object arguments)
    {
        var r = await h.CallAsync(token, tool, arguments);
        Assert.False(r.Error, tool + " " + r.Text);
        var said = ToolKit.Json(r.Text);
        if (!said.TryGetProperty("job", out var id)) return new JsonDone(said);
        var job = h.Kit.App.Services.GetRequiredService<FileJobs>().Get(h.AdminId, id.GetGuid())!;
        for (var i = 0; i < 200 && !job.Final; i++) await Task.Delay(50);
        Assert.Equal("done", job.State);
        return new JsonDone(said);
    }

    private sealed record JsonDone(System.Text.Json.JsonElement Said);

    [Fact]
    public async Task On_a_machine_set_to_read_only_the_AI_changes_nothing_not_even_where_it_need_not_ask()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        h.Hosts.ReadOnly.Add("host1");
        var before = Machine(h);
        var quiet = await h.CallAsync(token, "make_folder", new { place = "host1", folder = "/quiet", name = "new" });
        Assert.True(quiet.Error, quiet.Text);
        var asked = await h.CallAsync(token, "make_folder_on_machine", new { place = "host1", folder = "/open", name = "new" });
        Assert.True(asked.Error, asked.Text);
        Assert.Equal(before, Machine(h));
    }

    [Fact]
    public async Task Every_routine_change_on_a_machine_is_refused_without_the_flag()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        var before = Machine(h);
        var mine = Path.Combine(h.Mine(h.AdminId), "box");

        foreach (var (tool, args) in new (string, object)[]
        {
            ("make_folder", new { place = "host1", dir = "/open", name = "new" }),
            ("create_text", new { place = "host1", dir = "/open", name = "new.txt", text = "x" }),
            ("rename", new { place = "host1", path = "/open/a.txt", name = "c.txt" }),
            ("copy", new { place = "mine", paths = new[] { "/box/mine.txt" }, targetDir = "/open", targetPlace = "host1" }),
            ("copy", new { place = "host1", paths = new[] { "/quiet/q.txt" }, targetDir = "/open/dst" }),
            ("move", new { place = "host1", paths = new[] { "/open/a.txt" }, targetDir = "/quiet/dst" }),
            ("move", new { place = "host1", paths = new[] { "/quiet/q.txt" }, targetDir = "/open/dst" }),
            ("move", new { place = "host1", paths = new[] { "/open/a.txt" }, targetDir = "/box/dst", targetPlace = "mine" }),
        })
        {
            var r = await h.CallAsync(token, tool, args);
            Assert.True(r.Error, tool + " " + r.Text);
            Assert.Contains("files.asks_there", r.Text);
            Assert.Contains(tool + "_on_machine", r.Text);
        }
        Assert.Equal(before, Machine(h));
        Assert.True(File.Exists(Path.Combine(mine, "mine.txt")));

        // copying from a machine into an own place changes nothing there
        await RunAsync(h, token, "copy", new { place = "host1", paths = new[] { "/open/a.txt" }, targetDir = "/box/dst", targetPlace = "mine" });
        Assert.True(File.Exists(Path.Combine(mine, "dst", "a.txt")));
        // an own place needs no flag
        await RunAsync(h, token, "make_folder", new { place = "mine", dir = "/box", name = "here" });
    }

    [Fact]
    public async Task With_the_flag_on_every_changed_end_the_routine_tools_work_there()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;

        await RunAsync(h, token, "make_folder", new { place = "host1", dir = "/quiet", name = "new" });
        await RunAsync(h, token, "create_text", new { place = "host1", dir = "/quiet", name = "new.txt", text = "x" });
        await RunAsync(h, token, "rename", new { place = "host1", path = "/quiet/new.txt", name = "other.txt" });
        await RunAsync(h, token, "copy", new { place = "host1", paths = new[] { "/open/a.txt" }, targetDir = "/quiet/dst" });
        var moved = await RunAsync(h, token, "move", new { place = "host1", paths = new[] { "/quiet/q.txt" }, targetDir = "/quiet/new" });

        Assert.True(File.Exists(h.HostPath("host1", "quiet/new/q.txt")));
        // and are taken back while the flag stands; without it the AI asks for that too
        await h.Kit.Data.ExecAsync("update files_ai_releases set no_ask = false", CancellationToken.None);
        var undo = await h.AsAiAsync<UndoFileChange, Guid, None>(token, moved.Said.GetProperty("id").GetGuid());
        Assert.Equal("files.asks_there", undo.Error!.Code);
        Assert.True(File.Exists(h.HostPath("host1", "quiet/new/q.txt")));
        await h.QuietAsync(h.AdminId, "host1", "/quiet");
        Assert.True((await h.AsAiAsync<UndoFileChange, Guid, None>(token, moved.Said.GetProperty("id").GetGuid())).Ok);
    }

    [Fact]
    public async Task The_asked_twins_show_what_they_would_do_and_run_once_approved()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        await h.FreeAsAsync(h.AdminId, "free", "make_folder_on_machine", "create_text_on_machine", "rename_on_machine", "copy_on_machine", "move_on_machine");
        var before = Machine(h);
        var calls = new (string Tool, object Args, string Named)[]
        {
            ("make_folder_on_machine", new { place = "host1", dir = "/open", name = "new" }, "/open/new"),
            ("create_text_on_machine", new { place = "host1", dir = "/open", name = "new.txt", text = "x" }, "/open/new.txt"),
            ("rename_on_machine", new { place = "host1", path = "/open/a.txt", name = "c.txt" }, "/open/c.txt"),
            ("copy_on_machine", new { place = "mine", paths = new[] { "/box/mine.txt" }, targetDir = "/open", targetPlace = "host1" }, "/open/mine.txt"),
            ("move_on_machine", new { place = "host1", paths = new[] { "/open/b.txt" }, targetDir = "/open/dst" }, "/open/dst/b.txt"),
        };
        foreach (var (tool, args, named) in calls)
        {
            var r = await h.CallAsync(token, tool, args);
            var said = ToolKit.Json(r.Text);
            Assert.Equal("approval_needed", said.GetProperty("error").GetString());
            Assert.Contains(named, said.GetProperty("preview").GetProperty("items")[0].GetProperty("path").GetString());
        }
        Assert.Equal(before, Machine(h));

        // past the gate, as the hub runs them after the person's yes
        Assert.True((await h.AsAiAsync<MakeFolderOnMachine, FolderArgs, AiMade>(token, new FolderArgs("host1", "/open", "new"))).Ok);
        Assert.True((await h.AsAiAsync<CreateTextOnMachine, NewTextArgs, AiMade>(token, new NewTextArgs("host1", "/open", "new.txt", "x"))).Ok);
        // a call without the versions does nothing and names them; with them it runs (decision 110)
        async Task<string[]> NeededAsync<TService, TIn, TOut>(TIn input) where TService : Service<TIn, TOut>
        {
            var state = Machine(h);
            var refused = await h.AsAiAsync<TService, TIn, TOut>(token, input);
            Assert.Equal("files.version_needed", refused.Error!.Code);
            Assert.Equal(state, Machine(h));
            return refused.Error.Fields!["versions"].Split(',');
        }
        var rename = new RenameOnMachineArgs("host1", "/open/a.txt", "c.txt");
        Assert.True((await h.AsAiAsync<RenameOnMachine, RenameOnMachineArgs, AiMade>(token, rename with { Version = (await NeededAsync<RenameOnMachine, RenameOnMachineArgs, AiMade>(rename))[0] })).Ok);
        var copy = new SendArgs("mine", ["/box/mine.txt"], "/open", "host1");
        var move = new SendArgs("host1", ["/open/b.txt"], "/open/dst");
        copy = copy with { Versions = await NeededAsync<CopyOnMachine, SendArgs, AiSent>(copy) };
        move = move with { Versions = await NeededAsync<MoveOnMachine, SendArgs, AiSent>(move) };
        foreach (var sent in new[]
        {
            await h.AsAiAsync<CopyOnMachine, SendArgs, AiSent>(token, copy),
            await h.AsAiAsync<MoveOnMachine, SendArgs, AiSent>(token, move),
        })
        {
            Assert.True(sent.Ok, sent.Error?.Code);
            var job = h.Kit.App.Services.GetRequiredService<FileJobs>().Get(h.AdminId, sent.Value.Job)!;
            for (var i = 0; i < 200 && !job.Final; i++) await Task.Delay(50);
            Assert.Equal("done", job.State);
        }
        foreach (var path in new[] { "open/new", "open/new.txt", "open/c.txt", "open/mine.txt", "open/dst/b.txt" }) Assert.True(File.Exists(h.HostPath("host1", path)) || Directory.Exists(h.HostPath("host1", path)), path);

        // the twins change machines only, and only released ones
        Assert.Equal("files.on_local", (await h.AsAiAsync<MakeFolderOnMachine, FolderArgs, AiMade>(token, new FolderArgs("mine", "/box", "x"))).Error!.Code);
        Assert.Equal("files.on_local", (await h.AsAiAsync<CopyOnMachine, SendArgs, AiSent>(token, new SendArgs("host1", ["/open/c.txt"], "/box/dst", "mine"))).Error!.Code);
        Assert.Equal("files.not_released", (await h.AsAiAsync<MakeFolderOnMachine, FolderArgs, AiMade>(token, new FolderArgs("host2", "/open", "x"))).Error!.Code);
    }

    [Fact]
    public async Task Without_asking_is_switched_only_by_the_person_in_the_browser_on_their_list()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        Task<long> QuietAsync() => h.CountAsync("select count(*) from files_ai_releases where no_ask and path = '/open'");

        // the page offers the button for releases of machines only, with its sentence
        var page = await h.GetAsync("/files/ai", h.Admin);
        var keys = System.Text.RegularExpressions.Regex.Matches(page.Body, "/files/ai\\?k=([0-9a-f]{24})").Select(m => m.Groups[1].Value).Distinct().ToList();          // a table writes a cell twice: its column and a phone's second line
        Assert.Equal(2, keys.Count);          // host1 /open and /quiet; not the release of My files
        Assert.Contains("Without asking", page.Body);
        Assert.Contains("it always asks", page.Body);

        // the row of /open is the one that still asks: its button switches to "without asking"
        var off = System.Text.RegularExpressions.Regex.Match(page.Body, "/files/ai\\?k=([0-9a-f]{24})\"[^>]*>(?:(?!</form>).)*name=\"active\" value=\"1\"", System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.True(off.Success, page.Body);
        var pressed = await h.PostFormAsync("/files/ai?k=" + off.Groups[1].Value, h.Admin, null, ("active", "1"), ("next", "/files/ai"));
        // PostFormAsync reads the form token from the address it posts to
        Assert.True(pressed.Status == System.Net.HttpStatusCode.SeeOther, (int)pressed.Status + " " + pressed.Body);
        Assert.Equal(1L, await QuietAsync());
        Assert.Equal(1L, await h.CountAsync("select count(*) from files_audit where action = 'ai_noask_on' and path = '/open'"));
        await h.PostFormAsync("/files/ai?k=" + off.Groups[1].Value, h.Admin, null, ("active", "0"), ("next", "/files/ai"));
        Assert.Equal(0L, await QuietAsync());

        // no other caller: not a token, not the hub, not a rule, and no tool of it
        foreach (var via in Enum.GetValues<Via>().Where(v => v != Via.Browser))
            Assert.Equal("files.ai_person_only", (await h.AsAiAsync<SetAiNoAsk, AiNoAskInput, None>(token, new AiNoAskInput("host1", "/open", true), via)).Error!.Code);
        var tools = (await h.RpcAsync(token, "tools/list", new { all = true })).GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToList();
        Assert.DoesNotContain("set_ai_no_ask", tools);
        Assert.Equal(0L, await QuietAsync());
        // and none for an own place
        Assert.Equal("files.invalid_request", (await h.AsAiAsync<SetAiNoAsk, AiNoAskInput, None>(token, new AiNoAskInput("mine", "/box", true), Via.Browser)).Error!.Code);
    }
}
