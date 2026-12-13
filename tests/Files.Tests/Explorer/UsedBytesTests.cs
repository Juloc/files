using System.Text.Json;

namespace Files.Tests.Explorer;

/// <summary>The used bytes of the own places on the start page (decision 65): the folder is walked, a link is not followed, a huge tree gives "not known". Everything is made up (SEC-06).</summary>
public sealed class UsedBytesTests
{
    [Fact]
    public async Task The_start_page_knows_the_used_bytes_of_mine_and_shared_and_of_no_machine()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "a/one.txt", "12345");
        h.MineFile(h.AdminId, "two.txt", "123");
        h.SharedFile("s.txt", "1234567");
        var drives = JsonDocument.Parse((await h.GetAsync("/api/files/start")).Body).RootElement.GetProperty("drives").EnumerateArray().ToDictionary(d => d.GetProperty("place").GetString()!);
        Assert.Equal(8, drives["mine"].GetProperty("usedBytes").GetInt64());
        Assert.Equal(7, drives["shared"].GetProperty("usedBytes").GetInt64());
        Assert.Equal(JsonValueKind.Null, drives["host1"].GetProperty("usedBytes").ValueKind);
        // another person sees only their own folder's size
        var other = JsonDocument.Parse((await h.GetAsync("/api/files/start", h.Member)).Body).RootElement.GetProperty("drives").EnumerateArray().First(d => d.GetProperty("place").GetString() == "mine");
        Assert.Equal(0, other.GetProperty("usedBytes").GetInt64());
    }

    [Fact]
    public void A_link_inside_a_folder_is_not_followed_by_the_size_walk()
    {
        var dir = Path.Combine(Path.GetTempPath(), "files-size-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "root"));
            Directory.CreateDirectory(Path.Combine(dir, "outside"));
            File.WriteAllText(Path.Combine(dir, "outside", "big.txt"), new string('x', 5000));
            File.WriteAllText(Path.Combine(dir, "root", "own.txt"), "abc");
            Directory.CreateSymbolicLink(Path.Combine(dir, "root", "linkdir"), Path.Combine(dir, "outside"));
            File.CreateSymbolicLink(Path.Combine(dir, "root", "linkfile"), Path.Combine(dir, "outside", "big.txt"));
            Assert.Equal(3, Files.Explorer.FolderSize.Measure(Path.Combine(dir, "root")));
            Assert.Null(Files.Explorer.FolderSize.Measure(Path.Combine(dir, "root", "linkdir")));
            Assert.Equal(0, Files.Explorer.FolderSize.Measure(Path.Combine(dir, "nothing")));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
