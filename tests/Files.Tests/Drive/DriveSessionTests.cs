using System.Net;
using System.Text;
using Files.Drive;
using Files.Explorer;
using Files.Tests.Explorer;

namespace Files.Tests.Drive;

/// <summary>
/// The security and the logic of the Drive session (decision 78): a path made of names (same names, slashes, Google documents) leads to the right id; every change is refused and no change is ever asked of Drive; the token goes to
/// <c>www.googleapis.com</c> only and into no log line or message; a 401 is tried once more and an ended grant is <c>drive_connect</c>.
/// </summary>
public sealed class DriveSessionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> ReadAsync(IFileSession s, string path)
    {
        await using var stream = await s.OpenReadAsync(path, Ct);
        return await new StreamReader(stream, Encoding.UTF8).ReadToEndAsync(Ct);
    }

    [Fact]
    public async Task The_AI_copies_one_google_document_out_of_drive()
    {
        await using var w = await DriveWorld.StartAsync();
        await w.ConnectAsync(w.Host.AdminId, "ann", "token-ann");
        w.Drive.Add("ann", "DocAAAAAA001", "Plan", FakeDrive.Document, "the plan");
        await w.Host.WriteOnAsync();
        foreach (var place in new[] { "drive", "mine", "host1" }) { w.Host.Hosts.Dir("host1"); await w.Host.ReleaseAsync(w.Host.Admin, place, "/"); }
        var token = await w.Host.TokenAsync(w.Host.AdminId);
        await w.Host.FreeAsync(w.Host.AdminId, "copy");
        var name = (await w.Session(w.Host.AdminId, "ann").ListAsync("/", 10, default)).Entries.Single(e => e.Kind == RemoteKind.File).Name;

        async Task EndAsync(Guid id)
        {
            var job = w.Get<FileJobs>().Get(w.Host.AdminId, id)!;
            for (var i = 0; i < 200 && !job.Final; i++) await Task.Delay(50);
            Assert.True(job.State == "done", job.Error);
        }
        var said = await w.Host.CallAsync(token, "copy", new { place = "drive", paths = new[] { "/" + name }, targetDir = "/", targetPlace = "mine" });
        Assert.False(said.Error, said.Text);
        await EndAsync(ToolKit.Json(said.Text).GetProperty("job").GetGuid());
        Assert.Contains("the plan", File.ReadAllText(Path.Combine(w.Host.Mine(w.Host.AdminId), name)));

        // and to a machine, with the person's yes for this one
        var send = new Files.Tools.SendArgs("drive", ["/" + name], "/", "host1");
        var asked = await w.Host.AsAiAsync<Files.Tools.CopyOnMachine, Files.Tools.SendArgs, Files.Tools.AiSent>(token, send);
        Assert.Equal("files.version_needed", asked.Error!.Code);
        var sent = await w.Host.AsAiAsync<Files.Tools.CopyOnMachine, Files.Tools.SendArgs, Files.Tools.AiSent>(token, send with { Versions = asked.Error.Fields!["versions"].Split(',') });
        Assert.True(sent.Ok, sent.Error?.Code);
        await EndAsync(sent.Value.Job);
        Assert.Contains("the plan", File.ReadAllText(w.Host.HostPath("host1", name)));
    }

    [Fact]
    public async Task Same_names_slashes_and_google_documents_lead_to_the_right_id()
    {
        await using var w = await DriveWorld.StartAsync();
        await w.ConnectAsync(w.Host.MemberId, "ann", "at-ann");
        var d = w.Drive;
        d.PageSize = 2;          // the next pages are followed
        d.Add("ann", "FolderAAAA01", "Tax", FakeDrive.Folder);
        d.Add("ann", "TwinAAAA0001", "scan.txt", "text/plain", "first twin");
        d.Add("ann", "TwinBBBB0002", "scan.txt", "text/plain", "second twin");
        d.Add("ann", "SlashAAAA001", "a/b.txt", "text/plain", "with a slash", "FolderAAAA01");
        d.Add("ann", "DocAAAAAA001", "Plan", FakeDrive.Document, "doc body", "FolderAAAA01");
        d.Add("ann", "FormAAAAAA01", "Survey", "application/vnd.google-apps.form", "", "FolderAAAA01");
        d.Add("ann", "EvilAAAAAA01", "..", "text/plain", "no name", "FolderAAAA01");
        var s = w.Session(w.Host.MemberId, "ann");

        var top = await s.ListAsync("/", 100, Ct);
        Assert.Equal(["Tax", "scan ~TwinAA.txt", "scan ~TwinBB.txt", "~shared-with-me"], top.Entries.Select(e => e.Name).Order(StringComparer.Ordinal));
        Assert.False(top.Truncated);
        var tax = await s.ListAsync("/Tax", 100, Ct);
        Assert.Equal(["Plan.pdf", "a∕b.txt"], tax.Entries.Select(e => e.Name).Order(StringComparer.Ordinal));
        Assert.Equal(2, tax.Hidden);          // the form has no bytes, ".." is no name
        Assert.Equal(-1, tax.Entries.Single(e => e.Name == "Plan.pdf").Size);
        var two = await s.ListAsync("/", 2, Ct);
        Assert.Equal((2, true), (two.Entries.Count, two.Truncated));

        Assert.Equal("first twin", await ReadAsync(s, "/scan ~TwinAA.txt"));
        Assert.Equal("second twin", await ReadAsync(s, "/scan ~TwinBB.txt"));
        Assert.Equal("with a slash", await ReadAsync(w.Session(w.Host.MemberId, "ann"), "/Tax/a∕b.txt"));
        Assert.Equal("%PDF-1.7\nDocAAAAAA001 doc body", await ReadAsync(w.Session(w.Host.MemberId, "ann"), "/Tax/Plan.pdf"));
        await using (var export = await s.OpenReadAsync("/Tax/Plan.pdf", Ct)) Assert.Equal(FakeDrive.Pdf(new FakeDrive.Item { Id = "DocAAAAAA001", Name = "Plan", Type = FakeDrive.Document, Content = "doc body"u8.ToArray() }).Length, export.Length);
        foreach (var nothing in new[] { "/scan.txt", "/Tax/Plan", "/Tax/Survey", "/Tax/b.txt", "/no/such/thing", "/scan ~TwinAA.txt/x" })
            Assert.Null(await s.StatAsync(nothing, follow: false, Ct));
    }

    [Fact]
    public async Task A_file_is_asked_for_now_so_a_change_a_rename_or_the_bin_is_seen_and_a_new_one_is_found()
    {
        await using var w = await DriveWorld.StartAsync();
        await w.ConnectAsync(w.Host.MemberId, "ann", "at-ann");
        var file = w.Drive.Add("ann", "FileAAAAAA01", "a.txt", "text/plain", "one");
        var s = w.Session(w.Host.MemberId, "ann");
        Assert.Equal(3, (await s.StatAsync("/a.txt", false, Ct))!.Size);
        file.Content = "longer now"u8.ToArray();
        Assert.Equal(10, (await s.StatAsync("/a.txt", false, Ct))!.Size);
        w.Drive.Add("ann", "FileBBBBBB02", "new.txt", "text/plain", "new");          // after the folder was listed
        Assert.NotNull(await s.StatAsync("/new.txt", false, Ct));
        file.Trashed = true;
        Assert.Null(await w.Session(w.Host.MemberId, "ann").StatAsync("/a.txt", false, Ct));
        file.Trashed = false;
        file.Name = "b.txt";
        Assert.Null(await s.StatAsync("/a.txt", false, Ct));
        Assert.NotNull(await s.StatAsync("/b.txt", false, Ct));
    }

    [Fact]
    public async Task Every_change_is_refused_and_nothing_but_reading_is_asked_of_drive()
    {
        await using var w = await DriveWorld.StartAsync();
        await w.ConnectAsync(w.Host.MemberId, "ann", "at-ann");
        w.Drive.Add("ann", "FileAAAAAA01", "a.txt", "text/plain", "one");
        var s = w.Session(w.Host.MemberId, "ann");
        foreach (var change in new Func<Task>[]
        {
            () => s.CreateAsync("/new.txt", Ct), () => s.RenameAsync("/a.txt", "/b.txt", true, false, Ct), () => s.DeleteFileAsync("/a.txt", false, Ct),
            () => s.DeleteDirectoryAsync("/", Ct), () => s.CreateDirectoryAsync("/x", Ct),
        })
            Assert.Equal(RemoteFileError.Denied, (await Assert.ThrowsAsync<RemoteFileException>(change)).Error);
        Assert.Empty(w.Drive.Seen);
        await s.ListAsync("/", 10, Ct);
        Assert.All(w.Drive.Seen, r => Assert.Equal("GET", r.Method));
    }

    [Fact]
    public async Task The_token_goes_to_googleapis_only_and_into_no_log_line_or_message()
    {
        await using var w = await DriveWorld.StartAsync();
        await w.ConnectAsync(w.Host.MemberId, "ann", "at-secret-made-up-1");
        w.Drive.Add("ann", "FileAAAAAA01", "a.txt", "text/plain", "one");
        var s = w.Session(w.Host.MemberId, "ann");
        await s.ListAsync("/", 10, Ct);
        Assert.Equal("one", await ReadAsync(s, "/a.txt"));
        Assert.All(w.Drive.Seen, r =>
        {
            Assert.Equal(("https", "www.googleapis.com"), (r.Url.Scheme, r.Url.Host));
            Assert.Equal("Bearer at-secret-made-up-1", r.Auth);
            Assert.DoesNotContain("at-secret", r.Url.ToString());
        });
        // a failure of Drive, an id it made up and a redirect: none of them shows the token or is followed
        w.Drive.Override = _ => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://evil.example.com/") } };
        var failed = await Assert.ThrowsAsync<RemoteFileException>(() => w.Session(w.Host.MemberId, "other").ListAsync("/", 10, Ct));
        Assert.DoesNotContain("at-secret", failed.ToString());
        Assert.DoesNotContain(w.Drive.Seen, r => r.Url.Host != "www.googleapis.com");
        await w.Host.GetAsync("/files?place=drive&plain=1", w.Host.Member);
        Assert.DoesNotContain(w.Logs.Lines, l => l.Contains("at-secret", StringComparison.Ordinal) || l.Contains("refresh-at", StringComparison.Ordinal));
        Assert.False(DriveApi.IdOk("../x"));
        Assert.False(DriveApi.IdOk("a' or '1'='1"));
        Assert.True(DriveApi.IdOk("1AbC_def-9XyZ"));
    }

    [Fact]
    public async Task A_refused_token_is_tried_once_with_a_fresh_one_and_an_ended_grant_is_drive_connect()
    {
        await using var w = await DriveWorld.StartAsync();
        await w.ConnectAsync(w.Host.MemberId, "ann", "at-old");
        w.Drive.Add("ann", "FileAAAAAA01", "a.txt", "text/plain", "one");
        // the old token has run out at Google; the refresh gives a good one
        w.Drive.Tokens.Remove("at-old");
        w.Drive.Tokens["at-new"] = "ann";
        w.Google.Next.Enqueue("at-new");
        Assert.Equal(2, (await w.Session(w.Host.MemberId, "ann").ListAsync("/", 10, Ct)).Entries.Count);          // "Shared with me" and the file
        Assert.Equal(1, w.Google.Refreshes);

        // Google refuses the fresh one too: the connection ends, and says so from then on without asking Drive
        w.Drive.Tokens.Clear();
        w.Google.Next.Enqueue("at-newer");
        var cache = w.Session(w.Host.MemberId, "other-account");
        Assert.Equal("drive_connect", (await Assert.ThrowsAsync<PlaceProblem>(() => cache.ListAsync("/", 10, Ct))).Code);
        Assert.Equal(1, await w.Host.CountAsync("select count(*) from outside_accounts where user_id = $1 and state = 'needs_reconnect'", w.Host.MemberId));
        var asked = w.Drive.Seen.Count;
        Assert.Equal("drive_connect", (await Assert.ThrowsAsync<PlaceProblem>(() => w.Session(w.Host.MemberId, "x").ListAsync("/", 10, Ct))).Code);
        Assert.Equal(asked, w.Drive.Seen.Count);
    }

    [Fact]
    public async Task An_export_over_googles_limit_is_too_large()
    {
        await using var w = await DriveWorld.StartAsync();
        await w.ConnectAsync(w.Host.MemberId, "ann", "at-ann");
        w.Drive.Add("ann", "DocAAAAAA001", "Big", FakeDrive.Document, new string('x', DriveApi.MaxExportBytes));
        var s = w.Session(w.Host.MemberId, "ann");
        Assert.Equal("too_large", (await Assert.ThrowsAsync<FileRuleException>(() => s.OpenReadAsync("/Big.pdf", Ct))).Code);
        w.Drive.Override = r => r.RequestUri!.AbsolutePath.EndsWith("/export", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("""{"error":{"errors":[{"reason":"exportSizeLimitExceeded"}]}}""") } : null;
        Assert.Equal("too_large", (await Assert.ThrowsAsync<FileRuleException>(() => s.OpenReadAsync("/Big.pdf", Ct))).Code);
    }
}
