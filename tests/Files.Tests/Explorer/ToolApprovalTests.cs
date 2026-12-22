using Files.Explorer;
using Files.Links;
using Files.Trash;
using Base.Data;
using Files.Tools;

namespace Files.Tests.Explorer;

/// <summary>
/// An approval holds for the file, not for the name (decision 96): the preview names a version per entry, the call gives it back, and a step runs only while the entry is still that one. Made-up names (SEC-06).
/// </summary>
public sealed class ToolApprovalTests
{
    /// <summary>The version the preview of a refused call names for its entry <paramref name="n"/>.</summary>
    private static async Task<string> AskedAsync(ExplorerHost h, string token, string tool, object arguments, int n = 0)
    {
        var r = await h.CallAsync(token, tool, arguments);
        var said = ToolKit.Json(r.Text);
        Assert.Equal("approval_needed", said.GetProperty("error").GetString());
        return said.GetProperty("preview").GetProperty("items")[n].GetProperty("version").GetString()!;
    }

    private static Task<Base.Core.Result<DeleteStarted>> DeleteAsync(ExplorerHost h, string token, string place, string path, params string[]? versions) =>
        h.AsAiAsync<Delete, DeleteArgs, DeleteStarted>(token, new DeleteArgs(place, [path], true, versions is { Length: 0 } ? null : versions));

    private static async Task<(ExplorerHost Host, string Token)> StartAsync()
    {
        var h = await ExplorerHost.StartAsync();
        var token = await h.TokenAsync(h.AdminId);
        await h.ReleaseAsync(h.Admin, "mine", "/");
        await h.ReleaseAsync(h.Admin, "host1", "/");
        await h.WriteOnAsync();
        return (h, token);
    }

    [Fact]
    public async Task A_delete_is_done_only_while_the_entry_is_the_one_the_person_saw()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        var mine = h.Mine(h.AdminId);
        h.MineFile(h.AdminId, "holiday.txt", "sea");
        h.MineFile(h.AdminId, "contract.txt", "do not lose this contract");
        h.MineFile(h.AdminId, "box/a.txt", "a");

        // without a version nothing is deleted and the current one is named
        var bare = await DeleteAsync(h, token, "mine", "/holiday.txt");
        Assert.Equal("files.version_needed", bare.Error!.Code);
        var file = await AskedAsync(h, token, "delete", new { place = "mine", paths = new[] { "/holiday.txt" } });
        Assert.Equal(file, bare.Error.Fields!["versions"]);
        var folder = await AskedAsync(h, token, "delete", new { place = "mine", paths = new[] { "/box" }, recursive = true });

        // another file renamed into the name, and a folder that got an entry (a hidden one too) while the question was open
        File.Move(Path.Combine(mine, "contract.txt"), Path.Combine(mine, "holiday.txt"), overwrite: true);
        Assert.Equal("files.changed", (await DeleteAsync(h, token, "mine", "/holiday.txt", file)).Error!.Code);
        h.MineFile(h.AdminId, "box/.hidden", "new");
        Assert.Equal("files.changed", (await DeleteAsync(h, token, "mine", "/box", folder)).Error!.Code);
        Assert.Equal("do not lose this contract", File.ReadAllText(Path.Combine(mine, "holiday.txt")));
        Assert.True(File.Exists(Path.Combine(mine, "box", "a.txt")));

        // asked again, the person sees what is there now and it goes
        var now = await AskedAsync(h, token, "delete", new { place = "mine", paths = new[] { "/box" }, recursive = true });
        var done = await DeleteAsync(h, token, "mine", "/box", now);
        Assert.True(done.Ok, done.Error?.Code);
        Assert.False(Directory.Exists(Path.Combine(mine, "box")));
    }

    [Fact]
    public async Task A_delete_on_a_machine_compares_again_right_before_the_entry_goes()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        h.HostFile("host1", "old.txt", "old");
        var version = await AskedAsync(h, token, "delete", new { place = "host1", paths = new[] { "/old.txt" } });

        // the file is swapped after the tool looked and before the job takes it
        var opened = 0;
        h.Hosts.Opening = () => { if (++opened == 2) File.WriteAllText(h.HostPath("host1", "old.txt"), "another file, a longer one"); };
        var started = await DeleteAsync(h, token, "host1", "/old.txt", version);
        Assert.True(started.Ok, started.Error?.Code);
        for (var i = 0; i < 100 && (await h.CallAsync(token, "read_job", new { id = started.Value.Job })).Text.Contains("\"running\""); i++) await Task.Delay(50);
        Assert.Contains("\"changed\"", (await h.CallAsync(token, "read_job", new { id = started.Value.Job })).Text);
        Assert.Equal("another file, a longer one", File.ReadAllText(h.HostPath("host1", "old.txt")));
    }

    [Fact]
    public async Task A_link_a_purge_and_a_text_on_a_machine_hold_for_what_was_shown()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        var mine = h.Mine(h.AdminId);
        h.MineFile(h.AdminId, "holiday.txt", "sea");
        h.MineFile(h.AdminId, "contract.txt", "the contract");

        var link = new LinkArgs("mine", "/holiday.txt", 1);
        Assert.Equal("files.version_needed", (await h.AsAiAsync<Files.Tools.CreateLink, LinkArgs, NewLink>(token, link)).Error!.Code);
        var shown = await AskedAsync(h, token, "create_link", new { place = "mine", path = "/holiday.txt", days = 1 });
        File.Move(Path.Combine(mine, "contract.txt"), Path.Combine(mine, "holiday.txt"), overwrite: true);
        Assert.Equal("files.changed", (await h.AsAiAsync<Files.Tools.CreateLink, LinkArgs, NewLink>(token, link with { Version = shown })).Error!.Code);
        Assert.Equal(0L, await h.CountAsync("select count(*) from files_links"));

        foreach (var name in new[] { "one.txt", "two.txt" })
        {
            h.MineFile(h.AdminId, name, name);
            Assert.True((await h.ScriptAsync("/api/files/delete", h.Admin, new { place = "mine", paths = new[] { "/" + name }, recursive = false })).Status == System.Net.HttpStatusCode.OK);
        }
        var one = await h.Kit.Data.ScalarAsync<Guid>("select id from files_trash where name = 'one.txt'", CancellationToken.None);
        var two = await h.Kit.Data.ScalarAsync<Guid>("select id from files_trash where name = 'two.txt'", CancellationToken.None);
        var version = await AskedAsync(h, token, "delete_forever", new { ids = new[] { one } });
        Assert.Equal("files.version_needed", (await h.AsAiAsync<Files.Tools.DeleteForever, PurgeArgs, AiPurged>(token, new PurgeArgs([one]))).Error!.Code);
        Assert.Equal("files.changed", (await h.AsAiAsync<Files.Tools.DeleteForever, PurgeArgs, AiPurged>(token, new PurgeArgs([two], [version]))).Error!.Code);
        Assert.Equal(2L, await h.CountAsync("select count(*) from files_trash"));
        Assert.True((await h.AsAiAsync<Files.Tools.DeleteForever, PurgeArgs, AiPurged>(token, new PurgeArgs([one], [version]))).Ok);

        h.HostFile("host1", "note.txt", "the text");
        var note = new SaveOnMachineArgs("host1", "/note.txt", "new text");
        var asked = await h.AsAiAsync<SaveTextOnMachine, SaveOnMachineArgs, AiSaved>(token, note);
        Assert.Equal("files.version_needed", asked.Error!.Code);
        var text = await AskedAsync(h, token, "save_text_on_machine", new { place = "host1", path = "/note.txt", text = "new text" });
        Assert.Equal(text, asked.Error.Fields!["versions"]);
        File.WriteAllText(h.HostPath("host1", "note.txt"), "somebody wrote");
        Assert.Equal("files.changed", (await h.AsAiAsync<SaveTextOnMachine, SaveOnMachineArgs, AiSaved>(token, note with { Version = text })).Error!.Code);
        Assert.Equal("somebody wrote", File.ReadAllText(h.HostPath("host1", "note.txt")));
    }

    [Fact]
    public async Task A_change_of_settings_always_asks_with_the_former_and_the_new_value()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        await h.FreeAsAsync(h.AdminId, "free", "set_settings");

        var r = await h.CallAsync(token, "set_settings", new { write = false, maxMb = 100 });

        var said = ToolKit.Json(r.Text);
        Assert.Equal("approval_needed", said.GetProperty("error").GetString());
        var items = said.GetProperty("preview").GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString() + ": " + i.GetProperty("path").GetString()).ToList();
        Assert.Contains("Changing files on machines and the NAS: on -> off", items);
        Assert.Contains("Largest file and operation: the default (2048 MB) -> 100 MB", items);
        Assert.Equal(1L, await h.CountAsync("select count(*) from instance_settings where key = 'files.write' and value = 'true'::jsonb"));
        Assert.Equal(0L, await h.CountAsync("select count(*) from instance_settings where key = 'files.max_mb'"));
    }
}
