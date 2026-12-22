using Base.Data;
using Base.Service;
using Files.Explorer;
using Files.Tools;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Explorer;

/// <summary>An undo takes back only what is still as the AI left it, a folder with its whole tree (decision 98). Made-up names (SEC-06).</summary>
public sealed class ToolUndoTests
{
    private static async Task<Guid> ChangedAsync(ExplorerHost h, string token, string tool, object arguments)
    {
        var r = await h.CallAsync(token, tool, arguments);
        Assert.False(r.Error, tool + " " + r.Text);
        var said = ToolKit.Json(r.Text);
        if (said.TryGetProperty("job", out var id))
        {
            var job = h.Kit.App.Services.GetRequiredService<FileJobs>().Get(h.AdminId, id.GetGuid())!;
            for (var i = 0; i < 200 && !job.Final; i++) await Task.Delay(50);
            Assert.Equal("done", job.State);
        }
        return said.GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task A_folder_with_other_content_is_not_taken_back()
    {
        await using var h = await ExplorerHost.StartAsync();
        var mine = h.Mine(h.AdminId);
        foreach (var file in new[] { "a/one.txt", "b/two.txt", "c/three.txt", "binned/four.txt" }) h.MineFile(h.AdminId, file, file);
        Directory.CreateDirectory(Path.Combine(mine, "target"));
        Assert.True((await h.ScriptAsync("/api/files/delete", h.Admin, new { place = "mine", paths = new[] { "/binned" }, recursive = true })).Status == System.Net.HttpStatusCode.OK);
        var binned = await h.Kit.Data.ScalarAsync<Guid>("select id from files_trash", CancellationToken.None);
        var token = await h.TokenAsync(h.AdminId);
        await h.ReleaseAsync(h.Admin, "mine", "/");
        await h.FreeAsync(h.AdminId, "make_folder", "rename", "copy", "move", "restore_trash", "undo_file_change");

        var changes = new (string Name, Guid Id, string Folder)[]
        {
            ("copy", await ChangedAsync(h, token, "copy", new { place = "mine", paths = new[] { "/a" }, targetDir = "/target" }), "target/a"),
            ("move", await ChangedAsync(h, token, "move", new { place = "mine", paths = new[] { "/b" }, targetDir = "/target" }), "target/b"),
            ("rename", await ChangedAsync(h, token, "rename", new { place = "mine", path = "/c", name = "d" }), "d"),
            ("restore", await ChangedAsync(h, token, "restore_trash", new { ids = new[] { binned } }), "binned"),
            ("make_folder", await ChangedAsync(h, token, "make_folder", new { place = "mine", dir = "/", name = "made" }), "made"),
        };
        // somebody puts something into each of them; a hidden file is content too
        foreach (var (name, _, folder) in changes) File.WriteAllText(Path.Combine(mine, folder, name == "make_folder" ? ".hidden" : "new.txt"), "the person's own");

        foreach (var (name, id, folder) in changes)
        {
            var undo = await h.AsAiAsync<UndoFileChange, Guid, None>(token, id);
            Assert.False(undo.Ok, name);
            Assert.Equal("files.changed", undo.Error!.Code);
            Assert.True(Directory.Exists(Path.Combine(mine, folder)), name);
        }

        // taken out again, every one of them goes back
        foreach (var (name, id, folder) in changes)
        {
            File.Delete(Path.Combine(mine, folder, name == "make_folder" ? ".hidden" : "new.txt"));
            var undo = await h.AsAiAsync<UndoFileChange, Guid, None>(token, id);
            Assert.True(undo.Ok, name + " " + undo.Error?.Code);
        }
    }
}
