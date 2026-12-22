using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using Base.Web;
using Files.Drive;
using Files.Explorer;

namespace Files.Tests.Drive;

/// <summary>
/// "Shared with me" (decision 82): the folder stands first at the root of Google Drive and lists what others share with this person; folders in it open by their id; it is read only; nobody else sees it; its files are picked and redeemed like any other.
/// </summary>
public sealed class DriveSharedTests
{
    private const string Root = "/api/files/list?place=drive&path=%2F", Shared = "/api/files/list?place=drive&path=%2F~shared-with-me";

    private static async Task<DriveWorld> AnnAsync()
    {
        var w = await DriveWorld.StartAsync();
        await w.ConnectAsync(w.Host.MemberId, "ann", "at-ann");
        w.Drive.Add("ann", "OwnAAAAAAA01", "Aardvark", FakeDrive.Folder);
        w.Drive.Add("ann", "OwnBBBBBBB01", "own.txt", "text/plain", "ann's own");
        w.Drive.Add("ann", "ShrFoldAAA01", "Team", FakeDrive.Folder, parent: "theirs").Shared = true;
        w.Drive.Add("ann", "ShrFileAAA01", "report.txt", "text/plain", "shared bytes", "theirs").Shared = true;
        w.Drive.Add("ann", "InnerAAAAA01", "inner.txt", "text/plain", "inside a shared folder", "ShrFoldAAA01");
        return w;
    }

    private static async Task<(string Name, string Path)[]> EntriesAsync(DriveWorld w, string url, string session) =>
        [.. JsonDocument.Parse((await w.Host.GetAsync(url, session)).Body).RootElement.GetProperty("entries").EnumerateArray().Select(e => (e.GetProperty("name").GetString()!, e.GetProperty("path").GetString()!))];

    [Fact]
    public async Task It_is_first_at_the_root_lists_only_shared_entries_and_folders_in_it_open_by_their_id()
    {
        await using var w = await AnnAsync();
        var h = w.Host;
        var top = await EntriesAsync(w, Root, h.Member);
        Assert.Equal((DriveShared.Name, DriveShared.Path), top[0]);
        Assert.Equal(["Aardvark", "own.txt"], top.Skip(1).Select(e => e.Name));
        Assert.Equal(["Team", "report.txt"], (await EntriesAsync(w, Shared, h.Member)).Select(e => e.Name));
        Assert.Equal(["/~shared-with-me/Team/inner.txt"], (await EntriesAsync(w, Shared + "%2FTeam", h.Member)).Select(e => e.Path));
        var download = await h.GetAsync("/api/files/download?place=drive&path=%2F~shared-with-me%2FTeam%2Finner.txt", h.Member);
        Assert.Equal((HttpStatusCode.OK, "inside a shared folder"), (download.Status, download.Body));
        Assert.Contains(w.Drive.Seen, r => r.Url.AbsolutePath == "/drive/v3/files/InnerAAAAA01");

        // the pages write the name in the person's language
        foreach (var url in new[] { "/files?place=drive&plain=1", "/files?place=drive&path=%2F~shared-with-me%2FTeam&plain=1", "/files/entry?place=drive&path=%2F~shared-with-me" })
        {
            var body = (await h.GetAsync(url, h.Member)).Body;
            Assert.Contains("Shared with me", body);
            Assert.DoesNotContain(">~shared-with-me<", body);
        }
    }

    [Fact]
    public async Task It_is_there_when_nothing_is_shared_and_a_real_entry_of_that_name_does_not_collide()
    {
        await using var w = await DriveWorld.StartAsync();
        await w.ConnectAsync(w.Host.MemberId, "ann", "at-ann");
        var s = w.Session(w.Host.MemberId, "ann");
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal([DriveShared.Name], (await s.ListAsync("/", 10, ct)).Entries.Select(e => e.Name));
        Assert.Empty((await s.ListAsync(DriveShared.Path, 10, ct)).Entries);

        w.Drive.Add("ann", "RealAAAAAA01", "Shared with me", FakeDrive.Folder);
        w.Drive.Add("ann", "RealBBBBBB01", DriveShared.Name, FakeDrive.Folder);
        w.Drive.Add("ann", "InnerAAAAA01", "mine.txt", "text/plain", "my own", "RealBBBBBB01");
        var fresh = w.Session(w.Host.MemberId, "ann");
        w.Get<DriveCache>().Forget(w.Host.MemberId);
        Assert.Equal([DriveShared.Name, "Shared with me", DriveShared.Name + " ~RealBB"], (await fresh.ListAsync("/", 10, ct)).Entries.Select(e => e.Name));
        Assert.Empty((await fresh.ListAsync(DriveShared.Path, 10, ct)).Entries);
        Assert.Single((await fresh.ListAsync(DriveShared.Path + " ~RealBB", 10, ct)).Entries);
    }

    [Fact]
    public async Task A_change_is_refused_and_another_person_never_sees_it()
    {
        await using var w = await AnnAsync();
        var h = w.Host;
        await h.WriteOnAsync();
        Assert.False(JsonDocument.Parse((await h.GetAsync(Shared, h.Member)).Body).RootElement.GetProperty("writable").GetBoolean());
        foreach (var refused in new[]
        {
            await h.UploadAsync("drive", DriveShared.Path, "new.txt", "x"u8.ToArray(), h.Member),
            await h.PostJsonAsync("/api/files/mkdir", new { place = "drive", dir = DriveShared.Path, name = "new" }, h.Member),
            await h.PostJsonAsync("/api/files/rename", new { place = "drive", path = DriveShared.Path + "/report.txt", name = "x.txt", overwrite = false }, h.Member),
            await h.PostJsonAsync("/api/files/delete", new { place = "drive", paths = new[] { DriveShared.Path }, recursive = true }, h.Member),
        })
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
            Assert.Contains("files.read_only", refused.Body);
        }
        Assert.All(w.Drive.Seen, r => Assert.Equal("GET", r.Method));

        await w.ConnectAsync(h.AdminId, "bob", "at-bob");
        Assert.Empty(await EntriesAsync(w, Shared, h.Admin));
        Assert.Equal(HttpStatusCode.NotFound, (await h.GetAsync("/api/files/download?place=drive&path=%2F~shared-with-me%2Freport.txt", h.Admin)).Status);
    }

    [Fact]
    public async Task A_ticket_of_a_shared_file_is_redeemed()
    {
        await using var w = await AnnAsync();
        var h = w.Host;
        var key = ConnectRules.NewKey();
        await h.Kit.Data.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at) values (gen_random_uuid(), 'https://shared.example.com', 'mail', 'https://shared.example.com/connect/back', $1, $2, now())",
            TestContext.Current.CancellationToken, new[] { Files.Pick.PickScopes.Pick }, ConnectRules.Hash(key));
        var page = await h.PostFormAsync("/pick?app=mail&multiple=1&source=drive&path=%2F~shared-with-me", h.Member, null, ("p", DriveShared.Path + "/report.txt"));
        var result = Regex.Match(page.Body, "data-result=\"([^\"]*)\"");
        Assert.True(result.Success, page.Body);
        var ticket = JsonDocument.Parse(WebUtility.HtmlDecode(result.Groups[1].Value)).RootElement.GetProperty("files")[0].GetProperty("ticket").GetString();
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/files/v1/pick/redeem") { Content = new StringContent(JsonSerializer.Serialize(new { ticket, sub = Files.Tests.Explorer.ExplorerHost.SubOf(h.MemberId) }), Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
        var given = await h.SendAsync(request);
        Assert.Equal((HttpStatusCode.OK, "shared bytes"), (given.Status, given.Body));
    }
}
