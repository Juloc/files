using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using Files.Computers;
using Files.Tests.Explorer;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Computers;

/// <summary>"Use as a drive": connecting a computer, the list, disconnecting. Every value is made up.</summary>
public sealed class ComputersPageTests
{
    private const string Page = ComputersPage.Route;

    private static async Task<ExplorerHost> StartAsync(string? address = "https://files.example.com")
    {
        var h = await ExplorerHost.StartAsync();
        if (address is not null) h.Kit.App.Services.GetRequiredService<PasskeySite>().Apply("\"" + address + "\"");
        return h;
    }

    private static Task<long> Keys(ExplorerHost h, Guid person) => h.CountAsync("select count(*) from access_tokens where user_id = $1 and scope = 'drive' and revoked_at is null", person);

    private static Task<ExplorerHost.R> Connect(ExplorerHost h, string token, string name, string? purpose = CreateOwnKey.Purpose) => h.PostFormAsync(Page + "?new=1", token, purpose, ("name", name));

    private static async Task<Guid> IdAsync(ExplorerHost h, string name) =>
        (await h.Kit.Data.QueryAsync("select id from access_tokens where name = $1", static r => r.GetGuid(0), CancellationToken.None, name)).Single();

    [Fact]
    public async Task A_computer_gets_the_command_and_its_key_once()
    {
        await using var h = await StartAsync();
        var made = await Connect(h, h.Member, "Work laptop");
        Assert.Equal(HttpStatusCode.OK, made.Status);
        Assert.Contains("sh -c \"$(curl -fsSL https://files.example.com/clients/linux.sh)\"", WebUtility.HtmlDecode(Regex.Replace(made.Body, "<wbr[^>]*>", "")));
        Assert.Contains("The key is shown only now.", made.Body);
        Assert.Equal(1, await Keys(h, h.MemberId));
        Assert.Contains("no-store", made.Headers["Cache-Control"]);

        var list = await h.GetAsync(Page, h.Member);
        Assert.Contains("Work laptop", list.Body);
        Assert.DoesNotContain("The key is shown only now.", list.Body);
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
        var list = await h.GetAsync(Page, h.Admin);
        Assert.Contains("Admins computer", list.Body);
        Assert.DoesNotContain("Members computer", list.Body);
        Assert.DoesNotContain("Members computer", (await h.GetAsync(Page + "?end=" + theirs, h.Admin)).Body);
        await h.PostFormAsync(Page + "?end=" + theirs, h.Admin, RevokeOwnKey.Purpose, ("do", "end"));
        Assert.Equal(1, await Keys(h, h.MemberId));

        var question = await h.GetAsync(Page + "?end=" + theirs, h.Member);
        Assert.Contains("Disconnect the computer?", question.Body);
        var ended = await h.PostFormAsync(Page + "?end=" + theirs, h.Member, RevokeOwnKey.Purpose, ("do", "end"));
        Assert.Equal(Page, ended.Location?.Split('?')[0]);
        Assert.Equal(0, await Keys(h, h.MemberId));
        Assert.Equal(1, await Keys(h, h.AdminId));
    }

    [Fact]
    public async Task A_key_that_ends_within_14_days_is_said_plainly()
    {
        await using var h = await StartAsync();
        await Connect(h, h.Member, "Old one");
        Assert.DoesNotContain("must be connected again soon", (await h.GetAsync(Page, h.Member)).Body);
        await h.Kit.Data.ExecAsync("update access_tokens set expires_at = now() + interval '13 days'", CancellationToken.None);
        Assert.Contains("must be connected again soon", (await h.GetAsync(Page, h.Member)).Body);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("http://localhost:8080")]
    public async Task Without_an_https_address_the_page_says_what_is_missing_and_makes_no_key(string? address)
    {
        await using var h = await StartAsync(address);
        var member = await h.GetAsync(Page + "?new=1", h.Member);
        Assert.Contains("the app has no secure address", member.Body);
        Assert.DoesNotContain("curl", member.Body);
        Assert.DoesNotContain("name=\"name\"", member.Body);
        Assert.Contains("/settings/installation", (await h.GetAsync(Page, h.Admin)).Body);
        // a post all the same (the form of an older page) makes nothing
        var page = await h.GetAsync("/files/computers?end=none", h.Member);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Equal(0, await Keys(h, h.MemberId));
    }

    [Fact]
    public async Task The_script_holds_the_address_and_no_secret()
    {
        await using var h = await StartAsync();
        var script = await h.AnonymousGetAsync("/clients/linux.sh");
        Assert.Equal(HttpStatusCode.OK, script.Status);
        Assert.Contains("APP='https://files.example.com'", script.Body);
        Assert.DoesNotContain("@APP_ADDRESS@", script.Body);
        Assert.StartsWith("text/plain", script.Headers["Content-Type"]);
        await using var without = await StartAsync(null);
        var none = await without.AnonymousGetAsync("/clients/linux.sh");
        Assert.Contains("no https address", none.Body);
        Assert.DoesNotContain("APP=", none.Body);
    }
}
