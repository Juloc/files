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
        await h.WriteOnAsync();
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
        Assert.True((await h.AsAiAsync<RenameOnMachine, RenameArgs, AiMade>(token, new RenameArgs("host1", "/open/a.txt", "c.txt"))).Ok);
        foreach (var sent in new[]
        {
            await h.AsAiAsync<CopyOnMachine, CopyArgs, AiSent>(token, new CopyArgs("mine", ["/box/mine.txt"], "/open", "host1")),
            await h.AsAiAsync<MoveOnMachine, CopyArgs, AiSent>(token, new CopyArgs("host1", ["/open/b.txt"], "/open/dst")),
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
        Assert.Equal("files.on_local", (await h.AsAiAsync<CopyOnMachine, CopyArgs, AiSent>(token, new CopyArgs("host1", ["/open/c.txt"], "/box/dst", "mine"))).Error!.Code);
        Assert.Equal("files.not_released", (await h.AsAiAsync<MakeFolderOnMachine, FolderArgs, AiMade>(token, new FolderArgs("host2", "/open", "x"))).Error!.Code);
    }
}
