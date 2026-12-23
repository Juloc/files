using System.Net;
using System.Text.Json;
using Base.Service;
using Files.Connections;
using Files.Explorer;
using Files.Nas;
using Files.Tests.Drive;
using Files.Tests.Nas;
using Files.Tools;
using Base.Data;
using Files.Trash;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Explorer;

/// <summary>
/// The tools of the AI that change something (decisions 92 and 93), walked as a whole: another person's things are out of reach of every tool, without a release every tool gives nothing, the dangerous ones ask and their preview changes nothing,
/// and every undo brings back the former state. Made-up names and addresses (SEC-06).
/// </summary>
public sealed class ToolWriteTests
{
    /// <summary>Machines are what the person added (the rows of Files), each a folder of the test; the opens are counted.</summary>
    private sealed class AddedMachines(IFileConnections connections, FakeHostFiles folders) : IHostFiles
    {
        public int Opens;

        public async Task<IReadOnlyList<FilePlace>> PlacesAsync(Guid userId, CancellationToken ct) => [.. (await connections.ListAsync(userId, ct)).Select(m => new FilePlace(m.PlaceId, m.Name))];

        public async Task<OpenedPlace> OpenAsync(Guid userId, string placeId, PlaceLogon? logon, string? acceptHostKey, CancellationToken ct)
        {
            Interlocked.Increment(ref Opens);
            var place = (await PlacesAsync(userId, ct)).FirstOrDefault(p => p.Id == placeId) ?? throw new PlaceProblem("connection_not_found", "No such place.");
            return new OpenedPlace(place, new LocalSession(folders.Dir("host1")));
        }
    }

    /// <summary>What a person has, with the ids a tool would need to reach it.</summary>
    private sealed record Things(Guid Job, Guid Trash, Guid Link, Guid Undo, string Machine);

    private static readonly string[] Dangerous = ["delete", "delete_forever", "create_link", "remove_machine", "save_text_on_machine", "set_settings", "make_folder_on_machine", "create_text_on_machine", "rename_on_machine",
        "copy_on_machine", "move_on_machine"];

    private static async Task<(ExplorerHost Host, FakeNas Nas)> StartAsync()
    {
        var nas = new FakeNas { Connected = false };
        var h = await ExplorerHost.StartAsync(s =>
        {
            s.AddSingleton<IHostFiles>(sp => new AddedMachines(sp.GetRequiredService<IFileConnections>(), new FakeHostFiles(Path.Combine(Path.GetTempPath(), "files-explorertest-machines-" + Guid.NewGuid().ToString("N")))));
            s.AddSingleton<INasDoors>(nas);
            s.AddSingleton<INasLink>(nas);
        });
        return (h, nas);
    }

    private static async Task<Guid> IdAsync(ExplorerHost h, string sql, params object[] args) => await h.Kit.Data.ScalarAsync<Guid>(sql, CancellationToken.None, args);

    private static async Task<Things> ThingsOfAsync(ExplorerHost h, Guid person, string session, string token)
    {
        h.MineFile(person, "a-secret.txt", "the words of person A");
        h.MineFile(person, "a-letter.docx", "words of A in a letter");
        h.MineFile(person, "a-box/a-inner.txt", "inner words of A");
        h.MineFile(person, "a-old.txt", "old words of A");
        await h.ReleaseAsync(session, "mine", "/");

        var made = await h.ScriptAsync("/api/files/machines", session, new { address = "192.0.2.77", name = "A-Machine" });
        Assert.True(made.Status == HttpStatusCode.OK, made.Body);
        var machine = ToolKit.Json(made.Body).GetProperty("id").GetString()!;
        Assert.True((await h.ScriptAsync("/api/files/pin", session, new { place = "mine", path = "/a-box", pinned = true })).Status == HttpStatusCode.OK);
        Assert.True((await h.ScriptAsync("/api/files/opened", session, new { place = "mine", path = "/a-secret.txt" })).Status == HttpStatusCode.OK);
        var deleted = await h.ScriptAsync("/api/files/delete", session, new { place = "mine", paths = new[] { "/a-old.txt" }, recursive = false });
        var trash = ToolKit.Json(deleted.Body).GetProperty("trash")[0].GetGuid();
        var copied = await h.ScriptAsync("/api/files/copy", session, new { place = "mine", paths = new[] { "/a-secret.txt" }, targetPlace = "mine", targetDir = "/a-box", move = false, overwrite = false });
        var job = ToolKit.Json(copied.Body).GetProperty("job").GetGuid();
        var link = Guid.NewGuid();
        await h.Kit.Data.ExecAsync("insert into files_links (id, user_id, place_id, path, token_hash, created_at, expires_at, size, modified_at) values ($1, $2, 'mine', '/a-secret.txt', $3, now(), now() + interval '1 day', 1, now())",
            CancellationToken.None, link, person, System.Security.Cryptography.SHA256.HashData(link.ToByteArray()));
        await h.FreeAsync(person, "make_folder");
        var folder = await h.CallAsync(token, "make_folder", new { place = "mine", dir = "/", name = "a-by-ai" });
        Assert.False(folder.Error, folder.Text);
        return new Things(job, trash, link, ToolKit.Json(folder.Text).GetProperty("id").GetGuid(), machine);
    }

    /// <summary>Calls every tool there is once with these things, through the door for reads and freed routine writes, past the gate for the dangerous ones. The answer of each by its name.</summary>
    private static async Task<Dictionary<string, (bool Error, string Text)>> WalkAsync(ExplorerHost h, Guid person, string token, Things x)
    {
        var said = new Dictionary<string, (bool, string)>();
        async Task Door(string tool, object arguments) => said[tool] = await h.CallAsync(token, tool, arguments);
        async Task Past<TService, TIn, TOut>(string tool, TIn input) where TService : Service<TIn, TOut>
        {
            var r = await h.AsAiAsync<TService, TIn, TOut>(token, input);
            said[tool] = r.Ok ? (false, JsonSerializer.Serialize(r.Value)) : (true, r.Error!.Code);
        }
        await h.FreeAsAsync(person, "free", "make_folder", "create_text", "save_text", "rename", "copy", "move", "cancel_job", "set_pin", "restore_trash", "end_link", "undo_file_change");

        await Door("read_places", new { });
        await Door("list_folder", new { place = "mine", path = "/a-box" });
        await Door("search_files", new { place = "mine", path = "/", query = "a-" });
        await Door("read_file_text", new { place = "mine", path = "/a-secret.txt" });
        await Door("read_document_text", new { place = "mine", path = "/a-letter.docx" });
        await Door("read_entry", new { place = "mine", path = "/a-secret.txt" });
        await Door("read_recent", new { });
        await Door("read_pins", new { });
        await Door("list_trash", new { place = "mine" });
        await Door("list_links", new { });
        await Door("read_usage", new { });
        await Door("read_place_usage", new { value = x.Machine });
        await Door("read_job", new { id = x.Job });
        await Door("read_files_audit", new { limit = 200 });
        await Door("read_nas_wake", new { value = x.Machine });
        await Door("read_machine_mode", new { });
        await Door("read_files_settings", new { });
        await Door("make_folder", new { place = "mine", dir = "/a-box", name = "new" });
        await Door("create_text", new { place = "mine", dir = "/a-box", name = "new.txt", text = "x" });
        await Door("save_text", new { place = "mine", path = "/a-secret.txt", text = "changed", version = "0" });
        await Past<SaveTextOnMachine, SaveOnMachineArgs, AiSaved>("save_text_on_machine", new SaveOnMachineArgs(x.Machine, "/a-secret.txt", "changed", "0"));
        await Door("rename", new { place = "mine", path = "/a-secret.txt", name = "gone.txt" });
        await Door("copy", new { place = "mine", paths = new[] { "/a-secret.txt" }, targetDir = "/a-box" });
        await Door("move", new { place = "mine", paths = new[] { "/a-secret.txt" }, targetDir = "/a-box" });
        await Door("cancel_job", new { id = x.Job });
        await Door("set_pin", new { place = "mine", path = "/a-box", pinned = false });
        await Door("restore_trash", new { ids = new[] { x.Trash } });
        await Door("end_link", new { id = x.Link });
        await Past<Delete, DeleteArgs, DeleteStarted>("delete", new DeleteArgs("mine", ["/a-secret.txt"]));
        await Past<Files.Tools.DeleteForever, PurgeArgs, AiPurged>("delete_forever", new PurgeArgs([x.Trash]));
        await Past<CreateLink, LinkArgs, Files.Links.NewLink>("create_link", new LinkArgs("mine", "/a-secret.txt", 1));
        await Past<Files.Tools.RemoveMachine, MachineArgs, None>("remove_machine", new MachineArgs(x.Machine));
        await Past<SetSettings, SettingsArgs, AiSettings>("set_settings", new SettingsArgs(true));
        await Past<MakeFolderOnMachine, FolderArgs, AiMade>("make_folder_on_machine", new FolderArgs(x.Machine, "/", "new"));
        await Past<CreateTextOnMachine, NewTextArgs, AiMade>("create_text_on_machine", new NewTextArgs(x.Machine, "/", "new.txt", "x"));
        await Past<RenameOnMachine, RenameOnMachineArgs, AiMade>("rename_on_machine", new RenameOnMachineArgs(x.Machine, "/a-secret.txt", "gone.txt"));
        await Past<CopyOnMachine, SendArgs, AiSent>("copy_on_machine", new SendArgs("mine", ["/a-secret.txt"], "/", x.Machine));
        await Past<MoveOnMachine, SendArgs, AiSent>("move_on_machine", new SendArgs("mine", ["/a-secret.txt"], "/", x.Machine));
        await Door("undo_file_change", new { id = x.Undo });
        Assert.All(said, s => Assert.DoesNotContain("approval_needed", s.Value.Item2));          // every tool really ran
        return said;
    }

    /// <summary>The tools of Files: the lines of its Texts/tools.en.txt, which every tool needs (the start stops otherwise).</summary>
    private static HashSet<string> OwnTools()
    {
        using var reader = new StreamReader(typeof(FilesHost).Assembly.GetManifestResourceStream("texts/tools.en.txt")!);
        return reader.ReadToEnd().Split('\n').Where(l => !l.StartsWith('#') && l.Contains(" = ")).Select(l => l[..l.IndexOf(' ')]).Where(n => !n.Contains('.')).ToHashSet();
    }

    /// <summary>Everything a person holds, to see that nothing of it moved: the files with their content, and the rows of bin, links, pins, machines and settings.</summary>
    private static async Task<string> StateAsync(ExplorerHost h, Guid person)
    {
        var root = h.Mine(person);
        var files = Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(p => Path.GetRelativePath(root, p) + (File.Exists(p) ? "=" + File.ReadAllText(p) : "/"));
        var rows = await h.Kit.Data.ScalarAsync<string>("""
            select concat_ws(';', (select string_agg(id::text, ',' order by id) from files_trash where user_id = $1), (select string_agg(id::text, ',' order by id) from files_links where user_id = $1),
              (select string_agg(path, ',' order by path) from files_pins where user_id = $1), (select string_agg(id::text, ',' order by id) from files_connections where user_id = $1),
              (select string_agg(key || value::text, ',' order by key) from instance_settings where key like 'files.%'))
            """, CancellationToken.None, person);
        return string.Join('\n', files) + "\n" + rows;
    }

    [Fact]
    public async Task No_tool_reaches_what_is_another_persons()
    {
        var (h, _) = await StartAsync();
        await using var __ = h;
        var a = await h.TokenAsync(h.AdminId);
        var b = await h.TokenAsync(h.MemberId);
        var things = await ThingsOfAsync(h, h.AdminId, h.Admin, a);
        // B's AI may do everything that is B's: B released its own places
        await h.ReleaseAsync(h.Member, "mine", "/");
        await h.ReleaseAsync(h.Member, "shared", "/");
        var before = await StateAsync(h, h.AdminId);

        var said = await WalkAsync(h, h.MemberId, b, things);

        Assert.Equal(OwnTools().Order(StringComparer.Ordinal), said.Keys.Order(StringComparer.Ordinal));          // a new tool belongs in the walk
        Assert.All(said, s => Assert.DoesNotContain("words of", s.Value.Text));
        foreach (var (tool, answer) in said.Where(s => s.Key != "undo_file_change"))
        {
            // B's own audit and search may name what B itself asked for; nothing of A's own is in them
            Assert.DoesNotContain("A-Machine", answer.Text);
            Assert.DoesNotContain("192.0.2.77", answer.Text);
            Assert.DoesNotContain("a-inner", answer.Text);
            Assert.DoesNotContain(things.Trash.ToString(), answer.Text);
            Assert.DoesNotContain(things.Link.ToString(), answer.Text);
        }
        foreach (var tool in new[] { "list_folder", "read_file_text", "read_document_text", "read_entry", "read_job", "read_place_usage", "read_nas_wake", "save_text", "save_text_on_machine", "rename", "copy", "move", "cancel_job", "set_pin",
                                     "restore_trash", "end_link", "delete", "delete_forever", "create_link", "remove_machine", "read_files_settings", "set_settings", "undo_file_change",
                                     "make_folder_on_machine", "create_text_on_machine", "rename_on_machine", "copy_on_machine", "move_on_machine" })
            Assert.True(said[tool].Error, tool + ": " + said[tool].Text);
        foreach (var empty in new[] { "read_recent", "read_pins", "list_trash", "list_links" }) Assert.Equal("[]", said[empty].Text);
        Assert.Equal("[]", ToolKit.Json(said["search_files"].Text).GetProperty("results").GetRawText());
        Assert.Equal(before, await StateAsync(h, h.AdminId));
        Assert.True(Directory.Exists(Path.Combine(h.Mine(h.AdminId), "a-by-ai")));
    }

    [Fact]
    public async Task Without_a_release_every_tool_gives_nothing()
    {
        var (h, _) = await StartAsync();
        await using var __ = h;
        var a = await h.TokenAsync(h.AdminId);
        var things = await ThingsOfAsync(h, h.AdminId, h.Admin, a);
        await h.ReleaseAsync(h.Admin, "mine", "/", released: false);
        var before = await StateAsync(h, h.AdminId);

        var said = await WalkAsync(h, h.AdminId, a, things);

        Assert.Equal(OwnTools().Order(StringComparer.Ordinal), said.Keys.Order(StringComparer.Ordinal));
        foreach (var (tool, answer) in said.Where(s => s.Key != "read_places"))
        {
            Assert.True(answer.Error, tool + ": " + answer.Text);
            Assert.True(answer.Text.Contains("not_released") || tool == "save_text_on_machine", tool + ": " + answer.Text);
        }
        Assert.DoesNotContain(things.Machine, said["read_places"].Text);          // names only
        Assert.DoesNotContain("a-box", said["read_places"].Text);
        Assert.Equal(before, await StateAsync(h, h.AdminId));
    }

    [Fact]
    public async Task Every_dangerous_tool_asks_and_its_preview_names_what_would_happen_and_changes_nothing()
    {
        var (h, _) = await StartAsync();
        await using var __ = h;
        var a = await h.TokenAsync(h.AdminId);
        var x = await ThingsOfAsync(h, h.AdminId, h.Admin, a);
        await h.ReleaseAsync(h.Admin, x.Machine, "/");
        await h.WriteOnAsync();
        var host = ((AddedMachines)h.Kit.App.Services.GetRequiredService<IHostFiles>());
        var listed = await h.CallAsync(a, "list_folder", new { place = x.Machine, path = "/" });
        Assert.False(listed.Error, listed.Text);
        var made = await h.AsAiAsync<CreateTextOnMachine, NewTextArgs, AiMade>(a, new NewTextArgs(x.Machine, "/", "machine-note.txt", "on the machine"));
        Assert.True(made.Ok, made.Error?.Code);
        var read = await h.CallAsync(a, "read_file_text", new { place = x.Machine, path = "/machine-note.txt" });
        var version = ToolKit.Json(read.Text).GetProperty("version").GetString()!;
        await h.FreeAsync(h.AdminId, Dangerous);          // even a row that says "free" never frees a dangerous tool
        var before = await StateAsync(h, h.AdminId);

        var calls = new (string Tool, object Args, string[] Named)[]
        {
            ("delete", new { place = "mine", paths = new[] { "/a-box" }, recursive = true }, ["a-box", "My files", "recycle bin"]),
            ("delete", new { place = x.Machine, paths = new[] { "/machine-note.txt" } }, ["machine-note.txt", "A-Machine", "gone for good"]),
            ("delete_forever", new { ids = new[] { x.Trash } }, ["a-old.txt", "cannot be brought back"]),
            ("create_link", new { place = "mine", path = "/a-secret.txt", days = 7 }, ["a-secret.txt", "without an account", "7 day"]),
            ("remove_machine", new { id = x.Machine }, ["A-Machine", "cannot be brought back"]),
            ("save_text_on_machine", new { place = x.Machine, path = "/machine-note.txt", text = "other", version }, ["machine-note.txt", "gone for good"]),
            ("set_settings", new { write = false, maxMb = 100 }, ["on -\u003E off", "the default (2048 MB) -\u003E 100 MB"]),
        };
        foreach (var (tool, args, named) in calls)
        {
            var r = await h.CallAsync(a, tool, args);
            Assert.True(r.Error, tool + " " + r.Text);
            var said = ToolKit.Json(r.Text);
            Assert.Equal("approval_needed", said.GetProperty("error").GetString());
            var preview = said.GetProperty("preview").GetRawText();
            Assert.All(named, n => Assert.Contains(n, preview));
        }
        Assert.Equal(before, await StateAsync(h, h.AdminId));
        Assert.Equal("on the machine", File.ReadAllText(Path.Combine(((FakeHostFiles)Folders(host)).Dir("host1"), "machine-note.txt")));
        Assert.Equal(1L, await h.CountAsync("select count(*) from files_links where user_id = $1", h.AdminId));
        var list = (await h.RpcAsync(a, "tools/list", new { all = true })).GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
        Assert.All(list.Where(t => Dangerous.Contains(t.GetProperty("name").GetString())), t => Assert.True(t.GetProperty("annotations").GetProperty("destructiveHint").GetBoolean()));

        // approved (as the hub runs it after the person's yes), the public link comes with its whole address, which the door does not take for a secret
        await h.ReleaseAsync(h.Admin, "shared", "/");
        var shown = await h.CallAsync(a, "create_link", new { place = "mine", path = "/a-secret.txt", days = 1 });
        var seen = ToolKit.Json(shown.Text).GetProperty("preview").GetProperty("items")[0].GetProperty("version").GetString();
        var link = await h.AsAiAsync<CreateLink, LinkArgs, Files.Links.NewLink>(a, new LinkArgs("mine", "/a-secret.txt", 1, seen));
        Assert.True(link.Ok, link.Error?.Code);
        Assert.Matches("^https?://[^/]+/s/[A-Za-z0-9_-]{40,}$", link.Value.Url);
    }

    private static object Folders(AddedMachines machines) =>
        typeof(AddedMachines).GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Select(f => f.GetValue(machines)).OfType<FakeHostFiles>().Single();

    [Fact]
    public async Task A_path_with_dots_a_link_out_a_root_place_and_a_changed_file_are_refused()
    {
        await using var h = await ExplorerHost.StartAsync();
        var mine = h.Mine(h.AdminId);
        h.MineFile(h.AdminId, "box/note.txt", "first");
        h.MineFile(h.AdminId, "other.txt", "outside the box");
        File.CreateSymbolicLink(Path.Combine(mine, "box", "out.txt"), "/etc/hostname");
        h.HostFile("rootbox", "r.txt", "root");
        await h.WriteOnAsync();
        var a = await h.TokenAsync(h.AdminId);
        await h.ReleaseAsync(h.Admin, "mine", "/box");
        await h.FreeAsync(h.AdminId, "make_folder", "create_text", "save_text", "rename", "copy", "move", "set_pin");
        await h.Kit.Data.ExecAsync("insert into files_ai_releases (user_id, place_id, path, created_at) values ($1, 'rootbox', '/', now())", CancellationToken.None, h.AdminId);

        foreach (var (tool, args) in new (string, object)[]
        {
            ("make_folder", new { place = "mine", dir = "/box/..", name = "up" }),
            ("make_folder", new { place = "mine", dir = "/box", name = ".." }),
            ("create_text", new { place = "mine", dir = "/box", name = "../up.txt", text = "x" }),
            ("rename", new { place = "mine", path = "/box/note.txt", name = "../up.txt" }),
            ("copy", new { place = "mine", paths = new[] { "/box/../other.txt" }, targetDir = "/box" }),
            ("move", new { place = "mine", paths = new[] { "/box/out.txt" }, targetDir = "/box" }),
            ("set_pin", new { place = "mine", path = "/box/../", pinned = true }),
            ("read_file_text", new { place = "mine", path = "/box/out.txt" }),
            ("make_folder", new { place = "rootbox", dir = "/", name = "as-root" }),
            ("create_text", new { place = "rootbox", dir = "/", name = "as-root.txt", text = "x" }),
        })
        {
            var r = await h.CallAsync(a, tool, args);
            Assert.True(r.Error, tool + " " + JsonSerializer.Serialize(args) + " " + r.Text);
        }
        Assert.Contains("root_never_ai", (await h.CallAsync(a, "make_folder", new { place = "rootbox", dir = "/", name = "as-root" })).Text);
        Assert.Equal(["box", "other.txt"], Directory.EnumerateFileSystemEntries(mine).Select(Path.GetFileName).Order().ToArray());
        Assert.False(Directory.Exists(h.HostPath("rootbox", "as-root")));

        // save_text on a file that changed since it was read
        var read = await h.CallAsync(a, "read_file_text", new { place = "mine", path = "/box/note.txt" });
        var version = ToolKit.Json(read.Text).GetProperty("version").GetString()!;
        File.WriteAllText(Path.Combine(mine, "box", "note.txt"), "somebody else wrote");
        var saved = await h.CallAsync(a, "save_text", new { place = "mine", path = "/box/note.txt", text = "the AI's", version });
        Assert.True(saved.Error);
        Assert.Contains("files.changed", saved.Text);
        Assert.Equal("somebody else wrote", File.ReadAllText(Path.Combine(mine, "box", "note.txt")));
        Assert.Equal(0L, await h.CountAsync("select count(*) from files_trash"));

        // a failed read leaves its line in the history, written by a tool that may only read
        Assert.True((await h.CallAsync(a, "list_folder", new { place = "mine", path = "/box/nothing" })).Error);
        Assert.True((await h.CallAsync(a, "read_file_text", new { place = "mine", path = "/box/gone.txt" })).Error);
        Assert.Equal(1L, await h.CountAsync("select count(*) from files_audit where action = 'list' and result = 'failed' and path = '/box/nothing'"));
        Assert.Equal(1L, await h.CountAsync("select count(*) from files_audit where action = 'text' and result = 'failed' and path = '/box/gone.txt'"));
        Assert.DoesNotContain("reads_only_wrote", (await h.CallAsync(a, "list_folder", new { place = "mine", path = "/box/nothing" })).Text);
    }

    [Fact]
    public async Task Every_undo_brings_back_the_former_state_by_the_persons_press()
    {
        await using var h = await ExplorerHost.StartAsync();
        var mine = h.Mine(h.AdminId);
        h.MineFile(h.AdminId, "docs/note.txt", "the first words");
        h.MineFile(h.AdminId, "docs/two.txt", "two");
        h.MineFile(h.AdminId, "spare/keep.txt", "keep");
        h.MineFile(h.AdminId, "target/x.txt", "x");
        h.MineFile(h.AdminId, "binned.txt", "was deleted");
        File.SetLastWriteTimeUtc(Path.Combine(mine, "docs", "note.txt"), new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        Assert.True((await h.ScriptAsync("/api/files/delete", h.Admin, new { place = "mine", paths = new[] { "/binned.txt" }, recursive = false })).Status == HttpStatusCode.OK);
        var binned = await h.Kit.Data.ScalarAsync<Guid>("select id from files_trash", CancellationToken.None);
        var a = await h.TokenAsync(h.AdminId);
        await h.ReleaseAsync(h.Admin, "mine", "/");
        await h.FreeAsync(h.AdminId, "make_folder", "create_text", "save_text", "rename", "copy", "move", "set_pin", "restore_trash");
        var read = await h.CallAsync(a, "read_file_text", new { place = "mine", path = "/docs/note.txt" });
        var version = ToolKit.Json(read.Text).GetProperty("version").GetString()!;

        async Task<string> NowAsync()
        {
            var files = Directory.EnumerateFileSystemEntries(mine, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
                .Select(p => Path.GetRelativePath(mine, p) + (File.Exists(p) ? "=" + File.ReadAllText(p) + (p.EndsWith("note.txt", StringComparison.Ordinal) ? "@" + File.GetLastWriteTimeUtc(p).ToString("O") : "") : "/"));
            var rows = await h.Kit.Data.ScalarAsync<string>("select concat_ws(';', (select string_agg(path, ',' order by path) from files_pins), (select string_agg(key || value::text, ',' order by key) from instance_settings where key like 'files.%'))", CancellationToken.None);
            return string.Join('\n', files) + "\n" + rows;
        }

        foreach (var (tool, args, done) in new (string, object, Func<bool>)[]
        {
            ("make_folder", new { place = "mine", dir = "/docs", name = "made" }, () => Directory.Exists(Path.Combine(mine, "docs", "made"))),
            ("create_text", new { place = "mine", dir = "/docs", name = "made.txt", text = "new text" }, () => File.Exists(Path.Combine(mine, "docs", "made.txt"))),
            ("save_text", new { place = "mine", path = "/docs/note.txt", text = "the second words", version }, () => File.ReadAllText(Path.Combine(mine, "docs", "note.txt")) == "the second words"),
            ("rename", new { place = "mine", path = "/docs/two.txt", name = "three.txt" }, () => File.Exists(Path.Combine(mine, "docs", "three.txt"))),
            ("copy", new { place = "mine", paths = new[] { "/docs/two.txt", "/spare" }, targetDir = "/target" }, () => File.Exists(Path.Combine(mine, "target", "spare", "keep.txt"))),
            ("move", new { place = "mine", paths = new[] { "/docs/two.txt", "/spare" }, targetDir = "/target" }, () => File.Exists(Path.Combine(mine, "target", "two.txt")) && !Directory.Exists(Path.Combine(mine, "spare"))),
            ("set_pin", new { place = "mine", path = "/docs", pinned = true }, () => true),
            ("restore_trash", new { ids = new[] { binned } }, () => File.Exists(Path.Combine(mine, "binned.txt"))),
        })
        {
            var before = await NowAsync();
            var r = await h.CallAsync(a, tool, args);
            Assert.False(r.Error, tool + " " + r.Text);
            if (ToolKit.Json(r.Text).TryGetProperty("job", out var job)) await JobDoneAsync(h, a, job.GetGuid());
            Assert.True(done(), tool);
            Assert.NotEqual(before, await NowAsync());

            var line = await h.Kit.Data.ScalarAsync<long>("select max(call_line) from ai_changes where user_id = $1", CancellationToken.None, h.AdminId);
            var undo = await h.PostFormAsync("/settings/ai-activity", h.Admin, null, ("line", line.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Assert.True(undo.Status == HttpStatusCode.SeeOther, tool + " " + (int)undo.Status + " " + undo.Body[..Math.Min(2000, undo.Body.Length)]);
            await Task.Delay(100);
            Assert.Equal(before, await NowAsync());
        }
    }

    private static async Task JobDoneAsync(ExplorerHost h, string token, Guid id)
    {
        for (var i = 0; i < 100; i++)
        {
            var r = await h.CallAsync(token, "read_job", new { id });
            if (!r.Error && ToolKit.Json(r.Text).GetProperty("state").GetString() != "running") return;
            await Task.Delay(100);
        }
        Assert.Fail("the job did not end");
    }

    [Fact]
    public async Task A_sleeping_NAS_is_named_with_its_state_and_never_touched()
    {
        var (h, nas) = await StartAsync();
        await using var __ = h;
        nas.Connected = true;
        var made = await h.ScriptAsync("/api/files/machines", h.Admin, new { address = FakeNas.Address, name = "Family NAS" });
        var id = ToolKit.Json(made.Body).GetProperty("id").GetString()!;
        var a = await h.TokenAsync(h.AdminId);
        await h.ReleaseAsync(h.Admin, id, "/");
        var host = (AddedMachines)h.Kit.App.Services.GetRequiredService<IHostFiles>();

        var places = await h.CallAsync(a, "read_places", new { });
        Assert.Contains("\"asleep\":true", places.Text);
        foreach (var (tool, args) in new (string, object)[] { ("list_folder", new { place = id, path = "/" }), ("read_file_text", new { place = id, path = "/x.txt" }), ("read_place_usage", new { value = id }) })
        {
            var r = await h.CallAsync(a, tool, args);
            Assert.True(r.Error, r.Text);
            Assert.Contains("files.nas_asleep", r.Text);
            Assert.Contains("nas_wake", r.Text);
            Assert.Contains("asleep", r.Text);
        }
        Assert.Equal(0, host.Opens);
        Assert.Equal(0, nas.LeaseCalls);

        nas.State = NasState.Awake;
        Assert.False((await h.CallAsync(a, "list_folder", new { place = id, path = "/" })).Error);
    }

    [Fact]
    public async Task A_removed_machine_takes_its_releases_with_it()
    {
        var (h, _) = await StartAsync();
        await using var __ = h;
        var made = await h.ScriptAsync("/api/files/machines", h.Admin, new { address = "192.0.2.90", name = "Box" });
        var id = ToolKit.Json(made.Body).GetProperty("id").GetString()!;
        var a = await h.TokenAsync(h.AdminId);
        await h.ReleaseAsync(h.Admin, id, "/");
        var removed = await h.AsAiAsync<Files.Tools.RemoveMachine, MachineArgs, None>(a, new MachineArgs(id));
        Assert.True(removed.Ok, removed.Error?.Code);
        Assert.Empty(await h.ReleasesAsync(h.Admin));
    }

    [Fact]
    public async Task Google_Drive_is_read_only_within_its_release_and_ends_with_the_connection()
    {
        await using var w = await DriveWorld.StartAsync();
        var h = w.Host;
        await w.ConnectAsync(h.AdminId, "ann", "at-ann");
        var drive = w.PlaceOf(h.AdminId);
        w.Drive.Add("ann", "FileAAAAAA01", "private.txt", "text/plain", "private drive words");
        w.Drive.Add("ann", "FoldAAAAAA01", "Album", FakeDrive.Folder);
        w.Drive.Add("ann", "FileAAAAAA02", "shared-note.txt", "text/plain", "released drive words", "FoldAAAAAA01");
        var a = await h.TokenAsync(h.AdminId);
        var refused = await h.CallAsync(a, "list_folder", new { place = drive, path = "/" });
        Assert.Contains("files.not_released", refused.Text);
        var asked = w.Drive.Seen.Count;

        await h.ReleaseAsync(h.Admin, drive, "/Album");
        Assert.Contains("released drive words", (await h.CallAsync(a, "read_file_text", new { place = drive, path = "/Album/shared-note.txt" })).Text);
        var outside = await h.CallAsync(a, "read_file_text", new { place = drive, path = "/private.txt" });
        Assert.Contains("files.not_released", outside.Text);
        var root = await h.CallAsync(a, "list_folder", new { place = drive, path = "/" });
        Assert.DoesNotContain("private.txt", root.Text);
        Assert.Contains("Album", root.Text);
        Assert.True(w.Drive.Seen.Count > asked);

        // read only, whatever is released
        await h.FreeAsync(h.AdminId, "make_folder", "create_text", "rename");
        await h.ReleaseAsync(h.Admin, drive, "/");
        foreach (var (tool, args) in new (string, object)[] { ("make_folder", new { place = drive, dir = "/", name = "n" }), ("create_text", new { place = drive, dir = "/", name = "n.txt", text = "x" }) })
            Assert.Contains("files.read_only", (await h.CallAsync(a, tool, args)).Text);
        Assert.Equal("files.read_only", (await h.AsAiAsync<Delete, DeleteArgs, DeleteStarted>(a, new DeleteArgs(drive, ["/private.txt"]))).Error!.Code);
        Assert.All(w.Drive.Seen, s => Assert.Equal("GET", s.Method));

        // the token of Google is renewed during a read, which a tool that only reads may
        await w.ConnectAsync(h.AdminId, "ann", "at-old");
        w.Drive.Tokens.Remove("at-old");
        w.Drive.Tokens["at-new"] = "ann";
        w.Google.Next.Enqueue("at-new");
        var renewed = await h.CallAsync(a, "list_folder", new { place = drive, path = "/Album" });
        Assert.DoesNotContain("reads_only_wrote", renewed.Text);

        var page = await h.PostFormAsync("/drive/connect", h.Admin, null, ("do", "disconnect"), ("account", w.ConnectionOf(h.AdminId).ToString()));
        Assert.True(page.Status is HttpStatusCode.SeeOther or HttpStatusCode.OK, page.Body);
        Assert.Equal(0L, await h.CountAsync("select count(*) from files_ai_releases where user_id = $1", h.AdminId));
    }
}
