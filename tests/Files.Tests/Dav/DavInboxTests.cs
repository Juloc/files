using System.Net;
using System.Text;
using Base.Data;
using Base.Web.Settings;
using Files.Dav;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Dav;

/// <summary>"Send to" (<c>PUT /dav/inbox/&lt;name&gt;</c>) and the two folders of the drive under their German names.</summary>
public sealed class DavInboxTests
{
    private const string Inbox = "/dav/inbox/";

    private static Task<DavKit> StartAsync(double quiet = 1) => DavKit.StartAsync(s => s.AddSingleton(new InboxTimes { Quiet = TimeSpan.FromSeconds(quiet) }));

    private static Task Language(DavKit k, Guid person, string language) =>
        k.H.Kit.App.Services.GetRequiredService<SettingsStore>().SetAsync(person, "lang", "\"" + language + "\"", CancellationToken.None);

    private static Task<long> Told(DavKit k, Guid person) => k.H.CountAsync("select count(*) from notifications where user_id = $1 and kind = 'files.inbox'", person);

    private static async Task<(string Title, string Body, string Link)> NoticeAsync(DavKit k, Guid person)
    {
        for (var i = 0; i < 100 && await Told(k, person) == 0; i++) await Task.Delay(100);
        var rows = await k.H.Kit.Data.QueryAsync("select title, body, link from notifications where user_id = $1 and kind = 'files.inbox'", static r => (r.GetString(0), r.GetString(1), r.GetString(2)), CancellationToken.None, person);
        return Assert.Single(rows);
    }

    [Fact]
    public async Task A_sent_file_lands_in_the_inbox_and_nothing_is_overwritten()
    {
        await using var k = await StartAsync(quiet: 60);
        await Language(k, k.PersonA, "de");
        var first = await k.Put(Inbox + "Bericht%20%C3%BCber%20%22x%22.txt", k.A, "one");
        DavKit.Status(HttpStatusCode.Created, first);
        Assert.Equal("Bericht über \"x\".txt", first.Body);
        var second = await k.Put(Inbox + "Bericht%20%C3%BCber%20%22x%22.txt", k.A, "two");
        Assert.Equal("Bericht über \"x\" (2).txt", second.Body);
        Assert.Equal("one", File.ReadAllText(k.MineA("Eingang/Bericht über \"x\".txt")));
        Assert.Equal("two", File.ReadAllText(k.MineA("Eingang/Bericht über \"x\" (2).txt")));
        Assert.Empty(k.TempFiles());

        // the name of the folder is chosen once and stays, whatever the language becomes
        await Language(k, k.PersonA, "en");
        DavKit.Status(HttpStatusCode.Created, await k.Put(Inbox + "a.txt", k.A, "x"));
        Assert.True(File.Exists(k.MineA("Eingang/a.txt")));
        // gone folder: made again under the same name
        Directory.Delete(k.MineA("Eingang"), recursive: true);
        DavKit.Status(HttpStatusCode.Created, await k.Put(Inbox + "a.txt", k.A, "x"));
        Assert.True(File.Exists(k.MineA("Eingang/a.txt")));

        await Language(k, k.PersonB, "en");
        DavKit.Status(HttpStatusCode.Created, await k.Put(Inbox + "a.txt", k.B, "b"));
        Assert.Equal("b", File.ReadAllText(k.MineB("Inbox/a.txt")));
    }

    [Fact]
    public async Task A_file_in_the_way_of_the_folder_stays_and_long_names_still_get_a_number()
    {
        await using var k = await StartAsync(quiet: 60);
        await Language(k, k.PersonA, "en");
        k.H.MineFile(k.PersonA, "Inbox", "my own file");
        var longName = new string('ä', 125) + ".txt";          // 254 bytes: with " (2)" it would be too long for a file system
        DavKit.Status(HttpStatusCode.Created, await k.Put(Inbox + Uri.EscapeDataString(longName), k.A, "1"));
        var again = await k.Put(Inbox + Uri.EscapeDataString(longName), k.A, "2");
        DavKit.Status(HttpStatusCode.Created, again);
        Assert.EndsWith(" (2).txt", again.Body);
        Assert.True(Encoding.UTF8.GetByteCount(again.Body) <= 255);
        Assert.Equal("my own file", File.ReadAllText(k.MineA("Inbox")));
        Assert.Equal(2, Directory.GetFiles(k.MineA("Inbox (2)")).Length);
    }

    [Fact]
    public async Task Files_that_arrive_at_once_each_keep_their_own_bytes()
    {
        await using var k = await StartAsync(quiet: 60);
        await Language(k, k.PersonA, "en");
        var sent = await Task.WhenAll(Enumerable.Range(1, 6).Select(i => k.Put(Inbox + "same.txt", k.A, "body " + i)));
        var done = sent.Where(r => r.Status == HttpStatusCode.Created).ToList();
        // at most three transfers at once per person (then 503, the sender tries again)
        Assert.All(sent, r => Assert.Contains(r.Status, new[] { HttpStatusCode.Created, HttpStatusCode.ServiceUnavailable, HttpStatusCode.Conflict }));
        Assert.Equal(done.Count, done.Select(r => r.Body).Distinct().Count());
        Assert.Equal(done.Count, Directory.GetFiles(k.MineA("Inbox")).Length);
    }

    [Fact]
    public async Task One_word_for_files_that_come_together_with_a_way_to_them()
    {
        await using var k = await StartAsync();
        await Language(k, k.PersonA, "de");
        await Language(k, k.PersonB, "en");
        foreach (var name in new[] { "a.txt", "b.txt", "c.txt" }) DavKit.Status(HttpStatusCode.Created, await k.Put(Inbox + name, k.A, "x"));
        DavKit.Status(HttpStatusCode.Created, await k.Put(Inbox + "one%20..%20%23.pdf", k.B, "x"));
        var many = await NoticeAsync(k, k.PersonA);
        Assert.Equal(("3 Dateien angekommen", "a.txt\nb.txt\nc.txt", "/files?place=mine&path=%2FEingang"), many);
        var one = await NoticeAsync(k, k.PersonB);
        Assert.Equal(("A file arrived", "one .. #.pdf", "/files/entry?place=mine&path=%2FInbox%2Fone%20..%20%23.pdf"), one);
        await Task.Delay(1500);
        Assert.Equal(1, await Told(k, k.PersonA));
    }

    [Fact]
    public async Task Only_a_live_drive_key_and_a_plain_name_put_something_there()
    {
        await using var k = await StartAsync();
        DavKit.Status(HttpStatusCode.Unauthorized, await k.Send("PUT", Inbox + "a.txt", null, [1]));
        DavKit.Status(HttpStatusCode.Unauthorized, await k.Send("PUT", Inbox + "a.txt", "made-up-key", [1]));
        DavKit.Status(HttpStatusCode.Unauthorized, await k.Send("PUT", Inbox + "a.txt", await k.KeyAsync(k.PersonA, scope: "tools"), [1]));
        DavKit.Status(HttpStatusCode.Forbidden, await k.Send("PUT", Inbox + "a.txt", await k.KeyAsync(k.PersonA, readOnly: true), [1]));
        DavKit.Status(HttpStatusCode.Forbidden, await k.Put(Inbox + ".bashrc", k.A, "x"));
        DavKit.Status(HttpStatusCode.BadRequest, await k.Put(Inbox + "a%0Ab", k.A, "x"));
        Assert.Equal(400, (await k.Raw("PUT", "/dav/inbox/%2e%2e", k.A, new MemoryStream([1]), 1)).Status);
        Assert.Equal(400, (await k.Raw("PUT", "/dav/inbox/a%2Fb", k.A, new MemoryStream([1]), 1)).Status);
        DavKit.Status(HttpStatusCode.BadRequest, await k.Put(Inbox + "a.txt", k.A, "x", ("Content-Range", "bytes 0-0/4")));
        Assert.False(Directory.Exists(k.H.Mine(k.PersonA)) && Directory.EnumerateFileSystemEntries(k.H.Mine(k.PersonA)).Any());
        // the inbox is no folder of the drive
        DavKit.Status(HttpStatusCode.NotFound, await k.Send("PROPFIND", "/dav/inbox", k.A, null, ("Depth", "1")));
        DavKit.Status(HttpStatusCode.NotFound, await k.Send("GET", Inbox + "a.txt", k.A));
        var root = await k.Send("PROPFIND", "/dav/", k.A, null, ("Depth", "1"));
        Assert.DoesNotContain("inbox", root.Body, StringComparison.OrdinalIgnoreCase);
        await Task.Delay(1500);
        Assert.Equal(0, await Told(k, k.PersonA));
    }

    [Fact]
    public async Task A_link_named_like_the_inbox_that_leads_outside_is_left_alone()
    {
        await using var k = await StartAsync(quiet: 60);
        await Language(k, k.PersonA, "en");
        var outside = Path.Combine(k.H.Root, "outside");
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(k.H.Mine(k.PersonA));
        Directory.CreateSymbolicLink(k.MineA("Inbox"), outside);
        DavKit.Status(HttpStatusCode.Created, await k.Put(Inbox + "a.txt", k.A, "x"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
        Assert.Equal("x", File.ReadAllText(k.MineA("Inbox (2)/a.txt")));
    }

    [Fact]
    public async Task A_lock_of_another_computer_keeps_the_inbox_shut()
    {
        await using var k = await StartAsync(quiet: 60);
        await Language(k, k.PersonA, "en");
        DavKit.Status(HttpStatusCode.Created, await k.Put(Inbox + "first.txt", k.A, "x"));
        DavKit.Status(HttpStatusCode.OK, await k.Lock("/dav/My%20files/Inbox", k.A));
        var other = await k.KeyAsync(k.PersonA);
        DavKit.Status((HttpStatusCode)423, await k.Put(Inbox + "a.txt", other, "x"));
        Assert.False(File.Exists(k.MineA("Inbox/a.txt")));
        DavKit.Status(HttpStatusCode.Created, await k.Put(Inbox + "a.txt", k.A, "x"));          // the holder itself
    }

    [Fact]
    public async Task A_slow_upload_does_not_hold_the_word_back_beyond_the_longest_time()
    {
        await using var k = await DavKit.StartAsync(s => s.AddSingleton(new InboxTimes { Quiet = TimeSpan.FromMilliseconds(200), Longest = TimeSpan.FromSeconds(1) }));
        await Language(k, k.PersonA, "en");
        Assert.Equal(TimeSpan.FromMinutes(2), new InboxTimes().Longest);
        var notice = k.H.Kit.App.Services.GetRequiredService<InboxNotice>();
        notice.Begin(k.PersonA);          // one that goes on and on
        for (var i = 1; i <= 7; i++) { notice.Begin(k.PersonA); notice.End(k.PersonA, $"/Inbox/f{i}.txt"); }
        var early = await NoticeAsync(k, k.PersonA);
        Assert.Equal(("7 files arrived", "f1.txt\nf2.txt\nf3.txt\nf4.txt\nf5.txt\n…", "/files?place=mine&path=%2FInbox"), early);

        // the slow one arrives: the same notification, now with all of them; a later batch takes its place too
        notice.End(k.PersonA, "/Inbox/slow.bin");
        await Until(async () => (await NoticeAsync(k, k.PersonA)).Title == "8 files arrived");
        notice.Begin(k.PersonA);
        notice.End(k.PersonA, "/Inbox/later.txt");
        await Until(async () => (await NoticeAsync(k, k.PersonA)).Title == "A file arrived");
        Assert.Equal(1, await Told(k, k.PersonA));
    }

    private static async Task Until(Func<Task<bool>> done)
    {
        for (var i = 0; i < 100 && !await done(); i++) await Task.Delay(100);
        Assert.True(await done());
    }

    [Fact]
    public async Task The_folders_are_the_words_of_the_app()
    {
        await using var k = await StartAsync(quiet: 60);
        var texts = k.H.Kit.App.Services.GetRequiredService<Base.Ui.TextCatalog>();
        var folders = k.H.Kit.App.Services.GetRequiredService<DavFolders>();
        foreach (var language in new[] { "de", "en" })
            Assert.Equal((Base.Web.Notifications.PersonTexts.Plain(texts.For(language), "files.place_mine"), Base.Web.Notifications.PersonTexts.Plain(texts.For(language), "files.place_shared")), folders.In(language));
        Assert.Equal(("Meine Dateien", "Geteilt"), folders.In("de"));
    }

    [Fact]
    public async Task The_two_folders_are_named_in_the_persons_language_and_both_names_are_addresses()
    {
        await using var k = await StartAsync(quiet: 60);
        await Language(k, k.PersonA, "de");
        await Language(k, k.PersonB, "en");
        k.H.MineFile(k.PersonA, "a.txt", "mine");
        k.H.SharedFile("s.txt", "all");
        var german = await k.Send("PROPFIND", "/dav/", k.A, null, ("Depth", "1"));
        Assert.Contains("/dav/Meine%20Dateien/", german.Body);
        Assert.Contains("<D:displayname>Geteilt</D:displayname>", german.Body);
        Assert.DoesNotContain("My%20files", german.Body);
        var english = await k.Send("PROPFIND", "/dav/", k.B, null, ("Depth", "1"));
        Assert.Contains("/dav/My%20files/", english.Body);
        Assert.Contains("/dav/Shared/", english.Body);
        foreach (var path in new[] { "/dav/Meine%20Dateien/", "/dav/My%20files/" })
        {
            var listed = await k.Send("PROPFIND", path, k.A, null, ("Depth", "1"));
            DavKit.Status((HttpStatusCode)207, listed);
            Assert.Contains(path + "a.txt", listed.Body);          // the answer speaks of the folder as it was asked
        }
        DavKit.Status(HttpStatusCode.OK, await k.Send("GET", "/dav/Geteilt/s.txt", k.A));
        DavKit.Status(HttpStatusCode.OK, await k.Send("GET", "/dav/Shared/s.txt", k.A));
        DavKit.Status(HttpStatusCode.Created, await k.Move("/dav/Meine%20Dateien/a.txt", "/dav/Geteilt/a.txt", k.A));
        Assert.Equal("mine", File.ReadAllText(k.Shared("a.txt")));
    }
}
