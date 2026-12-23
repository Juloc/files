using System.Net;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Data;

namespace Files.Tests.Explorer;

/// <summary>The reads of Files through the tool door (decision 73, TOOL-01, TOOL-02): the main tools are listed, each person's token sees that person's files only, and a root place is never reached. Made-up names and tokens (SEC-06).</summary>
public sealed class ToolReadTests
{
    private static readonly string[] Plain = ["read_files_audit", "read_files_settings", "read_job", "read_machine_mode", "read_nas_wake", "read_pins", "read_place_usage", "read_usage"];
    private static readonly string[] Main = ["delete", "list_folder", "list_links", "list_trash", "make_folder", "move", "read_document_text", "read_entry", "read_file_text", "read_places", "read_recent", "save_text", "search_files"];

    private static string[] Names(JsonElement list) => list.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public async Task The_list_holds_the_main_tools_and_every_tool_has_its_text()
    {
        await using var h = await ExplorerHost.StartAsync();       // the start itself stops when a tool has no line in tools.en.txt
        var token = await h.TokenAsync(h.AdminId);
        Assert.Equal(Main, Names(await h.RpcAsync(token, "tools/list", new { })));
        var all = (await h.RpcAsync(token, "tools/list", new { all = true })).GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
        Assert.Empty(Main.Concat(Plain).Except(all.Select(t => t.GetProperty("name").GetString()!)));          // the 16 reads of Files (the base may add a tool of its own)
        Assert.All(all, t => Assert.True(t.GetProperty("description").GetString()!.Length > 20, t.GetProperty("name").GetString()));
        Assert.DoesNotContain(all, t => t.GetProperty("name").GetString() is "issue_root_ticket" or "open_share" or "read_share" or "add_machine" or "note_opened" or "wake_nas" or "renew_nas" or "upload_file" or "set_ai_release" or "read_ai_releases");
    }

    [Fact]
    public async Task A_person_reads_their_own_files_and_another_persons_token_never_sees_them()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "notes/a-plan.txt", "plan of person A");
        var a = await h.TokenAsync(h.AdminId);
        var b = await h.TokenAsync(h.MemberId);
        await h.ReleaseAsync(h.Admin, "mine", "/");
        await h.ReleaseAsync(h.Member, "mine", "/");

        var mine = await h.CallAsync(a, "list_folder", new { place = "mine", path = "/notes" });
        Assert.False(mine.Error);
        Assert.Contains("a-plan.txt", mine.Text);
        var text = await h.CallAsync(a, "read_file_text", new { place = "mine", path = "/notes/a-plan.txt" });
        Assert.False(text.Error);
        Assert.Contains("plan of person A", text.Text);
        Assert.Contains("a-plan.txt", (await h.CallAsync(a, "search_files", new { place = "mine", path = "/", query = "plan" })).Text);

        // B asks for the same paths in "mine": B's own folder, which has nothing there
        var folder = await h.CallAsync(b, "list_folder", new { place = "mine", path = "/notes" });
        Assert.True(folder.Error);
        Assert.DoesNotContain("a-plan", folder.Text);
        Assert.Contains("not_found", folder.Text);
        var root = await h.CallAsync(b, "list_folder", new { place = "mine", path = "/" });
        Assert.DoesNotContain("notes", root.Text);
        var search = await h.CallAsync(b, "search_files", new { place = "mine", path = "/", query = "plan" });
        Assert.DoesNotContain("a-plan", search.Text);
        var read = await h.CallAsync(b, "read_file_text", new { place = "mine", path = "/notes/a-plan.txt" });
        Assert.True(read.Error);
        Assert.Contains("not_found", read.Text);
        Assert.DoesNotContain("person A", read.Text);
        var entry = await h.CallAsync(b, "read_entry", new { place = "mine", path = "/notes/a-plan.txt" });
        Assert.True(entry.Error);
        Assert.Contains("not_found", entry.Text);
    }

    [Fact]
    public async Task A_root_place_through_the_door_answers_root_never_ai_and_the_browser_still_reads_it()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("rootbox", "root-only.txt", "only root may read this");
        var token = await h.TokenAsync(h.AdminId);
        await h.ReleaseAsync(h.Admin, "host1", "/");
        await h.ReleaseAsync(h.Admin, "locked", "/");
        Assert.Contains("root_never_ai", (await h.ScriptAsync("/api/files/ai", h.Admin, new { place = "rootbox", path = "/", released = true })).Body);

        var list = await h.CallAsync(token, "list_folder", new { place = "rootbox", path = "/" });
        Assert.True(list.Error);
        Assert.Contains("root_never_ai", list.Text);
        Assert.Contains("Reading as root is only for the person in the browser.", list.Text);
        Assert.DoesNotContain("root-only", list.Text);
        var read = await h.CallAsync(token, "read_file_text", new { place = "rootbox", path = "/root-only.txt" });
        Assert.True(read.Error);
        Assert.Contains("root_never_ai", read.Text);
        Assert.DoesNotContain("only root may read", read.Text);
        Assert.Contains("root_never_ai", (await h.CallAsync(token, "read_entry", new { place = "rootbox", path = "/root-only.txt" })).Text);
        Assert.Contains("root_never_ai", (await h.CallAsync(token, "read_place_usage", new { value = "rootbox" })).Text);

        // a machine that is no root place is read as the person; a logon typed by a model is refused
        h.HostFile("host1", "plain.txt", "plain machine");
        Assert.Contains("plain.txt", (await h.CallAsync(token, "list_folder", new { place = "host1", path = "/" })).Text);
        var typed = await h.CallAsync(token, "list_folder", new { place = "locked", path = "/", login = "someone", password = FakeHostFiles.Password });
        Assert.True(typed.Error);
        Assert.Contains("invalid_request", typed.Text);

        // the person in the browser lists the root place as before (the door of the script, same service)
        var browser = await h.GetAsync("/api/files/list?" + ExplorerHost.Q("rootbox", "/"), h.Admin);
        Assert.Equal(HttpStatusCode.OK, browser.Status);
        Assert.Contains("root-only.txt", browser.Body);
    }
}
