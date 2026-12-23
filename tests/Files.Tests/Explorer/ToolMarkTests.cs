using Base.Service;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Explorer;

/// <summary>What the tools say about themselves: which give something to the outside, and which answer with names or content of files (decision 107). Made-up names (SEC-06).</summary>
public sealed class ToolMarkTests
{
    /// <summary>The tools of Files whose answer, or whose preview, holds names or content of files: text somebody else may have written.</summary>
    private static readonly string[] Foreign =
    [
        "read_places", "list_folder", "search_files", "read_entry", "read_file_text", "read_document_text", "read_recent", "read_pins", "list_trash", "list_links", "read_job", "read_files_audit",
        "make_folder", "create_text", "save_text", "save_text_on_machine", "rename", "copy", "move", "set_pin", "restore_trash", "delete", "delete_forever", "create_link", "remove_machine",
        "make_folder_on_machine", "create_text_on_machine", "rename_on_machine", "copy_on_machine", "move_on_machine",
    ];

    /// <summary>The tools whose answer names nothing of a place: numbers, states, settings or nothing at all.</summary>
    private static readonly string[] Nameless = ["read_usage", "read_place_usage", "read_nas_wake", "read_machine_mode", "read_files_settings", "set_settings", "undo_file_change", "cancel_job", "end_link"];

    private static async Task<Dictionary<string, System.Text.Json.JsonElement>> ToolsAsync(ExplorerHost h, string token) =>
        (await h.RpcAsync(token, "tools/list", new { all = true })).GetProperty("result").GetProperty("tools").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!);

    private static bool Says(System.Text.Json.JsonElement tool, string mark) => tool.TryGetProperty("_meta", out var meta) && meta.TryGetProperty(mark, out var on) && on.GetBoolean();

    [Fact]
    public async Task Every_tool_that_answers_with_names_or_content_of_files_says_so()
    {
        await using var h = await ExplorerHost.StartAsync();
        var tools = await ToolsAsync(h, await h.TokenAsync(h.AdminId));
        using var reader = new StreamReader(typeof(FilesHost).Assembly.GetManifestResourceStream("texts/tools.en.txt")!);
        var own = reader.ReadToEnd().Split('\n').Where(l => !l.StartsWith('#') && l.Contains(" = ")).Select(l => l[..l.IndexOf(' ')]).Where(n => !n.Contains('.')).ToList();

        Assert.Equal(own.Order(StringComparer.Ordinal), Foreign.Concat(Nameless).Order(StringComparer.Ordinal));          // a new tool belongs on one of the two lists
        Assert.Equal(Foreign.Order(StringComparer.Ordinal), own.Where(n => Says(tools[n], "foreignText")).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_public_link_goes_outside_and_no_tool_leaves_that_unsaid()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "a.txt", "a");
        var token = await h.TokenAsync(h.AdminId);
        await h.ReleaseAsync(h.Admin, "mine", "/");
        await h.FreeAsAsync(h.AdminId, "free", "create_link");

        var tools = await ToolsAsync(h, token);
        Assert.Equal(["create_link"], tools.Where(t => Says(t.Value, "outside")).Select(t => t.Key).ToArray());
        Assert.True(tools["create_link"].GetProperty("annotations").GetProperty("openWorldHint").GetBoolean());
        var refused = await h.CallAsync(token, "create_link", new { place = "mine", path = "/a.txt", days = 1 });
        Assert.Contains("approval_needed", refused.Text);
        Assert.Contains("a.txt", ToolKit.Json(refused.Text).GetProperty("preview").GetRawText());
        Assert.Empty(ToolMarks.UnsaidOut(h.Kit.App.Services.GetServices<IService>()));
        // a write that says nothing counts as going out for the AI app, which then asks every time (base decision 954): every tool of ours says it
        Assert.Empty(h.Kit.App.Services.GetServices<IService>().Where(s => s.GetType().Assembly == typeof(FilesHost).Assembly && s.GetType().IsDefined(typeof(ToolAttribute), false) && !s.Info.IsRead && s.Info.GoesOut is null).Select(s => s.GetType().Name));
    }
}
