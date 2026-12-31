using System.Net;
using System.Text.RegularExpressions;

namespace Files.Tests.Explorer;

/// <summary>The explorer is plain pages (decision 144): every folder, sort, page and view is a link the server answers, the acts are forms, and no script draws the list. Everything is made up (SEC-06).</summary>
public sealed class ExplorerPageTests
{
    private static string[] Names(ExplorerHost.R page) => [.. Regex.Matches(page.Body, "<span class=\"fname-text\">([^<]*)</span>").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value))];

    [Fact]
    public async Task Folders_the_way_back_the_sort_and_the_pages_of_a_long_folder_are_plain_links()
    {
        await using var h = await ExplorerHost.StartAsync();
        for (var i = 1; i <= 101; i++) h.MineFile(h.AdminId, $"docs/f{i}.txt", new string('x', i));
        h.MineFile(h.AdminId, "docs/sub/a.txt", "a");
        h.HostFile("host1", ".secret", "s");          // only a machine has hidden names; an own place never lists them
        const string folder = "/files?place=mine&path=%2Fdocs";

        var first = await h.GetAsync(folder);
        Assert.Contains("href=\"/files?place=mine&amp;path=%2F\"", first.Body);          // the way back
        Assert.Contains("href=\"/files?place=mine&amp;path=%2Fdocs%2Fsub\"", first.Body);
        Assert.Contains("sort=size", first.Body);
        Assert.Contains("page=2", first.Body);
        Assert.Equal(["sub", "f1.txt", "f2.txt"], Names(first).Take(3));          // folders first, then natural order
        Assert.Equal(["f100.txt", "f101.txt"], Names(await h.GetAsync(folder + "&page=2")));

        Assert.Equal(["sub", "f101.txt"], Names(await h.GetAsync(folder + "&sort=size&dir=desc")).Take(2));
        Assert.Equal(["sub", "f101.txt"], Names(await h.GetAsync(folder)).Take(2));          // the account keeps the order (decision 116)
        Assert.DoesNotContain(".secret", Names(await h.GetAsync("/files?place=host1")));
        Assert.Contains(".secret", Names(await h.GetAsync("/files?place=host1&hidden=1")));
        Assert.Contains("fgrid", (await h.GetAsync(folder + "&as=tiles")).Body);
    }

    [Fact]
    public async Task The_side_list_unfolds_the_way_and_the_folders_of_the_open_one()
    {
        await using var h = await ExplorerHost.StartAsync();
        for (var i = 1; i <= 41; i++) h.MineFile(h.AdminId, $"a/b/sub{i}/x.txt", "x");
        h.MineFile(h.AdminId, "a/other/x.txt", "x");
        string Tree(string body) => body[body.IndexOf("id=\"fx-side\"", StringComparison.Ordinal)..body.IndexOf("view=trash", StringComparison.Ordinal)];

        var side = Tree((await h.GetAsync("/files?place=mine&path=%2Fa%2Fb")).Body);
        Assert.Contains("path=%2Fa\"", side);                        // the way, by name only
        Assert.DoesNotContain("path=%2Fa%2Fother", side);           // a level above is not listed
        Assert.Equal(40, Regex.Matches(side, "path=%2Fa%2Fb%2Fsub[0-9]+\"").Count);
        Assert.DoesNotContain("sub41\"", side);
        Assert.Contains("aria-current=\"page\"", side);
        Assert.Equal(2, Regex.Matches(side, "href=\"[^\"]*path=%2Fa%2Fb\"").Count);   // its own line and "show all"
    }

    [Fact]
    public async Task A_row_deletes_into_the_bin_at_once_and_undo_brings_it_back_to_its_folder()
    {
        await using var h = await ExplorerHost.StartAsync();
        var file = h.MineFile(h.AdminId, "docs/a.txt", "one");
        var deleted = await h.PostAsync("/files/bulk?place=mine&dir=%2Fdocs", h.Admin, ("one", "delete:/docs/a.txt"));
        Assert.Equal("/files?place=mine&path=%2Fdocs", deleted.Location);
        Assert.False(File.Exists(file));
        var hint = WebUtility.UrlDecode(deleted.Headers["Set-Cookie"]);
        var batch = Regex.Match(hint, "batch=([0-9a-f-]{36})").Groups[1].Value;
        // another person's "Undo" of this batch brings nothing back
        await h.PostAsync("/files?do=undo&batch=" + batch, h.Member);
        Assert.False(File.Exists(file));
        var back = await h.PostAsync("/files?do=undo&batch=" + batch, h.Admin);
        Assert.Equal("/files?place=mine&path=%2Fdocs", back.Location);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task The_start_page_the_bin_and_the_links_are_addresses_and_the_picker_walks_folders_by_buttons()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "target/deeper/x.txt", "x");
        h.MineFile(h.AdminId, "a.txt", "one");
        var start = await h.GetAsync("/files");
        Assert.Contains("href=\"/files?place=mine\"", start.Body);
        Assert.Contains("href=\"/files?view=trash\"", start.Body);
        Assert.Equal(HttpStatusCode.OK, (await h.GetAsync("/files?view=trash")).Status);
        Assert.Equal(HttpStatusCode.OK, (await h.GetAsync("/files?view=links")).Status);

        var ask = await h.PostAsync("/files/bulk?place=mine&dir=%2F", h.Admin, ("do", "move"), ("p", "/a.txt"));
        Assert.Contains("name=\"into\" value=\"/target\"", ask.Body);
        var inside = await h.PostAsync("/files/bulk?place=mine&dir=%2F", h.Admin, ("do", "move"), ("p", "/a.txt"), ("target_place", "mine"), ("target_dir", "/"), ("into", "/target"));
        Assert.Contains("name=\"into\" value=\"/target/deeper\"", inside.Body);
        var moved = await h.PostAsync("/files/bulk?place=mine&dir=%2F", h.Admin, ("do", "move"), ("p", "/a.txt"), ("target_place", "mine"), ("target_dir", "/target"), ("go", "1"));
        Assert.Equal("/files?place=mine&path=%2F", moved.Location);
        Assert.True(File.Exists(Path.Combine(h.Mine(h.AdminId), "target", "a.txt")));
    }
}
