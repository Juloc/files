using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using Base.Service;
using Files.Computers;
using Files.Dav;
using Files.Tests.Explorer;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Computers;

/// <summary>"Use as a drive": connecting a computer, the list, disconnecting. Every value is made up.</summary>
public sealed class ComputersPageTests
{
    private const string Page = ComputersPage.Route;

    private const string Stored = "https://files.example.com";

    private static async Task<ExplorerHost> StartAsync(string? address = Stored, string openAt = Stored)
    {
        var h = await ExplorerHost.StartAsync();
        h.Kit.Client.BaseAddress = new Uri(openAt);
        if (address is not null) h.Kit.App.Services.GetRequiredService<PasskeySite>().Apply("\"" + address + "\"");
        return h;
    }

    private static string Cookie(ExplorerHost h, string token) => Cookies.SessionName(new AppId(FilesHost.AppIdValue), https: h.Kit.Client.BaseAddress!.Scheme == "https") + "=" + token;

    private static Task<ExplorerHost.R> GetAsync(ExplorerHost h, string url, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Cookie", Cookie(h, token));
        request.Headers.Add("Accept-Language", "en");
        return h.SendAsync(request);
    }

    /// <summary>The press of a button of the page, as <see cref="ExplorerHost.PostFormAsync"/>, at the address the client is at.</summary>
    private static async Task<ExplorerHost.R> PostAsync(ExplorerHost h, string url, string token, string? purpose, params (string, string)[] fields)
    {
        // the form token of the session: from a page that holds a form
        var page = await GetAsync(h, "/account", token);
        var found = Regex.Match(page.Body, "name=\"_token\"[^>]*value=\"([^\"]*)\"");
        Assert.True(found.Success, "no form token: " + page.Status);
        var all = fields.Append(("_token", WebUtility.HtmlDecode(found.Groups[1].Value)));
        if (purpose is not null) all = all.Append(("_confirms", purpose));
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(all.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))) };
        request.Headers.Add("Cookie", Cookie(h, token));
        request.Headers.Add("Origin", h.Kit.Client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        request.Headers.Add("Accept-Language", "en");
        return await h.SendAsync(request);
    }

    private static Task<long> Keys(ExplorerHost h, Guid person) => h.CountAsync("select count(*) from access_tokens where user_id = $1 and scope = 'drive' and revoked_at is null", person);

    private static Task<ExplorerHost.R> Connect(ExplorerHost h, string token, string name, string? purpose = CreateOwnKey.Purpose) => PostAsync(h, Page + "?new=1", token, purpose, ("name", name));

    private static async Task<Guid> IdAsync(ExplorerHost h, string name) =>
        (await h.Kit.Data.QueryAsync("select id from access_tokens where name = $1", static r => r.GetGuid(0), CancellationToken.None, name)).Single();

    [Fact]
    public async Task A_computer_gets_the_command_and_its_key_once()
    {
        await using var h = await StartAsync();
        var made = await Connect(h, h.Member, "Work laptop");
        Assert.Equal(HttpStatusCode.OK, made.Status);
        var shown = WebUtility.HtmlDecode(Regex.Replace(made.Body, "<wbr[^>]*>", ""));
        Assert.Contains(ClientScripts.LinuxCommand(Stored, withKey: true), shown);
        Assert.EndsWith(" files --key", ClientScripts.LinuxCommand(Stored, withKey: true));
        Assert.Contains("u=https://files.example.com/clients/linux.sh;", shown);
        Assert.Contains("curl -fsS --proto =https", shown);
        Assert.DoesNotContain("curl -fsSL", shown);
        Assert.Contains("Only when the program asks for the key", shown);
        // "Back" must not bring the key up again: the page's script, with the mark it looks for
        Assert.Contains("data-key-once=\"/files/computers\"", made.Body);
        Assert.Contains("ComputersPage.js", made.Body);
        Assert.Contains("The key is shown only now.", made.Body);
        Assert.Equal(1, await Keys(h, h.MemberId));
        Assert.Contains("no-store", made.Headers["Cache-Control"]);

        var list = await GetAsync(h, Page, h.Member);
        Assert.Contains("Work laptop", list.Body);
        Assert.DoesNotContain("The key is shown only now.", list.Body);
    }

    [Fact]
    public async Task The_page_shows_the_one_way_without_a_key_and_the_other_one_behind_a_fold()
    {
        await using var h = await StartAsync();
        var page = await GetAsync(h, Page, h.Member);
        var shown = WebUtility.HtmlDecode(Regex.Replace(page.Body, "<wbr[^>]*>", ""));
        Assert.Contains(ClientScripts.LinuxCommand(Stored), shown);
        Assert.DoesNotContain("--key", shown);
        Assert.Contains("Then allow it here or on your phone", shown);
        Assert.Contains("href=\"/files/computers?new=1\"", page.Body);
        // a page that shows a key never loads itself again
        Assert.Contains("data-computers-look", page.Body);
        Assert.DoesNotContain("data-computers-look", (await Connect(h, h.Member, "Work laptop")).Body);
    }

    [Fact]
    public async Task Without_the_press_nothing_is_made()
    {
        await using var h = await StartAsync();
        var asked = await Connect(h, h.Member, "Work laptop", purpose: null);
        Assert.True(ExplorerHost.IsReally(asked));
        Assert.Equal(0, await Keys(h, h.MemberId));
    }

    [Fact]
    public async Task A_person_sees_and_ends_only_their_own_computers()
    {
        await using var h = await StartAsync();
        await Connect(h, h.Member, "Members computer");
        await Connect(h, h.Admin, "Admins computer");
        var theirs = await IdAsync(h, "Members computer");

        // not even the administrator sees or ends another person's here
        var list = await GetAsync(h, Page, h.Admin);
        Assert.Contains("Admins computer", list.Body);
        Assert.DoesNotContain("Members computer", list.Body);
        Assert.DoesNotContain("Members computer", (await GetAsync(h, Page + "?end=" + theirs, h.Admin)).Body);
        await PostAsync(h, Page + "?end=" + theirs, h.Admin, RevokeOwnKey.Purpose, ("do", "end"));
        Assert.Equal(1, await Keys(h, h.MemberId));

        var question = await GetAsync(h, Page + "?end=" + theirs, h.Member);
        Assert.Contains("Disconnect the computer?", question.Body);
        var ended = await PostAsync(h, Page + "?end=" + theirs, h.Member, RevokeOwnKey.Purpose, ("do", "end"));
        Assert.Equal(Page, ended.Location?.Split('?')[0]);
        Assert.Equal(0, await Keys(h, h.MemberId));
        Assert.Equal(1, await Keys(h, h.AdminId));
    }

    [Fact]
    public async Task A_key_that_ends_within_14_days_is_said_plainly()
    {
        await using var h = await StartAsync();
        await Connect(h, h.Member, "Old one");
        Assert.DoesNotContain("must be connected again soon", (await GetAsync(h, Page, h.Member)).Body);
        await h.Kit.Data.ExecAsync("update access_tokens set expires_at = now() + interval '13 days'", CancellationToken.None);
        Assert.Contains("must be connected again soon", (await GetAsync(h, Page, h.Member)).Body);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("http://localhost:8080")]
    public async Task Without_an_https_address_the_page_says_what_is_missing_and_makes_no_key(string? address)
    {
        await using var h = await StartAsync(address);
        var member = await GetAsync(h, Page + "?new=1", h.Member);
        Assert.Contains("the app has no secure address", member.Body);
        Assert.DoesNotContain("curl", member.Body);
        Assert.DoesNotContain("name=\"name\"", member.Body);
        Assert.Contains("/settings/installation", (await GetAsync(h, Page, h.Admin)).Body);
        // a post all the same (the form of an older page) makes nothing
        var page = await GetAsync(h, "/files/computers?end=none", h.Member);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Equal(0, await Keys(h, h.MemberId));
    }

    [Fact]
    public async Task A_new_computer_is_told_to_the_person()
    {
        await using var h = await StartAsync();
        await Connect(h, h.Member, "Work laptop");
        var told = Assert.Single(await h.Kit.Data.QueryAsync("select title, link from notifications where user_id = $1 and kind = 'files.computer'", static r => (r.GetString(0), r.GetString(1)), CancellationToken.None, h.MemberId));
        // in the person's own language (none set: the app's first)
        Assert.Equal(("Neuer Computer verbunden: Work laptop", Page), told);
        Assert.Equal(0, await h.CountAsync("select count(*) from notifications where user_id = $1", h.AdminId));
    }

    [Theory]
    [InlineData("https://other.example.com")]
    [InlineData("http://localhost")]
    [InlineData("https://files.example.com:8443")]
    public async Task Open_at_another_address_than_the_stored_one_there_is_no_command_and_no_key(string openAt)
    {
        await using var h = await StartAsync(openAt: openAt);
        var page = await GetAsync(h, Page + "?new=1", h.Member);
        Assert.Contains("is another one than the one you have it open at", page.Body);
        Assert.DoesNotContain("name=\"name\"", page.Body);
        Assert.DoesNotContain("curl", page.Body);
        var post = await Connect(h, h.Member, "Work laptop");
        Assert.Equal(Page, post.Location);
        Assert.Equal(0, await Keys(h, h.MemberId));
    }

    [Fact]
    public async Task An_address_that_is_no_plain_host_name_makes_no_command()
    {
        await using var h = await StartAsync("https://files_x.example.com", "https://files_x.example.com");
        Assert.Contains("the app has no secure address", (await GetAsync(h, Page, h.Member)).Body);
        Assert.Contains("no https address", (await h.AnonymousGetAsync("/clients/linux.sh")).Body);
    }

    [Fact]
    public async Task The_script_holds_the_address_and_no_secret()
    {
        await using var h = await StartAsync();
        var script = await h.AnonymousGetAsync("/clients/linux.sh");
        Assert.Equal(HttpStatusCode.OK, script.Status);
        Assert.Contains("APP='https://files.example.com'", script.Body);
        Assert.DoesNotContain("@APP_ADDRESS@", script.Body);
        Assert.StartsWith("#!/bin/sh\n", script.Body);
        Assert.EndsWith("\nmain \"$@\"\n", script.Body);
        Assert.StartsWith("text/plain", script.Headers["Content-Type"]);
        await using var without = await StartAsync(null);
        var none = await without.AnonymousGetAsync("/clients/linux.sh");
        Assert.Contains("no https address", none.Body);
        Assert.DoesNotContain("APP=", none.Body);
    }
}
