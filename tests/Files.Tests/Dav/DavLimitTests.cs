using System.Net;
using System.Text;
using Base.Data;
using Files.Explorer;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Dav;

/// <summary>What one computer can cost the server: the answers of PROPFIND, bodies that stall, how many run at once, and the history.</summary>
public sealed class DavLimitTests
{
    [Fact]
    public async Task The_length_of_the_asked_names_counts_as_it_is_written()
    {
        await using var k = await DavKit.StartAsync();
        // 1000 characters as a name, 5000 as they are written into every entry of the answer
        var body = "<propfind xmlns=\"DAV:\"><prop><a xmlns=\"urn:" + string.Concat(Enumerable.Repeat("&amp;", 1000)) + "\"/></prop></propfind>";
        DavKit.Status(HttpStatusCode.BadRequest, await k.Send("PROPFIND", "/dav/", k.A, Encoding.UTF8.GetBytes(body), ("Depth", "0")));
    }

    [Fact]
    public async Task A_person_has_three_listings_at_once_and_a_stalled_body_ends_by_itself()
    {
        await using var k = await DavKit.StartAsync();
        var bodies = Enumerable.Range(0, 3).Select(_ => new DavKit.Paused("<propfind xmlns=\"DAV:\"><allprop/></propfind>"u8.ToArray())).ToArray();
        var waiting = bodies.Select(b => k.Raw("PROPFIND", "/dav/", k.A, b, null, ("Depth", "0"))).ToArray();
        foreach (var b in bodies) await b.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(20));
        DavKit.Status(HttpStatusCode.ServiceUnavailable, await k.Send("PROPFIND", "/dav/", k.A, null, ("Depth", "0")));
        DavKit.Status(HttpStatusCode.MultiStatus, await k.Send("PROPFIND", "/dav/", k.B, null, ("Depth", "0")));
        // none of them is ever finished by the client
        foreach (var w in waiting) Assert.Equal(408, (await w.WaitAsync(TimeSpan.FromSeconds(40))).Status);
        DavKit.Status(HttpStatusCode.MultiStatus, await k.Send("PROPFIND", "/dav/", k.A, null, ("Depth", "0")));
    }

    [Fact]
    public async Task Copies_count_with_the_browsers_in_the_same_minute()
    {
        await using var k = await DavKit.StartAsync();
        k.H.MineFile(k.PersonA, "a.txt", "a");
        // 120 a minute; the clock may step into the next minute once while this runs (it takes seconds), so the refusal comes after 240 at the latest
        var answers = new List<int>();
        for (var i = 0; i < 245 && !answers.Contains(429); i++) answers.Add((int)(await k.Copy("/dav/My%20files/a.txt", $"/dav/My%20files/c{i}.txt", k.A)).Status);
        Assert.Contains(429, answers);
        Assert.InRange(answers.Count(s => s == 201), 1, 240);
    }

    [Fact]
    public async Task The_history_says_that_it_came_through_the_drive_and_from_which_computer()
    {
        await using var k = await DavKit.StartAsync();
        DavKit.Status(HttpStatusCode.Created, await k.Put("/dav/My%20files/a.txt", k.A, "a"));
        DavKit.Status(HttpStatusCode.NoContent, await k.Send("DELETE", "/dav/My%20files/a.txt", k.A));
        DavKit.Status(HttpStatusCode.Created, await k.Put("/dav/inbox/sent.txt", k.A, "sent"));
        Assert.Equal(0, await k.H.CountAsync("select count(*) from files_audit where user_id = $1 and via is distinct from 'test computer'", k.PersonA));
        DavKit.Status(HttpStatusCode.OK, await k.H.UploadAsync("mine", "/", "browser.txt", [1]));
        Assert.Equal(2, await k.H.CountAsync("select count(*) from files_audit where user_id = $1 and via is null", k.PersonA));
        var page = await k.H.GetAsync("/files/history");
        Assert.Contains("test computer", page.Body);
    }

    [Fact]
    public async Task New_uploads_never_push_deletions_moves_and_replacements_out_of_the_history()
    {
        await using var k = await DavKit.StartAsync();
        var audit = k.H.Kit.App.Services.GetRequiredService<FileAudit>();
        foreach (var (action, detail) in new (string, string?)[] { ("delete", "trash"), ("rename", null), ("upload", "overwrite") })
            await audit.AddAsync(k.PersonA, "mine", "My files", action, "/old", "ok", detail);
        await k.H.Kit.Data.ExecAsync("insert into files_audit (at, user_id, place_id, place_name, action, path, result) select now(), $1, 'mine', 'My files', 'upload', '/n' || g, 'ok' from generate_series(1, $2) g", CancellationToken.None, k.PersonA, FileAudit.KeepPerUser);
        await audit.AddAsync(k.PersonA, "mine", "My files", "upload", "/last", "ok");
        Assert.Equal(3, await k.H.CountAsync("select count(*) from files_audit where user_id = $1 and path = '/old'", k.PersonA));
        Assert.Equal(FileAudit.KeepPerUser, (int)await k.H.CountAsync("select count(*) from files_audit where user_id = $1 and path <> '/old'", k.PersonA));
    }
}
