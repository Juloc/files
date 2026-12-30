using Base.Accounts;
using Base.Data;
using Base.Service;
using Files.Explorer;
using Files.Links;
using Files.Tests.Explorer;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests;

/// <summary>A person whose access ends (C-32) keeps no share link and no running job. Every value is made up.</summary>
public sealed class AccessEndingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> LinkAsync(ExplorerHost h, Guid person)
    {
        var (token, hash) = FileRules.NewToken();
        var now = DateTimeOffset.UtcNow;
        Assert.True(await LinkStore.AddAsync(h.Kit.Data, person, "mine", "/a.txt", Guid.NewGuid(), hash, 1, now, now, now.AddDays(1), Ct));
        return token;
    }

    [Fact]
    public async Task The_links_and_running_jobs_of_a_person_end_with_the_access()
    {
        await using var h = await ExplorerHost.StartAsync();
        var mine = await LinkAsync(h, h.MemberId);
        var other = await LinkAsync(h, h.AdminId);
        var jobs = h.Kit.App.Services.GetRequiredService<FileJobs>();
        var job = jobs.Start(h.MemberId, "copy", "a → b", (_, ct) => Task.Delay(Timeout.Infinite, ct))!;

        var data = h.Kit.App.Services.GetRequiredService<DataSources>();
        await using (var tx = await SqlTx.BeginAsync(data.Write, Ct))
        {
            foreach (var hook in h.Kit.App.Services.GetServices<IAccessEnding>()) await hook.EndAsync(tx, h.MemberId, Ct);
            await tx.CommitAsync(Ct);
        }

        Assert.Null(await LinkStore.FindAsync(h.Kit.Data, mine, DateTimeOffset.UtcNow, Ct));
        Assert.NotNull(await LinkStore.FindAsync(h.Kit.Data, other, DateTimeOffset.UtcNow, Ct));
        for (var i = 0; i < 100 && job.State == "running"; i++) await Task.Delay(50, Ct);
        Assert.Equal("cancelled", job.State);
    }

    [Fact]
    public async Task A_link_opens_nothing_while_the_access_of_its_maker_does_not_hold()
    {
        await using var h = await ExplorerHost.StartAsync();
        var token = await LinkAsync(h, h.MemberId);
        await h.Kit.Data.ExecAsync("update users set hub_ended_at = now() where id = $1", Ct, h.MemberId);
        Assert.Null(await LinkStore.FindAsync(h.Kit.Data, token, DateTimeOffset.UtcNow, Ct));
    }
}
