using Base.Data;
using Files.Explorer;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Explorer;

/// <summary>A job of the AI reads the releases again at every step and carries none (decision 97). Made-up names (SEC-06).</summary>
public sealed class ToolJobTests
{
    private static async Task<(ExplorerHost Host, string Token)> StartAsync()
    {
        var h = await ExplorerHost.StartAsync();
        await h.WriteOnAsync();
        await h.FreeAsync(h.AdminId, "copy", "move");
        foreach (var file in new[] { "open/src/a.txt", "open/src/b.txt", "open/src/c.txt", "open/sub/s.txt", "open/far/f.txt" }) h.HostFile("host1", file, file);
        Directory.CreateDirectory(h.HostPath("host1", "open/dst"));
        Directory.CreateDirectory(h.HostPath("host2", "in"));
        return (h, await h.TokenAsync(h.AdminId));
    }

    private static async Task<FileJob> StartedAsync(ExplorerHost h, string token, string tool, object arguments)
    {
        var r = await h.CallAsync(token, tool, arguments);
        Assert.False(r.Error, r.Text);
        var id = ToolKit.Json(r.Text).GetProperty("job").GetGuid();
        return h.Kit.App.Services.GetRequiredService<FileJobs>().Get(h.AdminId, id)!;
    }

    private static async Task EndedAsync(FileJob job)
    {
        for (var i = 0; i < 200 && !job.Final; i++) await Task.Delay(50);
        Assert.True(job.Final, "the job did not end");
    }

    /// <summary>A copy is held before it reads its first file; <paramref name="meanwhile"/> happens; then it goes on.</summary>
    private static async Task StoppedByAsync(Func<ExplorerHost, Task> meanwhile, string code = "not_released")
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        await h.ReleaseAsync(h.Admin, "host1", "/open");
        await h.QuietAsync(h.AdminId, "host1", "/open");
        var reached = new TaskCompletionSource();
        var go = new TaskCompletionSource();
        h.Hosts.Reading = () => { reached.TrySetResult(); return go.Task; };
        var job = await StartedAsync(h, token, "copy", new { place = "host1", paths = new[] { "/open/src" }, targetDir = "/open/dst" });
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await meanwhile(h);
        go.SetResult();
        await EndedAsync(job);
        Assert.Equal("failed", job.State);
        Assert.Equal(code, job.Error);
        // nothing arrived, and the temporary file of the step that was cut off is gone
        Assert.Empty(Directory.EnumerateFiles(h.HostPath("host1", "open/dst"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public Task Ending_the_release_ends_a_running_job_at_its_next_step() => StoppedByAsync(h => h.ReleaseAsync(h.Admin, "host1", "/open", released: false));

    [Fact]
    public Task Blocking_the_person_ends_a_running_job_at_its_next_step() => StoppedByAsync(h => h.Kit.Data.ExecAsync("update users set state = 'blocked' where id = $1", CancellationToken.None, h.AdminId));

    [Fact]
    public Task Switching_without_asking_off_ends_a_running_job_there_at_its_next_step() => StoppedByAsync(h => h.Kit.Data.ExecAsync("update files_ai_releases set no_ask = false", CancellationToken.None), "asks_there");

    [Fact]
    public async Task A_move_of_the_AI_carries_no_release_and_makes_none()
    {
        var (h, token) = await StartAsync();
        await using var _ = h;
        h.MineFile(h.AdminId, "box/inner/x.txt", "x");
        h.MineFile(h.AdminId, "box/dst/keep.txt", "keep");
        foreach (var (place, path) in new[] { ("host1", "/open"), ("host1", "/open/sub"), ("host1", "/open/far"), ("host2", "/in"), ("mine", "/box"), ("mine", "/box/inner") })
            await h.ReleaseAsync(h.Admin, place, path);
        foreach (var (place, path) in new[] { ("host1", "/open"), ("host2", "/in") }) await h.QuietAsync(h.AdminId, place, path);

        await EndedAsync(await StartedAsync(h, token, "move", new { place = "host1", paths = new[] { "/open/sub" }, targetDir = "/open/dst" }));
        await EndedAsync(await StartedAsync(h, token, "move", new { place = "host1", paths = new[] { "/open/far" }, targetDir = "/in", targetPlace = "host2" }));
        await EndedAsync(await StartedAsync(h, token, "move", new { place = "mine", paths = new[] { "/box/inner" }, targetDir = "/box/dst" }));

        Assert.True(File.Exists(h.HostPath("host1", "open/dst/sub/s.txt")));
        Assert.True(File.Exists(h.HostPath("host2", "in/far/f.txt")));
        Assert.True(File.Exists(Path.Combine(h.Mine(h.AdminId), "box", "dst", "inner", "x.txt")));
        Assert.Equal(["host1:/open", "host2:/in", "mine:/box"], await h.ReleasesAsync(h.Admin));
    }
}
