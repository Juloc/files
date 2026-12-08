using Base.Core;
using Base.Service;

namespace Files.Explorer;

/// <summary>The state of one of the person's own jobs (copy, move, delete): running, done, failed, cancelled, with the progress. A job of another person is <c>job_not_found</c>.</summary>
[NoTool("the explorer is the person's own window on machines, not a tool (decision 9)")]
public sealed class ReadJob(FileJobs jobs) : Service<Guid, JobView>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override ValueTask<Result<JobView>> Run(Call<Guid> c) =>
        ValueTask.FromResult<Result<JobView>>(jobs.Get(c.UserId, c.In) is { } j ? Of(j) : FileErrors.Of("job_not_found"));

    internal static JobView Of(FileJob j) => new(j.Id, j.Kind, j.State, j.Error, j.Progress.ItemsDone, j.Progress.ItemsTotal, j.Progress.BytesDone, j.Progress.BytesTotal, j.Progress.Skipped, j.Progress.SkippedExisting, j.Progress.Current,
        j.Result?.Files ?? 0, j.Result?.Directories ?? 0, j.Place);
}

/// <summary>Cancels one of the person's own running jobs; what was already copied stays, the temporary file of the file in progress goes. A job that is not running is <c>job_not_found</c>.</summary>
[NoTool("the explorer is the person's own window on machines, not a tool (decision 9)")]
public sealed class CancelJob(FileJobs jobs) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override ValueTask<Result<None>> Run(Call<Guid> c) =>
        ValueTask.FromResult<Result<None>>(jobs.Cancel(c.UserId, c.In) ? new None() : FileErrors.Of("job_not_found"));
}
