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
    private static readonly string[] Main = ["list_folder", "list_links", "list_trash", "read_entry", "read_file_text", "read_places", "read_recent", "search_files"];

    private static async Task<string> TokenAsync(ExplorerHost h, Guid person)
    {
        var token = AccessTokenStore.NewToken();
        await h.Kit.Data.ExecAsync("insert into access_tokens (id, user_id, name, hash, read_only, created_at, created_by, expires_at) values ($1, $2, 'test token', $3, false, now(), $2, now() + interval '1 day')",
            CancellationToken.None, Guid.NewGuid(), person, AccessTokenStore.Hash(token));
        return token;
    }

    private static async Task<JsonElement> RpcAsync(ExplorerHost h, string token, string method, object? parameters)
    {
        var body = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = parameters });
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/mcp/v1") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add("Authorization", "Bearer " + token);
        var r = await h.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, r.Status);
        return JsonDocument.Parse(r.Body).RootElement.Clone();
    }

    /// <summary>What a tool answered: whether it failed and its text.</summary>
    private static async Task<(bool Error, string Text)> CallAsync(ExplorerHost h, string token, string tool, object arguments)
    {
        var result = (await RpcAsync(h, token, "tools/call", new { name = tool, arguments })).GetProperty("result");
        return (result.GetProperty("isError").GetBoolean(), result.GetProperty("content")[0].GetProperty("text").GetString()!);
    }

    private static string[] Names(JsonElement list) => list.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public async Task The_list_holds_the_eight_main_tools_and_every_read_has_its_text()
    {
        await using var h = await ExplorerHost.StartAsync();       // the start itself stops when a tool has no line in tools.en.txt
        var token = await TokenAsync(h, h.AdminId);
        Assert.Equal(Main, Names(await RpcAsync(h, token, "tools/list", new { })));
        var all = (await RpcAsync(h, token, "tools/list", new { all = true })).GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
        Assert.Empty(Main.Concat(Plain).Except(all.Select(t => t.GetProperty("name").GetString()!)));          // the 16 reads of Files (the base may add a tool of its own)
        Assert.All(all, t => Assert.True(t.GetProperty("description").GetString()!.Length > 20, t.GetProperty("name").GetString()));
        Assert.DoesNotContain(all, t => t.GetProperty("name").GetString()!.StartsWith("delete_", StringComparison.Ordinal) || t.GetProperty("name").GetString() is "issue_root_ticket" or "create_link");
    }

    [Fact]
    public async Task A_person_reads_their_own_files_and_another_persons_token_never_sees_them()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "notes/a-plan.txt", "plan of person A");
        var a = await TokenAsync(h, h.AdminId);
        var b = await TokenAsync(h, h.MemberId);

        var mine = await CallAsync(h, a, "list_folder", new { place = "mine", path = "/notes" });
        Assert.False(mine.Error);
        Assert.Contains("a-plan.txt", mine.Text);
        var text = await CallAsync(h, a, "read_file_text", new { place = "mine", path = "/notes/a-plan.txt" });
        Assert.False(text.Error);
        Assert.Contains("plan of person A", text.Text);
        Assert.Contains("a-plan.txt", (await CallAsync(h, a, "search_files", new { place = "mine", path = "/", query = "plan" })).Text);

        // B asks for the same paths in "mine": B's own folder, which has nothing there
        var folder = await CallAsync(h, b, "list_folder", new { place = "mine", path = "/notes" });
        Assert.True(folder.Error);
        Assert.DoesNotContain("a-plan", folder.Text);
        Assert.Contains("not_found", folder.Text);
        var root = await CallAsync(h, b, "list_folder", new { place = "mine", path = "/" });
        Assert.DoesNotContain("notes", root.Text);
        var search = await CallAsync(h, b, "search_files", new { place = "mine", path = "/", query = "plan" });
        Assert.DoesNotContain("a-plan", search.Text);
        var read = await CallAsync(h, b, "read_file_text", new { place = "mine", path = "/notes/a-plan.txt" });
        Assert.True(read.Error);
        Assert.Contains("not_found", read.Text);
        Assert.DoesNotContain("person A", read.Text);
        var entry = await CallAsync(h, b, "read_entry", new { place = "mine", path = "/notes/a-plan.txt" });
        Assert.True(entry.Error);
        Assert.Contains("not_found", entry.Text);
    }

    [Fact]
    public async Task A_root_place_through_the_door_answers_root_never_ai_and_the_browser_still_reads_it()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("rootbox", "root-only.txt", "only root may read this");
        var token = await TokenAsync(h, h.AdminId);

        var list = await CallAsync(h, token, "list_folder", new { place = "rootbox", path = "/" });
        Assert.True(list.Error);
        Assert.Contains("root_never_ai", list.Text);
        Assert.Contains("Reading as root is only for the person in the browser.", list.Text);
        Assert.DoesNotContain("root-only", list.Text);
        var read = await CallAsync(h, token, "read_file_text", new { place = "rootbox", path = "/root-only.txt" });
        Assert.True(read.Error);
        Assert.Contains("root_never_ai", read.Text);
        Assert.DoesNotContain("only root may read", read.Text);
        Assert.Contains("root_never_ai", (await CallAsync(h, token, "read_entry", new { place = "rootbox", path = "/root-only.txt" })).Text);
        Assert.Contains("root_never_ai", (await CallAsync(h, token, "read_place_usage", new { value = "rootbox" })).Text);

        // a machine that is no root place is read as the person; a logon typed by a model is refused
        h.HostFile("host1", "plain.txt", "plain machine");
        Assert.Contains("plain.txt", (await CallAsync(h, token, "list_folder", new { place = "host1", path = "/" })).Text);
        var typed = await CallAsync(h, token, "list_folder", new { place = "locked", path = "/", login = "someone", password = FakeHostFiles.Password });
        Assert.True(typed.Error);
        Assert.Contains("invalid_request", typed.Text);

        // the person in the browser lists the root place as before (the door of the script, same service)
        var browser = await h.GetAsync("/api/files/list?" + ExplorerHost.Q("rootbox", "/"), h.Admin);
        Assert.Equal(HttpStatusCode.OK, browser.Status);
        Assert.Contains("root-only.txt", browser.Body);
    }
}
