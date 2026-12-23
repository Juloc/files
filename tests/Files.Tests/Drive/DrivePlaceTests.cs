using System.Net;
using System.Text.Json;
using Base.Accounts;
using Base.Web;
using Files.Drive;
using Files.Explorer;
using Files.Tests.Explorer;

namespace Files.Tests.Drive;

/// <summary>
/// The place "Google Drive" (decision 78): only for the person who connected and only their own; read only for every door and every page, whatever the switch "Write files" says; never offered to save into; no thumbnails and no search.
/// </summary>
public sealed class DrivePlaceTests
{
    private static async Task<string[]> PlacesAsync(DriveWorld w, string session) =>
        [.. JsonDocument.Parse((await w.Host.GetAsync("/api/files/places", session)).Body).RootElement.GetProperty("places").EnumerateArray().Select(p => p.GetProperty("id").GetString()!)];

    private static async Task<DriveWorld> AnnAsync()
    {
        var w = await DriveWorld.StartAsync();
        await w.ConnectAsync(w.Host.MemberId, "ann", "at-ann");
        w.Drive.Add("ann", "FileAAAAAA01", "ann-only.txt", "text/plain", "ann's own");
        w.Drive.Add("ann", "FoldAAAAAA01", "Album", FakeDrive.Folder);
        w.Drive.Add("ann", "PicAAAAAAA01", "pic.png", "image/png", "\u0089PNG made up", "FoldAAAAAA01");
        return w;
    }

    [Fact]
    public async Task Another_person_never_sees_or_opens_it()
    {
        await using var w = await AnnAsync();
        Assert.Equal(w.PlaceOf(w.Host.MemberId), Assert.Single(await PlacesAsync(w, w.Host.Member), FilePlaces.IsDrive));
        Assert.DoesNotContain(await PlacesAsync(w, w.Host.Admin), FilePlaces.IsDrive);
        // the number of her connection opens nothing for anybody else
        Assert.Equal("files.drive_connect", JsonDocument.Parse((await w.Host.GetAsync($"/api/files/list?place={w.PlaceOf(w.Host.MemberId)}&path=%2F", w.Host.Admin)).Body).RootElement.GetProperty("error").GetString());
        // Ann's listing is kept for 60 s; it is hers and nobody else's
        Assert.Contains("ann-only.txt", (await w.Host.GetAsync("/api/files/list?place=drive&path=%2F", w.Host.Member)).Body);
        var asked = w.Drive.Seen.Count;
        foreach (var url in new[] { "/api/files/list?place=drive&path=%2F", "/api/files/download?place=drive&path=%2Fann-only.txt", "/files?place=drive&plain=1" })
        {
            var other = await w.Host.GetAsync(url, w.Host.Admin);
            Assert.DoesNotContain("ann-only", other.Body);
            Assert.DoesNotContain("ann's own", other.Body);
        }
        Assert.Equal(asked, w.Drive.Seen.Count);          // a person without a connection asks Drive nothing
        Assert.Equal("files.drive_connect", JsonDocument.Parse((await w.Host.GetAsync("/api/files/list?place=drive&path=%2F", w.Host.Admin)).Body).RootElement.GetProperty("error").GetString());
        // the admin's own account is another Drive: a kept folder of Ann's never answers it
        await w.ConnectAsync(w.Host.AdminId, "bob", "at-bob");
        w.Drive.Add("bob", "FileBBBBBB01", "bob-only.txt", "text/plain", "bob's own");
        var bobs = (await w.Host.GetAsync("/api/files/list?place=drive&path=%2F", w.Host.Admin)).Body;
        Assert.Contains("bob-only.txt", bobs);
        Assert.DoesNotContain("ann-only", bobs);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Host.GetAsync("/api/files/download?place=drive&path=%2Fann-only.txt", w.Host.Admin)).Status);
    }

    /// <summary>The start page offers Google Drive as a tile (decision 84) only where a Google client is set up and this person has not connected.</summary>
    [Fact]
    public async Task The_start_page_offers_to_connect_only_with_a_client_and_without_a_connection()
    {
        await using var w = await DriveWorld.StartAsync();
        async Task<bool> OfferAsync(string session) => JsonDocument.Parse((await w.Host.GetAsync("/api/files/start", session)).Body).RootElement.GetProperty("driveOffer").GetBoolean();
        Assert.False(await OfferAsync(w.Host.Member));
        await w.SetClientAsync();
        Assert.True(await OfferAsync(w.Host.Member));
        await w.ConnectAsync(w.Host.MemberId, "ann", "at-ann");
        Assert.False(await OfferAsync(w.Host.Member));
        Assert.True(await OfferAsync(w.Host.Admin));
    }

    [Fact]
    public async Task A_change_of_any_kind_is_refused_as_read_only_also_with_the_switch_on()
    {
        await using var w = await AnnAsync();
        await w.Host.WriteOnAsync();
        var h = w.Host;
        var listed = JsonDocument.Parse((await h.GetAsync("/api/files/list?place=drive&path=%2F", h.Member)).Body).RootElement;
        Assert.False(listed.GetProperty("writable").GetBoolean());

        static void ReadOnly(Files.Tests.Explorer.ExplorerHost.R r)
        {
            Assert.Equal(HttpStatusCode.Forbidden, r.Status);
            Assert.Contains("files.read_only", r.Body);
        }
        ReadOnly(await h.UploadAsync("drive", "/", "new.txt", "x"u8.ToArray(), h.Member));
        ReadOnly(await h.PostJsonAsync("/api/files/mkdir", new { place = "drive", dir = "/", name = "new" }, h.Member));
        ReadOnly(await h.PostJsonAsync("/api/files/rename", new { place = "drive", path = "/ann-only.txt", name = "x.txt", overwrite = false }, h.Member));
        ReadOnly(await h.PostJsonAsync("/api/files/delete", new { place = "drive", paths = new[] { "/ann-only.txt" }, recursive = false }, h.Member));
        ReadOnly(await h.PostJsonAsync("/api/files/save", new { place = "drive", path = "/ann-only.txt", text = "new", size = 9 }, h.Member));
        ReadOnly(await h.PostJsonAsync("/api/files/copy", new { place = "drive", paths = new[] { "/ann-only.txt" }, targetPlace = "mine", targetDir = "/", move = true, overwrite = false }, h.Member));
        h.MineFile(h.MemberId, "m.txt", "mine");
        ReadOnly(await h.PostJsonAsync("/api/files/copy", new { place = "mine", paths = new[] { "/m.txt" }, targetPlace = "drive", targetDir = "/", move = false, overwrite = false }, h.Member));
        Assert.All(w.Drive.Seen, r => Assert.Equal("GET", r.Method));
        Assert.True(await h.CountAsync("select count(*) from files_audit where user_id = $1 and place_id like 'drive-%' and result = 'denied' and detail = 'read_only'", h.MemberId) >= 5);

        var page = (await h.GetAsync("/files?place=drive&plain=1", h.Member)).Body;
        Assert.Contains("Google Drive", page);
        Assert.Contains("This place can only be read.", page);
        Assert.DoesNotContain("/files/new-folder", page);
        var entry = (await h.GetAsync("/files/entry?place=drive&path=%2Fann-only.txt", h.Member)).Body;
        Assert.DoesNotContain("/files/rename", entry);
        Assert.Contains("This place can only be read.", entry);
    }

    [Fact]
    public async Task It_is_never_offered_to_save_into_and_has_no_thumbnails_and_no_search()
    {
        await using var w = await AnnAsync();
        var h = w.Host;
        await h.Kit.Data.CreateCommand("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at) values (gen_random_uuid(), 'https://mail.example.com', 'mail', 'https://mail.example.com/connect/back', '{files.save}', 'made-up-hash', now())").ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        var save = await h.GetAsync("/save?app=mail&size=1&from=Mail&place=drive", h.Member);
        Assert.Contains("Save here", save.Body);
        Assert.DoesNotContain("Google Drive", save.Body);
        Assert.DoesNotContain("place=drive", save.Body);
        var posted = await h.PostFormAsync("/save?app=mail&size=1&from=Mail&place=drive&path=%2F", h.Member, null, ("name", "a.txt"), ("dest", "here"));
        Assert.DoesNotContain("data-result", posted.Body);
        Assert.Equal(0, await h.CountAsync("select count(*) from files_save_slots"));

        var asked = w.Drive.Seen.Count;
        Assert.Equal(HttpStatusCode.NotFound, (await h.GetAsync("/api/files/thumb?place=drive&path=%2FAlbum%2Fpic.png", h.Member)).Status);
        Assert.Equal(asked, w.Drive.Seen.Count);
        Assert.Contains("files.search_place", (await h.GetAsync("/api/files/search?place=drive&path=%2F&q=ann", h.Member)).Body);
    }

    /// <summary>Two accounts are two places with files, releases and an end of their own (the owner, 22 Dec; decision 128).</summary>
    [Fact]
    public async Task Each_account_is_a_place_of_its_own_and_ends_alone()
    {
        await using var w = await DriveWorld.StartAsync();
        var h = w.Host;
        await w.ConnectAsync(h.AdminId, "ann@example.com", "at-ann");
        var first = w.PlaceOf(h.AdminId);
        Assert.Contains("\"name\":\"Google Drive\"", (await h.GetAsync("/api/files/places")).Body);
        var second = await w.AddAccountAsync(h.AdminId, "work@example.com", "at-work");
        w.Drive.Add("ann@example.com", "FileAAAAAA01", "private.txt", "text/plain", "private words");
        w.Drive.Add("work@example.com", "FileBBBBBB01", "work.txt", "text/plain", "work words");
        Assert.Equal([first, second], (await PlacesAsync(w, h.Admin)).Where(FilePlaces.IsDrive));
        var names = JsonDocument.Parse((await h.GetAsync("/api/files/places")).Body).RootElement.GetProperty("places").EnumerateArray().Select(p => p.GetProperty("name").GetString());
        Assert.Contains("Google Drive · ann", names);
        Assert.Contains("Google Drive · work", names);
        async Task<string> ListAsync(string place) => (await h.GetAsync($"/api/files/list?place={place}&path=%2F")).Body;
        Assert.Contains("private.txt", await ListAsync(first)); Assert.DoesNotContain("work.txt", await ListAsync(first));
        Assert.Contains("work.txt", await ListAsync(second)); Assert.DoesNotContain("private.txt", await ListAsync(second));

        // a release holds for the one account it was made for
        await h.ReleaseAsync(h.Admin, second, "/");
        var ai = await h.TokenAsync(h.AdminId);
        Assert.Contains("work words", (await h.CallAsync(ai, "read_file_text", new { place = second, path = "/work.txt" })).Text);
        Assert.Contains("files.not_released", (await h.CallAsync(ai, "read_file_text", new { place = first, path = "/private.txt" })).Text);
        // the bare word means the first account, for the AI too, so it opens nothing that is not released
        Assert.Contains("files.not_released", (await h.CallAsync(ai, "read_file_text", new { place = "drive", path = "/private.txt" })).Text);

        // the page names both, each with its own end; ending the first leaves the second with its release
        var manage = (await h.GetAsync("/drive/connect?manage=1")).Body;
        Assert.Contains("ann@example.com", manage); Assert.Contains("work@example.com", manage); Assert.Contains("Connect another Google account", manage);
        Assert.Equal(HttpStatusCode.SeeOther, (await h.PostFormAsync("/drive/connect", h.Admin, null, ("do", "disconnect"), ("account", w.ConnectionOf(h.AdminId).ToString()))).Status);
        Assert.Equal([second], (await PlacesAsync(w, h.Admin)).Where(FilePlaces.IsDrive));
        Assert.Contains("work words", (await h.CallAsync(ai, "read_file_text", new { place = second, path = "/work.txt" })).Text);
        Assert.Contains("files.drive_connect", await ListAsync(first));
    }

    [Fact]
    public void The_names_of_several_accounts_never_read_the_same()
    {
        static OutsideAccountView A(string label) => new("google", true, label, [], "connected", null, DateTimeOffset.UnixEpoch) { Id = Guid.NewGuid() };
        Assert.Equal(["Google Drive"], DrivePlace.Of([A("ann@example.com")]).Select(p => p.Name));
        Assert.Equal(["Google Drive · ann@example.com", "Google Drive · ann@example.org", "Google Drive · bob"], DrivePlace.Of([A("ann@example.com"), A("ann@example.org"), A("bob@example.com")]).Select(p => p.Name));
    }

    [Fact]
    public void The_provider_is_bases_google_with_the_read_only_scope_alone()
    {
        var provider = Assert.Single(FilesHost.Options.Outside!.Providers);
        Assert.Equal("google", provider.Name);
        Assert.Equal(["https://www.googleapis.com/auth/drive.readonly"], provider.Scopes);
        Assert.Equal("/drive/connect", provider.ReturnPath);
        Assert.Equal("false", provider.AuthorizeParams["include_granted_scopes"]);
        Assert.Null(provider.Problem(development: false));
    }
}
