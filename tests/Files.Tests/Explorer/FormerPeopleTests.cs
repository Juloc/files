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

    [Fact]
    public async Task Kept_files_go_to_Shared_under_the_name_and_a_taken_name_gets_a_number()
    {
        var (h, hook, name) = await StartAsync();
        await using var _ = h;
        Assert.Equal([FormerPeople.Keep, FormerPeople.Delete], hook.Choices(h.MemberId).Select(c => c.Key).ToArray());
        Assert.True(hook.Choices(h.MemberId)[0].IsDefault);
        Directory.CreateDirectory(Path.Combine(h.Shared, FormerPeople.Folder, name));
        await GoAsync(h, hook, FormerPeople.Keep);
        Assert.Equal("one", File.ReadAllText(Path.Combine(h.Shared, FormerPeople.Folder, name + " (2)", "docs", "a.txt")));
        Assert.False(Directory.Exists(Path.Combine(h.Root, "data", "people", h.MemberId.ToString("N"))));
        Assert.Equal(2L, await h.CountAsync("select count(*) from files_audit where action = 'former_keep'"));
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
        await GoAsync(h, hook, FormerPeople.Delete);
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
