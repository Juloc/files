using Base.Accounts;
using Base.Data;
using Files.Explorer;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Explorer;

/// <summary>What becomes of "My files" when a person is deleted (decisions 66 and 121). Everything is made up (SEC-06).</summary>
public sealed class FormerPeopleTests
{
    private static async Task<(ExplorerHost Host, IPersonDeleting Hook, string Name)> StartAsync(bool files = true)
    {
        var h = await ExplorerHost.StartAsync();
        if (files) h.MineFile(h.MemberId, "docs/a.txt", "one");
        var name = await h.Kit.Data.ScalarAsync<string>("select name from users where id = $1", CancellationToken.None, h.MemberId);
        return (h, h.Kit.App.Services.GetServices<IPersonDeleting>().OfType<FormerPeople>().Single(), name!);
    }

    private static async Task GoAsync(ExplorerHost h, IPersonDeleting hook, string key, bool really = true)
    {
        // as base does it: the question before, the row gone, then the hook
        Assert.Null(await hook.VetoAsync(h.MemberId, new Base.Service.Caller(h.AdminId, "admin", "admin", "en", "auto", null, Guid.NewGuid(), "", false), CancellationToken.None));
        if (really) await h.Kit.Data.ExecAsync("delete from users where id = $1", CancellationToken.None, h.MemberId);
        await hook.OnDeletedAsync(h.MemberId, key, CancellationToken.None);
    }

    private static async Task ToBinAsync(ExplorerHost h, string path)
    {
        Assert.Equal(System.Net.HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/delete", new { place = "mine", paths = new[] { path }, recursive = false }, h.Member)).Status);
        for (var i = 0; i < 100 && await h.CountAsync("select count(*) from files_trash where user_id = $1", h.MemberId) == 0; i++) await Task.Delay(50);
    }

    [Fact]
    public async Task Kept_files_and_the_bin_go_to_the_administrator_alone_and_taken_names_get_a_number()
    {
        var (h, hook, name) = await StartAsync();
        await using var _ = h;
        h.MineFile(h.MemberId, "old.txt", "thrown away");
        await ToBinAsync(h, "/old.txt");
        Assert.Equal([FormerPeople.Keep, FormerPeople.Delete], hook.Choices(h.MemberId).Select(c => c.Key).ToArray());
        Assert.True(hook.Choices(h.MemberId)[0].IsDefault);
        var mine = h.Mine(h.AdminId);
        h.MineFile(h.AdminId, FormerPeople.Folder, "a file with the folder's name");
        Directory.CreateDirectory(Path.Combine(mine, FormerPeople.Folder + " (2)", name));
        await GoAsync(h, hook, FormerPeople.Keep);
        var got = Path.Combine(mine, FormerPeople.Folder + " (2)", name + " (2)");
        Assert.Equal("one", File.ReadAllText(Path.Combine(got, "docs", "a.txt")));
        Assert.Equal("thrown away", File.ReadAllText(Path.Combine(got, FormerPeople.BinFolder, "old.txt")));
        Assert.False(Directory.Exists(Path.Combine(h.Root, "data", "people", h.MemberId.ToString("N"))));
        Assert.False(Directory.Exists(Path.Combine(h.Shared, FormerPeople.Folder)));          // nobody else sees them
        Assert.Equal(0L, await h.CountAsync("select count(*) from files_trash"));
        Assert.Equal(2L, await h.CountAsync("select count(*) from files_audit where action = 'former_keep' and user_id = $1", h.AdminId));
        Assert.Equal(0L, await h.CountAsync("select count(*) from notifications"));
    }

    [Fact]
    public async Task What_could_not_be_moved_is_told_to_the_administrator()
    {
        var (h, hook, _) = await StartAsync();
        await using var host = h;
        // the step cannot be written to the history: nothing is moved, and somebody has to know
        await h.Kit.Data.ExecAsync("alter table files_audit rename to files_audit_away", CancellationToken.None);
        await GoAsync(h, hook, FormerPeople.Keep);
        Assert.True(File.Exists(Path.Combine(h.Root, "data", "people", h.MemberId.ToString("N"), "docs", "a.txt")));
        Assert.Equal(1L, await h.CountAsync("select count(*) from notifications where user_id = $1", h.AdminId));
    }

    [Fact]
    public async Task Deleted_files_are_gone_and_what_a_link_points_to_stays()
    {
        var (h, hook, _) = await StartAsync();
        await using var host = h;
        var outside = Path.Combine(h.Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "k");
        Directory.CreateSymbolicLink(Path.Combine(h.Mine(h.MemberId), "link"), outside);
        h.MineFile(h.AdminId, "mine.txt", "m");
        h.MineFile(h.MemberId, "old.txt", "o");
        await ToBinAsync(h, "/old.txt");
        await GoAsync(h, hook, FormerPeople.Delete);
        Assert.Equal(0L, await h.CountAsync("select count(*) from files_trash"));
        Assert.False(Directory.Exists(Path.Combine(h.Root, "data", "people", h.MemberId.ToString("N"))));
        Assert.True(File.Exists(Path.Combine(outside, "keep.txt")));
        Assert.True(File.Exists(Path.Combine(h.Mine(h.AdminId), "mine.txt")));
    }

    [Fact]
    public async Task A_living_person_and_a_person_without_files_are_left_alone()
    {
        var (h, hook, _) = await StartAsync();
        await using var host = h;
        await GoAsync(h, hook, FormerPeople.Delete, really: false);
        Assert.True(File.Exists(Path.Combine(h.Mine(h.MemberId), "docs", "a.txt")));
        Assert.Empty(hook.Choices(Guid.NewGuid()));
    }
}
