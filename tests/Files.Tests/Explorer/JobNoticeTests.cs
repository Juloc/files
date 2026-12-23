using Base.Data;
using Files.Explorer;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Explorer;

/// <summary>The notice when a large job of the explorer ends (decision 124).</summary>
public sealed class JobNoticeTests
{
    [Theory]
    [InlineData("done", 30, true)]
    [InlineData("done", 29, false)]
    [InlineData("failed", 10, true)]
    [InlineData("failed", 9, false)]
    [InlineData("cancelled", 500, false)]
    public void Only_a_long_job_is_told_and_never_a_cancelled_one(string outcome, int seconds, bool told) => Assert.Equal(told, JobNotice.Wants(outcome, TimeSpan.FromSeconds(seconds)));

    [Fact]
    public async Task A_long_job_tells_its_person_alone_in_their_language()
    {
        await using var h = await ExplorerHost.StartAsync();
        var notice = h.Kit.App.Services.GetRequiredService<JobNotice>();
        await h.Kit.Data.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'lang', '\"de\"'::jsonb) on conflict (user_id, key) do update set value = excluded.value", CancellationToken.None, h.AdminId);
        FileJob Job(string kind, string outcome, int seconds) => new(Guid.NewGuid(), h.AdminId, kind, "My files \u2192 NAS", DateTimeOffset.UnixEpoch) { Finished = DateTimeOffset.UnixEpoch.AddSeconds(seconds), Outcome = outcome };
        var copied = Job("copy", "done", 95);
        copied.Result = new TransferResult(12, 3, 0, 0);
        await notice.TellAsync(copied);
        await notice.TellAsync(Job("copy", "done", 5));
        var one = Job("delete", "done", 40);
        one.Result = new TransferResult(1, 0, 0, 0);
        await notice.TellAsync(one);
        var failed = Job("move", "failed", 20);
        failed.Error = "connection_lost";
        await notice.TellAsync(failed);
        var told = await h.Kit.Data.QueryAsync("select title, body, level from notifications where user_id = $1 order by id", static r => (Title: r.GetString(0), Body: r.GetString(1), Level: r.GetString(2)), CancellationToken.None, h.AdminId);
        Assert.Equal(3, told.Count);
        Assert.Equal(("Kopieren: fertig", "Meine Dateien \u2192 NAS · 12 Dateien · 3 Ordner", "ok"), told[0]);
        Assert.Equal(("L\u00f6schen: fertig", "Meine Dateien \u2192 NAS · 1 Datei"), (told[1].Title, told[1].Body));
        Assert.Equal(("Verschieben: fehlgeschlagen", "danger"), (told[2].Title, told[2].Level));
        Assert.Equal(0L, await h.CountAsync("select count(*) from notifications where user_id <> $1", h.AdminId));
    }
}
