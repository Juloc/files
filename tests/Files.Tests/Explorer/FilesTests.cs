using System.Net;
using System.Reflection;
using Base.Data;
using Base.Ui;
using Base.Web;
using Files.Explorer;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Explorer;

/// <summary>
/// The file explorer on the app (decisions 1 to 10): browsing, the doors for download and upload, the switch "Write files", the proof before a change, the jobs, the history (fail-closed), the places that ask for a password or
/// a host key, the reads as root with their ticket, and who may do what. The machines are the stand-in behind the seam <see cref="IHostFiles"/>; the shared folder is a throwaway folder (SEC-06).
/// </summary>
public class FilesTests
{
    // ---- browsing ----

    [Fact]
    public async Task The_shared_folder_is_browsable_and_hides_what_starts_with_a_dot()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.SharedFile("docs/readme.txt", "hello");
        h.SharedFile(".env", "SECRET=made-up");
        var root = await h.GetAsync("/files?place=shared");
        Assert.Equal(HttpStatusCode.OK, root.Status);
        Assert.Contains("docs", root.Body);
        Assert.DoesNotContain(".env", root.Body);
        Assert.Equal("files", root.Headers["X-Base-Workspace"]);
        var sub = await h.GetAsync("/files?place=shared&path=%2Fdocs");
        Assert.Contains("readme.txt", sub.Body);
        Assert.Contains("read only", sub.Body);
        Assert.DoesNotContain("New folder", sub.Body);          // no change is offered on the shared folder
    }

    [Theory]
    [InlineData("/../../etc")]
    [InlineData("/docs/../../x")]
    [InlineData("/.hidden")]
    [InlineData("relative")]
    public async Task A_path_that_leaves_the_roots_or_is_hidden_shows_nothing(string path)
    {
        await using var h = await ExplorerHost.StartAsync();
        h.SharedFile("docs/readme.txt", "hello");
        h.SharedFile(".hidden/x.txt", "x");
        var page = await h.GetAsync("/files?" + ExplorerHost.Q("shared", path));
        Assert.DoesNotContain("readme.txt", page.Body);
        Assert.DoesNotContain("x.txt", page.Body);
        Assert.Matches("not valid|not there", page.Body);
    }

    [Fact]
    public async Task A_place_is_the_persons_own_and_an_unknown_place_shows_nothing()
    {
        await using var h = await ExplorerHost.StartAsync();
        var page = await h.GetAsync("/files?place=nowhere");
        Assert.Contains("There is no such place.", page.Body);
        var anonymous = await h.AnonymousGetAsync("/files");
        Assert.Equal(HttpStatusCode.SeeOther, anonymous.Status);          // to the sign-in page (SEC-03)
        Assert.Contains("/sign-in", anonymous.Location);
    }

    [Fact]
    public async Task The_text_of_a_file_is_shown_as_text_never_as_markup()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.SharedFile("x.txt", "<script>alert(1)</script> & more");
        var page = await h.GetAsync("/files/text?" + ExplorerHost.Q("shared", "/x.txt"));
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt; &amp; more", page.Body);
        Assert.DoesNotContain("<script>alert", page.Body);
        h.SharedFile("bin.dat", "a\0b");
        Assert.Contains("not a text", (await h.GetAsync("/files/text?" + ExplorerHost.Q("shared", "/bin.dat"))).Body);
    }

    [Fact]
    public async Task A_name_is_data_and_is_never_written_as_markup()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.SharedFile("<img src=x onerror=alert(1)>.txt", "x");
        var page = await h.GetAsync("/files?place=shared");
        Assert.DoesNotContain("<img src=x", page.Body);
        Assert.Contains("&lt;img src=x onerror=alert(1)&gt;.txt", page.Body);
    }

    [Fact]
    public async Task The_shared_folder_can_be_searched_by_name_and_a_host_place_cannot()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.SharedFile("a/Invoice-2026.pdf", "x");
        h.SharedFile("b/notes.txt", "x");
        var found = await h.GetAsync("/files?place=shared&path=%2F&q=invoice");
        Assert.Contains("Invoice-2026.pdf", found.Body);
        Assert.DoesNotContain("notes.txt", found.Body);
        // a host place lists its folder; the search text is ignored there
        h.HostFile("host1", "plain.txt", "x");
        Assert.Contains("plain.txt", (await h.GetAsync("/files?place=host1&path=%2F&q=nothing")).Body);
    }

    [Fact]
    public async Task Every_page_of_the_explorer_shows_with_its_data_for_a_file_a_folder_and_each_question()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("host1", "docs/report.txt", "text");
        await File.WriteAllBytesAsync(h.HostPath("host1", "pic.png"), [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0d, 0x0a, 0x1a, 0x0a, 0, 0]);
        await File.WriteAllBytesAsync(h.HostPath("host1", "movie.mp4"), [0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'m', (byte)'p', (byte)'4', (byte)'2']);
        await h.WriteOnAsync();
        var q = ExplorerHost.Q("host1", "/docs/report.txt");
        var pages = new (string Url, string Contains)[]
        {
            ("/files?place=host1", "docs"),
            ("/files?place=host1&path=%2Fdocs", "report.txt"),
            ("/files/entry?" + q, "report.txt"),
            ("/files/entry?" + ExplorerHost.Q("host1", "/docs"), "Open"),
            ("/files/text?" + q, "text"),
            ("/files/view?" + ExplorerHost.Q("host1", "/pic.png"), "/api/files/preview?"),
            ("/files/view?" + ExplorerHost.Q("host1", "/movie.mp4"), "Open in a new tab"),
            ("/files/view?" + q, "cannot be shown"),
            ("/files/rename?" + q, "New name"),
            ("/files/new-folder?place=host1&dir=%2Fdocs", "Make folder"),
            ("/files/upload?place=host1&dir=%2Fdocs", "Upload"),
            ("/files/root?" + q + "&do=text", "as root"),
            ("/files/history", "History"),
            ("/files/settings", "Write files"),
        };
        foreach (var (url, contains) in pages)
        {
            var page = await h.GetAsync(url);
            Assert.True(page.Status == HttpStatusCode.OK, $"{url}: {page.Status}");
            Assert.True(page.Body.Contains(contains, StringComparison.Ordinal), $"{url} does not show '{contains}'");
        }
        // the question before a copy and a move shows the places to go to and writes nothing
        foreach (var verb in new[] { "copy", "move", "delete" })
        {
            var ask = await h.PostAsync("/files/bulk?place=host1&dir=%2F", h.Admin, ("do", verb), ("p", "/pic.png"));
            Assert.Equal(HttpStatusCode.OK, ask.Status);
            Assert.Contains("/pic.png", ask.Body);
        }
        Assert.Contains("Machine host2", (await h.PostAsync("/files/bulk?place=host1&dir=%2F", h.Admin, ("do", "copy"), ("p", "/pic.png"))).Body);
        Assert.True(File.Exists(h.HostPath("host1", "pic.png")));
        // nothing chosen goes back to the folder; an entry that is not there says so with the status of its kind
        Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync("/files/bulk?place=host1&dir=%2F", h.Admin, ("do", "delete"))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await h.GetAsync("/files/entry?" + ExplorerHost.Q("host1", "/nothing"))).Status);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await h.GetAsync("/files/bulk?place=host1&dir=%2F")).Status);
    }

    // ---- the doors ----

    [Fact]
    public async Task A_download_is_always_an_attachment_of_an_unknown_type_and_a_page_stays_a_file()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.SharedFile("page.html", "<html><script>alert(1)</script></html>");
        var r = await h.GetAsync("/api/files/download?" + ExplorerHost.Q("shared", "/page.html"));
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.Equal("application/octet-stream", r.Headers["Content-Type"]);
        Assert.StartsWith("attachment", r.Headers["Content-Disposition"]);
        Assert.Equal("nosniff", r.Headers["X-Content-Type-Options"]);
        Assert.Equal("<html><script>alert(1)</script></html>", r.Body);
    }

    [Theory]
    [InlineData("/../../etc/passwd")]
    [InlineData("/.env")]
    [InlineData("/docs")]          // a folder is no file
    [InlineData("/missing.txt")]
    public async Task A_download_of_a_path_outside_the_roots_a_hidden_name_a_folder_or_nothing_sends_no_byte(string path)
    {
        await using var h = await ExplorerHost.StartAsync();
        h.SharedFile("docs/a.txt", "x");
        h.SharedFile(".env", "SECRET=made-up");
        var r = await h.GetAsync("/api/files/download?" + ExplorerHost.Q("shared", path));
        Assert.True((int)r.Status is >= 400 and < 500, r.Status.ToString());
        Assert.DoesNotContain("SECRET", r.Body);
        Assert.DoesNotContain("root:", r.Body);
    }

    [Fact]
    public async Task A_link_out_of_the_shared_folder_is_not_served()
    {
        await using var h = await ExplorerHost.StartAsync();
        var outside = Path.Combine(h.Root, "outside.txt");
        await File.WriteAllTextAsync(outside, "OUTSIDE");
        File.CreateSymbolicLink(Path.Combine(h.Shared, "escape.txt"), outside);
        var r = await h.GetAsync("/api/files/download?" + ExplorerHost.Q("shared", "/escape.txt"));
        Assert.Equal(HttpStatusCode.NotFound, r.Status);
        Assert.DoesNotContain("OUTSIDE", r.Body);
    }

    [Fact]
    public async Task The_doors_need_a_session_and_the_upload_the_own_origin_and_the_header()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.SharedFile("a.txt", "x");
        await h.WriteOnAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.AnonymousGetAsync("/api/files/download?" + ExplorerHost.Q("shared", "/a.txt"))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.GetAsync("/api/files/download?" + ExplorerHost.Q("shared", "/a.txt"), null, ("Sec-Fetch-Site", "cross-site"))).Status);
        await h.ProofAsync(h.AdminId);
        var noHeader = await h.UploadAsync("host1", "/", "a.txt", [1, 2, 3], withHeader: false);
        Assert.Equal(HttpStatusCode.Forbidden, noHeader.Status);
        Assert.False(File.Exists(h.HostPath("host1", "a.txt")));
    }

    [Fact]
    public async Task The_doors_are_the_ones_of_the_list_no_more_and_no_less()
    {
        await using var h = await ExplorerHost.StartAsync();
        var mapped = h.Kit.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } t && t.StartsWith("/api/files/"))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => (m, e.RoutePattern.RawText!)))
            .OrderBy(d => d.Item2).ThenBy(d => d.m).ToList();
        var listed = RawDoors.Of(FilesHost.Options).Where(d => d.Path.StartsWith("/api/files/")).Select(d => (d.Method, d.Path)).OrderBy(d => d.Path).ThenBy(d => d.Method).ToList();
        Assert.Equal(3, listed.Count);
        Assert.Equal(listed, mapped);
        Assert.All(FilePaths.RawDoors, d => Assert.Equal(DoorProof.Session, d.Proof));
    }

    [Fact]
    public async Task The_preview_shows_only_the_fixed_types_with_a_strict_policy_and_never_a_page()
    {
        await using var h = await ExplorerHost.StartAsync();
        var png = new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0d, 0x0a, 0x1a, 0x0a, 0, 0, 0, 0 };
        await File.WriteAllBytesAsync(Path.Combine(h.Shared, "pic.png"), png);
        h.SharedFile("page.html", "<html>");
        h.SharedFile("fake.png", "<html><script>alert(1)</script>");          // named like an image, is a page
        var ok = await h.GetAsync("/api/files/preview?" + ExplorerHost.Q("shared", "/pic.png"));
        Assert.Equal(HttpStatusCode.OK, ok.Status);
        Assert.Equal("image/png", ok.Headers["Content-Type"]);
        Assert.Equal("nosniff", ok.Headers["X-Content-Type-Options"]);
        Assert.StartsWith("sandbox", ok.Headers["Content-Security-Policy"]);
        Assert.StartsWith("inline", ok.Headers["Content-Disposition"]);
        Assert.NotEqual(HttpStatusCode.OK, (await h.GetAsync("/api/files/preview?" + ExplorerHost.Q("shared", "/page.html"))).Status);
        var fake = await h.GetAsync("/api/files/preview?" + ExplorerHost.Q("shared", "/fake.png"));
        Assert.NotEqual(HttpStatusCode.OK, fake.Status);
        Assert.DoesNotContain("<script>", fake.Body);
        var range = await h.GetAsync("/api/files/preview?" + ExplorerHost.Q("shared", "/pic.png"), null, ("Range", "bytes=0-3"));
        Assert.Equal(HttpStatusCode.PartialContent, range.Status);
        Assert.Equal(4, range.Bytes.Length);
    }

    // ---- the switch and the proof ----

    [Fact]
    public async Task Writing_is_off_until_an_administrator_turns_it_on_and_a_refusal_is_in_the_history()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("host1", "a.txt", "x");
        var page = await h.GetAsync("/files?place=host1");
        Assert.Contains("Changing files is switched off", page.Body);
        Assert.DoesNotContain("New folder", page.Body);
        await h.ProofAsync(h.AdminId);
        var rename = await h.PostAsync("/files/rename?" + ExplorerHost.Q("host1", "/a.txt"), h.Admin, ("name", "b.txt"));
        Assert.Contains("switched off", rename.Body);
        Assert.True(File.Exists(h.HostPath("host1", "a.txt")));
        var up = await h.UploadAsync("host1", "/", "n.txt", [1]);
        Assert.Equal(HttpStatusCode.Forbidden, up.Status);
        Assert.False(File.Exists(h.HostPath("host1", "n.txt")));
        Assert.True(await h.CountAsync("select count(*) from files_audit where result = 'denied' and detail = 'write_off'") >= 2);
    }

    [Fact]
    public async Task The_shared_folder_stays_read_only_even_with_writing_on()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.SharedFile("a.txt", "x");
        await h.WriteOnAsync();
        await h.ProofAsync(h.AdminId);
        var up = await h.UploadAsync("shared", "/", "n.txt", [1]);
        Assert.Equal(HttpStatusCode.Forbidden, up.Status);
        Assert.Contains("read_only", up.Body);
        var rename = await h.PostAsync("/files/rename?" + ExplorerHost.Q("shared", "/a.txt"), h.Admin, ("name", "b.txt"));
        Assert.Contains("read only", rename.Body);
        Assert.True(File.Exists(Path.Combine(h.Shared, "a.txt")));
    }

    [Fact]
    public async Task A_change_needs_a_fresh_proof_a_page_leads_to_the_confirm_page_and_a_door_says_so()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("host1", "a.txt", "x");
        await h.WriteOnAsync();
        var page = await h.PostAsync("/files/rename?" + ExplorerHost.Q("host1", "/a.txt"), h.Admin, ("name", "b.txt"));
        Assert.Equal(HttpStatusCode.SeeOther, page.Status);
        Assert.Contains("/confirm", page.Location);
        Assert.True(File.Exists(h.HostPath("host1", "a.txt")));
        var door = await h.UploadAsync("host1", "/", "n.txt", [1]);
        Assert.Equal(HttpStatusCode.Forbidden, door.Status);
        Assert.Contains("stepup.needed", door.Body);
        Assert.False(File.Exists(h.HostPath("host1", "n.txt")));
    }

    // ---- the changes ----

    [Fact]
    public async Task A_folder_is_made_an_entry_is_renamed_and_every_step_is_in_the_history()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("host1", "a.txt", "x");
        await h.WriteOnAsync();
        await h.ProofAsync(h.AdminId);
        var made = await h.PostAsync("/files/new-folder?place=host1&dir=%2F", h.Admin, ("name", "stuff"));
        Assert.Equal(HttpStatusCode.SeeOther, made.Status);
        Assert.True(Directory.Exists(h.HostPath("host1", "stuff")));
        var renamed = await h.PostAsync("/files/rename?" + ExplorerHost.Q("host1", "/a.txt"), h.Admin, ("name", "b.txt"));
        Assert.Equal(HttpStatusCode.SeeOther, renamed.Status);
        Assert.True(File.Exists(h.HostPath("host1", "b.txt")));
        Assert.False(File.Exists(h.HostPath("host1", "a.txt")));
        foreach (var action in new[] { "mkdir", "rename" })
        {
            Assert.Equal(1, await h.CountAsync("select count(*) from files_audit where action = $1 and result = 'started'", action));
            Assert.Equal(1, await h.CountAsync("select count(*) from files_audit where action = $1 and result = 'ok'", action));
        }
        var history = await h.GetAsync("/files/history");
        Assert.Contains("Machine host1", history.Body);
        Assert.Contains("/stuff", history.Body);
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("a/b")]
    [InlineData("..")]
    [InlineData("")]
    public async Task A_new_name_with_a_slash_or_dots_is_refused_and_nothing_is_made(string name)
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("host1", "a.txt", "x");
        await h.WriteOnAsync();
        await h.ProofAsync(h.AdminId);
        await h.PostAsync("/files/new-folder?place=host1&dir=%2F", h.Admin, ("name", name));
        await h.PostAsync("/files/rename?" + ExplorerHost.Q("host1", "/a.txt"), h.Admin, ("name", name));
        Assert.True(File.Exists(h.HostPath("host1", "a.txt")));
        Assert.Equal(["a.txt"], Directory.GetFileSystemEntries(h.Hosts.Dir("host1")).Select(Path.GetFileName).ToArray());
        Assert.False(Directory.Exists(Path.Combine(h.Root, "x")));
    }

    [Fact]
    public async Task A_rename_never_replaces_without_the_box_and_never_replaces_a_folder()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("host1", "a.txt", "A");
        h.HostFile("host1", "b.txt", "B");
        Directory.CreateDirectory(h.HostPath("host1", "dir"));
        await h.WriteOnAsync();
        await h.ProofAsync(h.AdminId);
        var plain = await h.PostAsync("/files/rename?" + ExplorerHost.Q("host1", "/a.txt"), h.Admin, ("name", "b.txt"));
        Assert.Contains("already something", plain.Body);
        Assert.Equal("B", File.ReadAllText(h.HostPath("host1", "b.txt")));
        var folder = await h.PostAsync("/files/rename?" + ExplorerHost.Q("host1", "/a.txt"), h.Admin, ("name", "dir"), ("overwrite", "1"));
        Assert.Contains("cannot replace", folder.Body);
        Assert.True(Directory.Exists(h.HostPath("host1", "dir")));
        var replaced = await h.PostAsync("/files/rename?" + ExplorerHost.Q("host1", "/a.txt"), h.Admin, ("name", "b.txt"), ("overwrite", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, replaced.Status);
        Assert.Equal("A", File.ReadAllText(h.HostPath("host1", "b.txt")));
    }

    [Fact]
    public async Task An_upload_arrives_whole_never_replaces_and_leaves_no_temporary_file()
    {
        await using var h = await ExplorerHost.StartAsync();
        await h.WriteOnAsync();
        await h.ProofAsync(h.AdminId);
        var body = Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray();
        var ok = await h.UploadAsync("host1", "/", "data.bin", body);
        Assert.Equal(HttpStatusCode.OK, ok.Status);
        Assert.Equal(body, await File.ReadAllBytesAsync(h.HostPath("host1", "data.bin")));
        var again = await h.UploadAsync("host1", "/", "data.bin", [9]);
        Assert.Equal(HttpStatusCode.Conflict, again.Status);
        Assert.Equal(body, await File.ReadAllBytesAsync(h.HostPath("host1", "data.bin")));
        Assert.Empty(Directory.GetFiles(h.Hosts.Dir("host1"), "*.part"));
        Assert.Equal(HttpStatusCode.BadRequest, (await h.UploadAsync("host1", "/", "../evil.bin", [1])).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.UploadAsync("host1", "/", "a/b.bin", [1])).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.UploadAsync("host1", "/../outside", "x.bin", [1])).Status);
        Assert.False(File.Exists(Path.Combine(h.Root, "evil.bin")));
        Assert.Equal(HttpStatusCode.NotFound, (await h.UploadAsync("host1", "/missing", "x.bin", [1])).Status);
    }

    [Fact]
    public async Task An_upload_larger_than_the_setting_is_refused_before_it_is_read_and_leaves_nothing()
    {
        await using var h = await ExplorerHost.StartAsync();
        await h.WriteOnAsync(maxMb: 1);
        await h.ProofAsync(h.AdminId);
        var big = await h.UploadAsync("host1", "/", "big.bin", new byte[2 * 1024 * 1024]);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.Status);
        Assert.False(File.Exists(h.HostPath("host1", "big.bin")));
        Assert.Empty(Directory.GetFiles(h.Hosts.Dir("host1")));
        var small = await h.UploadAsync("host1", "/", "small.bin", new byte[1024]);
        Assert.Equal(HttpStatusCode.OK, small.Status);
    }

    [Fact]
    public async Task An_upload_of_the_page_takes_the_file_of_the_form()
    {
        await using var h = await ExplorerHost.StartAsync();
        await h.WriteOnAsync();
        await h.ProofAsync(h.AdminId);
        var content = new MultipartFormDataContent { { new ByteArrayContent("hello"u8.ToArray()), "file", "form.txt" } };
        var request = new HttpRequestMessage(HttpMethod.Post, "/files/upload?place=host1&dir=%2F") { Content = content };
        request.Headers.Add("Cookie", ExplorerHost.Cookie(h.Admin));
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("X-Base", "1");
        var done = await h.SendAsync(request);
        Assert.Equal(HttpStatusCode.SeeOther, done.Status);
        Assert.Equal("hello", File.ReadAllText(h.HostPath("host1", "form.txt")));
    }

    [Fact]
    public async Task Entries_are_deleted_as_a_job_and_a_folder_with_content_only_when_the_box_says_so()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("host1", "dir/inner.txt", "x");
        h.HostFile("host1", "single.txt", "x");
        await h.WriteOnAsync();
        await h.ProofAsync(h.AdminId);
        var ask = await h.PostAsync("/files/bulk?place=host1&dir=%2F", h.Admin, ("do", "delete"), ("p", "/dir"), ("p", "/single.txt"));
        Assert.Equal(HttpStatusCode.OK, ask.Status);
        Assert.Contains("cannot be undone", ask.Body);
        Assert.True(File.Exists(h.HostPath("host1", "single.txt")));          // asking deletes nothing
        var withoutBox = await h.JobEndAsync(await h.PostAsync("/files/bulk?place=host1&dir=%2F", h.Admin, ("do", "delete_go"), ("p", "/dir")));
        Assert.Contains("Failed", withoutBox);
        Assert.True(File.Exists(h.HostPath("host1", "dir/inner.txt")));
        var done = await h.JobEndAsync(await h.PostAsync("/files/bulk?place=host1&dir=%2F", h.Admin, ("do", "delete_go"), ("p", "/dir"), ("p", "/single.txt"), ("recursive", "1")));
        Assert.Contains("Done", done);
        Assert.False(Directory.Exists(h.HostPath("host1", "dir")));
        Assert.False(File.Exists(h.HostPath("host1", "single.txt")));
        Assert.Equal(1, await h.CountAsync("select count(*) from files_audit where action = 'delete' and result = 'ok' and detail = 'recursive'"));
    }

    [Fact]
    public async Task A_path_that_leaves_the_place_is_never_deleted_copied_or_moved()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("host1", "a.txt", "x");
        await File.WriteAllTextAsync(Path.Combine(h.Root, "keep.txt"), "keep");
        await h.WriteOnAsync();
        await h.ProofAsync(h.AdminId);
        foreach (var verb in new[] { "delete_go", "copy_go", "move_go" })
        {
            var r = await h.PostAsync("/files/bulk?place=host1&dir=%2F", h.Admin, ("do", verb), ("p", "/../../keep.txt"), ("target_dir", "/"), ("recursive", "1"));
            Assert.Equal(HttpStatusCode.OK, r.Status);          // the question page again, with the refusal in words
            Assert.Contains("not valid", r.Body);
        }
        var toOutside = await h.PostAsync("/files/bulk?place=host1&dir=%2F", h.Admin, ("do", "copy_go"), ("p", "/a.txt"), ("target_dir", "/../.."));
        Assert.Contains("not valid", toOutside.Body);
        Assert.True(File.Exists(Path.Combine(h.Root, "keep.txt")));
        Assert.False(File.Exists(Path.Combine(h.Root, "a.txt")));
    }

    [Fact]
    public async Task Entries_are_copied_and_moved_between_two_places_and_a_move_removes_the_source_after_the_copy()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("host1", "docs/one.txt", "1");
        h.HostFile("host1", "move-me.txt", "m");
        Directory.CreateDirectory(h.HostPath("host2", "target"));
        await h.WriteOnAsync();
        await h.ProofAsync(h.AdminId);
        var copy = await h.JobEndAsync(await h.PostAsync("/files/bulk?place=host1&dir=%2F", h.Admin, ("do", "copy_go"), ("p", "/docs"), ("target_place", "host2"), ("target_dir", "/target")));
        Assert.Contains("Done", copy);
        Assert.Equal("1", File.ReadAllText(h.HostPath("host2", "target/docs/one.txt")));
        Assert.True(File.Exists(h.HostPath("host1", "docs/one.txt")));
        var move = await h.JobEndAsync(await h.PostAsync("/files/bulk?place=host1&dir=%2F", h.Admin, ("do", "move_go"), ("p", "/move-me.txt"), ("target_place", "host2"), ("target_dir", "/target")));
        Assert.Contains("Done", move);
        Assert.Equal("m", File.ReadAllText(h.HostPath("host2", "target/move-me.txt")));
        Assert.False(File.Exists(h.HostPath("host1", "move-me.txt")));
        var into = await h.JobEndAsync(await h.PostAsync("/files/bulk?place=host1&dir=%2F", h.Admin, ("do", "copy_go"), ("p", "/docs"), ("target_dir", "/docs")));
        Assert.Contains("Failed", into);
        Assert.False(Directory.Exists(h.HostPath("host1", "docs/docs")));
        Assert.Equal(2, await h.CountAsync("select count(*) from files_audit where action in ('copy', 'move') and result = 'ok'"));
    }

    [Fact]
    public async Task A_job_belongs_to_the_person_who_started_it_and_a_running_job_can_be_cancelled_by_nobody_else()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("host1", "a.txt", "x");
        await h.WriteOnAsync();
        await h.ProofAsync(h.AdminId);
        var start = await h.PostAsync("/files/bulk?place=host1&dir=%2F", h.Admin, ("do", "delete_go"), ("p", "/a.txt"));
        await h.JobEndAsync(start);
        Assert.Equal(HttpStatusCode.NotFound, (await h.GetAsync(start.Location!, h.Member)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await h.PostAsync(start.Location!, h.Member)).Status);
    }

    // ---- the history ----

    [Fact]
    public async Task The_history_is_fail_closed_when_it_cannot_be_written_nothing_is_done()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("host1", "a.txt", "x");
        await h.WriteOnAsync();
        await h.ProofAsync(h.AdminId);
        await h.Kit.Data.ExecAsync("alter table files_audit rename to files_audit_gone", CancellationToken.None);
        var rename = await h.PostAsync("/files/rename?" + ExplorerHost.Q("host1", "/a.txt"), h.Admin, ("name", "b.txt"));
        Assert.Contains("history could not be written", rename.Body);
        Assert.True(File.Exists(h.HostPath("host1", "a.txt")));
        Assert.Equal(HttpStatusCode.InternalServerError, (await h.UploadAsync("host1", "/", "n.txt", [1])).Status);
        Assert.False(File.Exists(h.HostPath("host1", "n.txt")));
    }

    [Fact]
    public async Task Everybody_sees_only_their_own_history()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("host1", "a.txt", "x");
        await h.WriteOnAsync();
        await h.ProofAsync(h.AdminId);
        await h.PostAsync("/files/rename?" + ExplorerHost.Q("host1", "/a.txt"), h.Admin, ("name", "renamed-by-admin.txt"));
        Assert.Contains("renamed-by-admin.txt", (await h.GetAsync("/files/history", h.Admin)).Body);
        var member = await h.GetAsync("/files/history", h.Member);
        Assert.Equal(HttpStatusCode.OK, member.Status);
        Assert.DoesNotContain("renamed-by-admin.txt", member.Body);
    }

    // ---- who may do what ----

    [Fact]
    public async Task A_member_uses_the_explorer_but_only_an_administrator_changes_its_settings()
    {
        await using var h = await ExplorerHost.StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await h.GetAsync("/files?place=shared", h.Member)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.GetAsync("/files/settings", h.Member)).Status);
        Assert.Equal(HttpStatusCode.OK, (await h.GetAsync("/files/settings", h.Admin)).Status);
        Assert.DoesNotContain("/files/settings", (await h.GetAsync("/files?place=shared", h.Member)).Body);
        await h.ProofAsync(h.MemberId);
        var post = await h.PostAsync("/files/settings", h.Member, ("write", "1"), ("max_mb", "5"));
        Assert.Equal(HttpStatusCode.Forbidden, post.Status);
        Assert.Equal(0, await h.CountAsync("select count(*) from instance_settings where key like 'files.%'"));
    }

    [Fact]
    public async Task The_settings_are_saved_after_a_proof_and_take_effect_at_once()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("host1", "a.txt", "x");
        var noProof = await h.PostAsync("/files/settings", h.Admin, ("write", "1"), ("max_mb", "5"), ("preview_mb", "7"));
        Assert.Equal(HttpStatusCode.SeeOther, noProof.Status);
        Assert.Contains("/confirm", noProof.Location);
        Assert.Equal(0, await h.CountAsync("select count(*) from instance_settings where key like 'files.%'"));
        await h.ProofAsync(h.AdminId);
        var saved = await h.PostAsync("/files/settings", h.Admin, ("write", "1"), ("max_mb", "5"), ("preview_mb", "7"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Status);
        Assert.Equal("true", await h.Kit.Data.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'files.write'", CancellationToken.None));
        Assert.Contains("New folder", (await h.GetAsync("/files?place=host1")).Body);
        Assert.Equal(1, await h.CountAsync("select count(*) from account_audit where event = 'files.settings'"));
        var bad = await h.PostAsync("/files/settings", h.Admin, ("write", "1"), ("max_mb", "0"));
        Assert.NotEqual(HttpStatusCode.SeeOther, bad.Status);
        Assert.Equal("5", await h.Kit.Data.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'files.max_mb'", CancellationToken.None));
    }

    // ---- places that ask ----

    [Fact]
    public async Task A_place_that_asks_for_a_password_gets_it_for_one_listing_and_never_keeps_it()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("locked", "secret-name.txt", "x");
        var ask = await h.GetAsync("/files?place=locked");
        Assert.Contains("Password needed", ask.Body);
        Assert.DoesNotContain("secret-name.txt", ask.Body);
        var wrong = await h.PostAsync("/files?place=locked", h.Admin, ("password", "wrong-made-up"));
        Assert.Contains("login was refused", wrong.Body);
        Assert.DoesNotContain("secret-name.txt", wrong.Body);
        var right = await h.PostAsync("/files?place=locked", h.Admin, ("password", FakeHostFiles.Password));
        Assert.Equal(HttpStatusCode.OK, right.Status);
        Assert.Contains("secret-name.txt", right.Body);
        Assert.DoesNotContain(FakeHostFiles.Password, right.Body);
        Assert.Contains("Password needed", (await h.GetAsync("/files?place=locked")).Body);          // nothing was kept
    }

    [Fact]
    public async Task A_host_key_is_shown_with_its_fingerprint_and_the_place_opens_only_after_it_was_accepted()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("keyed", "inside.txt", "x");
        var ask = await h.GetAsync("/files?place=keyed");
        Assert.Contains("A new host key", ask.Body);
        Assert.Contains("SHA256:made-up-fingerprint", ask.Body);
        Assert.DoesNotContain("inside.txt", ask.Body);
        var accepted = await h.PostAsync("/files?place=keyed", h.Admin, ("accept", FakeHostFiles.KeyId));
        Assert.Contains("inside.txt", accepted.Body);
    }

    // ---- root ----

    [Fact]
    public async Task A_read_as_root_needs_a_ticket_made_after_a_proof_and_the_ticket_works_once_for_that_path_only()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("rootbox", "etc/hosts", "127.0.0.1 localhost");
        h.HostFile("rootbox", "etc/other", "other");
        var list = await h.GetAsync("/files?place=rootbox&path=%2Fetc");
        Assert.Contains("works as root", list.Body);          // the list is shown; reading a file asks
        var q = "/api/files/download?" + ExplorerHost.Q("rootbox", "/etc/hosts");
        var none = await h.GetAsync(q);
        Assert.Equal(HttpStatusCode.Forbidden, none.Status);
        Assert.DoesNotContain("127.0.0.1", none.Body);
        var noProof = await h.PostAsync("/files/root?" + ExplorerHost.Q("rootbox", "/etc/hosts") + "&do=download", h.Admin);
        Assert.Equal(HttpStatusCode.SeeOther, noProof.Status);
        Assert.Contains("/confirm", noProof.Location);
        await h.ProofAsync(h.AdminId);
        var made = await h.PostAsync("/files/root?" + ExplorerHost.Q("rootbox", "/etc/hosts") + "&do=download", h.Admin);
        Assert.Equal(HttpStatusCode.OK, made.Status);
        var ticket = System.Text.RegularExpressions.Regex.Match(made.Body, @"ticket=([A-Za-z0-9_\-]+)").Groups[1].Value;
        Assert.NotEmpty(ticket);
        // another path with this ticket: refused and the ticket is used up
        Assert.Equal(HttpStatusCode.Forbidden, (await h.GetAsync("/api/files/download?" + ExplorerHost.Q("rootbox", "/etc/other") + "&ticket=" + ticket)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.GetAsync(q + "&ticket=" + ticket)).Status);
        await h.ProofAsync(h.AdminId);
        var again = await h.PostAsync("/files/root?" + ExplorerHost.Q("rootbox", "/etc/hosts") + "&do=download", h.Admin);
        var ticket2 = System.Text.RegularExpressions.Regex.Match(again.Body, @"ticket=([A-Za-z0-9_\-]+)").Groups[1].Value;
        var ok = await h.GetAsync(q + "&ticket=" + ticket2);
        Assert.Equal(HttpStatusCode.OK, ok.Status);
        Assert.Equal("127.0.0.1 localhost", ok.Body);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.GetAsync(q + "&ticket=" + ticket2)).Status);          // once
        Assert.Equal(1, await h.CountAsync("select count(*) from files_audit where action = 'download' and result = 'started' and detail = 'root'"));
        Assert.Equal(1, await h.CountAsync("select count(*) from files_audit where action = 'download' and result = 'ok'"));
        // a ticket of another person is nothing
        await h.ProofAsync(h.AdminId);
        var third = await h.PostAsync("/files/root?" + ExplorerHost.Q("rootbox", "/etc/hosts") + "&do=download", h.Admin);
        var ticket3 = System.Text.RegularExpressions.Regex.Match(third.Body, @"ticket=([A-Za-z0-9_\-]+)").Groups[1].Value;
        Assert.Equal(HttpStatusCode.Forbidden, (await h.GetAsync(q + "&ticket=" + ticket3, h.Member)).Status);
    }

    [Fact]
    public async Task The_text_of_a_root_file_needs_its_ticket_too()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.HostFile("rootbox", "etc/hosts", "root-content");
        var none = await h.GetAsync("/files/text?" + ExplorerHost.Q("rootbox", "/etc/hosts"));
        Assert.DoesNotContain("root-content", none.Body);
        await h.ProofAsync(h.AdminId);
        var made = await h.PostAsync("/files/root?" + ExplorerHost.Q("rootbox", "/etc/hosts") + "&do=text", h.Admin);
        Assert.Equal(HttpStatusCode.SeeOther, made.Status);
        var shown = await h.GetAsync(made.Location!);
        Assert.Contains("root-content", shown.Body);
        Assert.DoesNotContain("root-content", (await h.GetAsync(made.Location!)).Body);          // used
    }
}
