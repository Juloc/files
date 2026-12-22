using Base.Core;
using Base.Service;

namespace Files.Explorer;

/// <summary>The state of one of the person's own jobs (copy, move, delete): running, done, failed, cancelled, with the progress. A job of another person is <c>job_not_found</c>.</summary>
[Tool]
public sealed class ReadJob(FileJobs jobs, PlaceAccess access) : Service<Guid, JobView>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ForeignText = true, ReadsOnly = true };

    protected override async ValueTask<Result<JobView>> Run(Call<Guid> c)
    {
        var (job, refused) = await JobSeen.FindAsync(jobs, access, c.Caller, c.In, c.Ct);
        return job is null ? refused! : Of(job);
    }

    internal static JobView Of(FileJob j) => new(j.Id, j.Kind, j.State, j.Error, j.Progress.ItemsDone, j.Progress.ItemsTotal, j.Progress.BytesDone, j.Progress.BytesTotal, j.Progress.Skipped, j.Progress.SkippedExisting, j.Progress.Current,
        j.Result?.Files ?? 0, j.Result?.Directories ?? 0, j.Place, j.Progress.Left);
}

/// <summary>The job of this person that the caller may see: the AI only one whose paths are all released (decision 93).</summary>
internal static class JobSeen
{
    public static async Task<(FileJob? Job, Error? Refused)> FindAsync(FileJobs jobs, PlaceAccess access, Caller caller, Guid id, CancellationToken ct)
    {
        var released = await access.ReleasedAsync(caller, ct);
        if (released is { Any: false }) return (null, FileErrors.Of("not_released"));
        if (jobs.Get(caller.UserId, id) is not { } job) return (null, FileErrors.Of("job_not_found"));
        return released is null || (job.Touches.Count > 0 && job.Touches.All(t => released.Covers(t.Place, t.Path))) ? (job, null) : (null, FileErrors.Of("not_released"));
    }
}

/// <summary>Cancels one of the person's own running jobs; what was already copied stays, the temporary file of the file in progress goes. A job that is not running is <c>job_not_found</c>.</summary>
[Tool]
public sealed class CancelJob(FileJobs jobs, PlaceAccess access) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        var (job, refused) = await JobSeen.FindAsync(jobs, access, c.Caller, c.In, c.Ct);
        if (job is null) return refused!;
        return jobs.Cancel(c.UserId, c.In) ? new None() : FileErrors.Of("job_not_found");
    }
}
