using System.Diagnostics;
using System.Net;

namespace Files.Tests.Explorer;

/// <summary>
/// Copy, cut and paste (Ctrl+C, X, V and the key "Paste"): the paste is the post of "Copy to" and "Move to" with <c>paste=1</c>, so its rights are theirs; what the server adds is tested here, and the pure part of <c>Taken.js</c> with node. Made-up data (SEC-06).
/// </summary>
public sealed class PasteTests
{
    private static (string, string)[] Paste(string verb, string targetPlace, string targetDir, params string[] paths) =>
        [("do", verb), ("go", "1"), ("paste", "1"), ("target_place", targetPlace), ("target_dir", targetDir), .. paths.Select(p => ("p", p))];

    [Fact]
    public async Task A_paste_leads_to_the_folder_pasted_into_and_a_cut_says_it_is_gone()
    {
        await using var h = await ExplorerHost.StartAsync();
        var a = h.MineFile(h.AdminId, "a.txt", "one");
        h.MineFile(h.AdminId, "sub/x.txt", "x");
        var copied = await h.PostAsync("/files/bulk?place=mine&dir=%2F", h.Admin, Paste("copy", "mine", "/sub", "/a.txt"));
        Assert.Equal("/files?place=mine&path=%2Fsub", copied.Location);
        Assert.True(File.Exists(a) && File.Exists(Path.Combine(h.Mine(h.AdminId), "sub", "a.txt")));

        var moved = await h.PostAsync("/files/bulk?place=mine&dir=%2F", h.Admin, Paste("move", "host1", "/", "/a.txt"));
        Assert.Equal("/files?place=host1&path=%2F&cut=1", moved.Location);
        Assert.False(File.Exists(a));
        Assert.Equal("one", File.ReadAllText(h.HostPath("host1", "a.txt")));
    }

    [Fact]
    public async Task Into_the_same_folder_a_copy_gets_the_next_number_and_a_cut_does_nothing()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "d/a.txt", "one");
        h.MineFile(h.AdminId, "d/f/x.txt", "x");
        var dir = Path.Combine(h.Mine(h.AdminId), "d");
        for (var i = 0; i < 2; i++) await h.PostAsync("/files/bulk?place=mine&dir=%2Fd", h.Admin, Paste("copy", "mine", "/d", "/d/a.txt", "/d/f"));
        Assert.Equal("one", File.ReadAllText(Path.Combine(dir, "a (2).txt")));
        Assert.True(File.Exists(Path.Combine(dir, "a (3).txt")));
        Assert.True(File.Exists(Path.Combine(dir, "f (2)", "x.txt")) && File.Exists(Path.Combine(dir, "f (3)", "x.txt")));

        var cut = await h.PostAsync("/files/bulk?place=mine&dir=%2Fd", h.Admin, Paste("move", "mine", "/d", "/d/a.txt"));
        Assert.Equal("/files?place=mine&path=%2Fd", cut.Location);
        Assert.Contains("files.fx.paste_same", WebUtility.UrlDecode(cut.Headers["Set-Cookie"]));
        Assert.True(File.Exists(Path.Combine(dir, "a.txt")));
    }

    [Fact]
    public async Task A_name_that_exists_is_asked_about_before_anything_is_written()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "a.txt", "new");
        h.MineFile(h.AdminId, "b.txt", "b");
        var old = h.MineFile(h.AdminId, "sub/a.txt", "old");
        var ask = await h.PostAsync("/files/bulk?place=mine&dir=%2F", h.Admin, Paste("move", "mine", "/sub", "/b.txt", "/a.txt"));
        Assert.Equal(HttpStatusCode.OK, ask.Status);
        Assert.Contains("name=\"paste\" value=\"1\"", ask.Body);
        Assert.Contains("name=\"overwrite\"", ask.Body);
        Assert.Equal("old", File.ReadAllText(old));
        Assert.True(File.Exists(Path.Combine(h.Mine(h.AdminId), "b.txt")));

        var yes = await h.PostAsync("/files/bulk?place=mine&dir=%2F", h.Admin, [.. Paste("move", "mine", "/sub", "/b.txt", "/a.txt"), ("overwrite", "1")]);
        Assert.Equal("/files?place=mine&path=%2Fsub&cut=1", yes.Location);
        Assert.Equal("new", File.ReadAllText(old));
    }

    [Fact]
    public async Task A_paste_has_the_rights_of_move_to_and_only_a_folder_that_may_be_written_has_the_key()
    {
        await using var h = await ExplorerHost.StartAsync();
        var a = h.MineFile(h.AdminId, "a.txt", "one");
        h.HostFile("host1", "x.txt", "x");
        h.Hosts.ReadOnly.Add("host1");
        var there = await h.PostAsync("/files/bulk?place=mine&dir=%2F", h.Admin, Paste("copy", "host1", "/", "/a.txt"));
        Assert.Equal(HttpStatusCode.OK, there.Status);
        Assert.False(File.Exists(h.HostPath("host1", "a.txt")));
        var page = (await h.GetAsync("/files?place=host1", h.Admin)).Body;
        Assert.DoesNotContain("href=\"#paste\"", page);
        Assert.Contains("data-why=", page);
        Assert.Contains("href=\"#paste\"", (await h.GetAsync("/files?place=mine", h.Admin)).Body);
        // another person's folder is not theirs to take from: the paths stand under the own "mine"
        var theirs = await h.PostAsync("/files/bulk?place=mine&dir=%2F", h.Member, Paste("move", "mine", "/", "/a.txt"));
        Assert.True(File.Exists(a));
        Assert.Empty(Directory.Exists(h.Mine(h.MemberId)) ? Directory.GetFiles(h.Mine(h.MemberId)) : []);
        Assert.NotNull(theirs);
    }

    [Fact]
    public void Taken_keeps_names_for_an_hour_and_for_one_sign_in()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Files.slnx"))) dir = dir.Parent;
        var module = new Uri(Path.Combine(dir!.FullName, "src", "Files", "Pages", "Explorer", "Taken.js")).AbsoluteUri;
        var script = $$"""
            import assert from 'node:assert/strict';
            const { make, read, pathsOf, kindOf } = await import('data:text/javascript,' + encodeURIComponent((await import('node:fs')).readFileSync(new URL('{{module}}'), 'utf8')));
            const e = make({ who: 'w', place: 'mine', dir: '/d', paths: ['/d/a.txt', '/d/sub/b.txt'], cut: true, folders: false }, 1000);
            assert.deepEqual(e.names, ['a.txt', 'sub/b.txt']);
            assert.deepEqual(pathsOf(e), ['/d/a.txt', '/d/sub/b.txt']);
            assert.deepEqual(pathsOf(make({ who: 'w', place: 'mine', dir: '/', paths: ['/a'], cut: false, folders: true }, 1)), ['/a']);
            const text = JSON.stringify(e);
            assert.equal(read(text, 'w', 1000 + 3599999).place, 'mine');
            assert.equal(read(text, 'w', 1000 + 3600000), null);
            assert.equal(read(text, 'other', 1001), null);
            assert.equal(read('{"who":"w","place":"mine","dir":"/","names":[],"at":1}', 'w', 2), null);
            assert.equal(read('not json', 'w', 2), null);
            assert.equal(read(null, 'w', 2), null);
            assert.equal(kindOf(e), 'n');
            """;
        var start = new ProcessStartInfo("node") { RedirectStandardInput = true, RedirectStandardError = true };
        start.ArgumentList.Add("--input-type=module");
        Process node;
        try { node = Process.Start(start)!; }
        catch (System.ComponentModel.Win32Exception) { Assert.Skip("node is not installed"); return; }
        using (node)
        {
            node.StandardInput.Write(script);
            node.StandardInput.Close();
            var error = node.StandardError.ReadToEnd();
            node.WaitForExit();
            Assert.True(node.ExitCode == 0, error);
        }
    }
}
