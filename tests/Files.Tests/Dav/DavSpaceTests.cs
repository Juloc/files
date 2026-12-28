using System.Net;
using System.Text;
using Files.Dav;
using Files.Explorer;
using Files.Tests.Explorer;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Dav;

/// <summary>A reserve stays free on the disk, whoever writes: the drive, the browser's upload, a copy. And an answer of a listing has a largest size.</summary>
public sealed class DavSpaceTests
{
    private const long Gb = 1024L * 1024 * 1024;

    /// <summary>A made-up disk of 1000 GB: its reserve is 50 GB (5 percent, above the 5 GB), and <see cref="Free"/> is what is left.</summary>
    private sealed class FakeDisk : IDiskSpace
    {
        public long Free = 500 * Gb;
        public (long Free, long Total)? Of(string folder) => (Free, 1000 * Gb);
    }

    private static Task<DavKit> StartAsync(FakeDisk disk) => DavKit.StartAsync(more: s => s.AddSingleton<IDiskSpace>(disk));

    [Fact]
    public async Task Nothing_is_written_into_the_reserve()
    {
        var disk = new FakeDisk();
        await using var k = await StartAsync(disk);
        k.H.MineFile(k.PersonA, "a.txt", new string('a', 2000));
        k.H.MineFile(k.PersonA, "box/b.txt", new string('b', 2000));
        disk.Free = 50 * Gb + 1000;          // one thousand bytes above the reserve
        DavKit.Status(HttpStatusCode.Created, await k.Put("/dav/My%20files/small.txt", k.A, "fits"));
        DavKit.Status(HttpStatusCode.InsufficientStorage, await k.Put("/dav/My%20files/a.txt", k.A, new string('x', 2000)));
        DavKit.Status(HttpStatusCode.InsufficientStorage, await k.Copy("/dav/My%20files/a.txt", "/dav/My%20files/c.txt", k.A));
        DavKit.Status(HttpStatusCode.InsufficientStorage, await k.Copy("/dav/My%20files/box", "/dav/Shared/box", k.A));
        DavKit.Status(HttpStatusCode.InsufficientStorage, await k.Move("/dav/My%20files/box", "/dav/Shared/box", k.A));
        // the browser's own ways say the same, in words
        var upload = await k.H.UploadAsync("mine", "/", "u.bin", new byte[2000]);
        DavKit.Status(HttpStatusCode.RequestEntityTooLarge, upload);
        Assert.Contains("files.no_space", upload.Body);
        var job = await k.H.JobEndAsync(await k.H.PostAsync("/files/bulk?place=mine&dir=%2F", k.H.Admin, ("do", "copy_go"), ("p", "/a.txt"), ("target_place", "shared"), ("target_dir", "/")));
        Assert.Contains("not enough free space", job);
        Assert.Equal(new string('a', 2000), File.ReadAllText(k.MineA("a.txt")));
        Assert.False(File.Exists(k.MineA("c.txt")));
        Assert.False(File.Exists(k.MineA("u.bin")));
        Assert.False(File.Exists(k.Shared("a.txt")));
        Assert.False(Directory.Exists(k.Shared("box")));
        Assert.Empty(k.TempFiles());
        // moving within a place and deleting write nothing and still work on a full disk
        disk.Free = 0;
        DavKit.Status(HttpStatusCode.Created, await k.Move("/dav/My%20files/a.txt", "/dav/My%20files/moved.txt", k.A));
        DavKit.Status(HttpStatusCode.NoContent, await k.Send("DELETE", "/dav/My%20files/moved.txt", k.A));
    }

    [Fact]
    public async Task A_body_of_unannounced_length_stops_at_the_reserve()
    {
        var disk = new FakeDisk();
        await using var k = await StartAsync(disk);
        disk.Free = 50 * Gb + 1;
        var (status, _) = await k.Raw("PUT", "/dav/My%20files/a.bin", k.A, new MemoryStream(new byte[1000]), null);
        Assert.Equal(507, status);
        Assert.False(File.Exists(k.MineA("a.bin")));
        Assert.Empty(k.TempFiles());
    }

    [Fact]
    public async Task The_reserve_is_a_setting_like_the_other_limits()
    {
        var disk = new FakeDisk();
        await using var k = await StartAsync(disk);
        disk.Free = 20 * Gb;
        DavKit.Status(HttpStatusCode.InsufficientStorage, await k.Put("/dav/My%20files/a.txt", k.A, "a"));
        var page = await k.H.GetAsync("/files/settings");
        Assert.Contains("name=\"reserve_gb\"", page.Body);
        var saved = await k.H.PostFormAsync("/files/settings", null, null, ("max_mb", "2048"), ("preview_mb", "50"), ("reserve_gb", "10"), ("reserve_percent", "1"));
        DavKit.Status(HttpStatusCode.SeeOther, saved);
        DavKit.Status(HttpStatusCode.Created, await k.Put("/dav/My%20files/a.txt", k.A, "a"));
        Assert.Equal(2, await k.H.CountAsync("select count(*) from instance_settings where key like 'files.reserve%'"));
    }

    [Fact]
    public async Task An_answer_larger_than_the_limit_is_refused_before_its_first_byte()
    {
        await using var k = await DavKit.StartAsync(more: s => s.AddSingleton(new DavLimits { MaxAnswer = 20_000 }));
        for (var i = 0; i < 100; i++) k.H.MineFile(k.PersonA, $"many/{i}.txt", "x");
        var r = await k.Send("PROPFIND", "/dav/My%20files/many/", k.A, null, ("Depth", "1"));
        DavKit.Status(HttpStatusCode.InsufficientStorage, r);
        Assert.Equal("", r.Body);
        DavKit.Status(HttpStatusCode.MultiStatus, await k.Send("PROPFIND", "/dav/My%20files/many/", k.A, null, ("Depth", "0")));
    }
}
