using System.Collections.Concurrent;

namespace Files.Explorer;

/// <summary>A running or finished job of the explorer (copy, move, delete), in memory only. The page asks for its state and can cancel it.</summary>
public sealed class FileJob(Guid id, Guid userId, string kind, string place, DateTimeOffset started)
{
    public Guid Id { get; } = id;
    public Guid UserId { get; } = userId;
    public string Kind { get; } = kind;
    /// <summary>The words for the list ("name" or "source → target").</summary>
    public string Place { get; } = place;
    public DateTimeOffset Started { get; } = started;
    public DateTimeOffset? Finished { get; set; }
    /// <summary>The result (done, failed, cancelled) once the work ends; running before.</summary>
    public volatile string Outcome = "running";
    private volatile bool _settled;
    /// <summary>running, done, failed, cancelled. A job counts as finished only when its entry in the history is written (whoever sees "done" finds it there).</summary>
    public string State => _settled ? Outcome : "running";
    internal void Settle() => _settled = true;
    /// <summary>A short code for failed (see <see cref="FileErrors"/>).</summary>
    public string? Error { get; set; }
    public TransferProgress Progress { get; } = new();
    public TransferResult? Result { get; set; }
    /// <summary>The places and paths the job works on, set when it is started: the AI may only see a job whose paths are all released (decision 93).</summary>
    public IReadOnlyList<(string Place, string Path)> Touches { get; set; } = [];
    internal CancellationTokenSource Cts { get; } = new();
    internal Task? Work { get; set; }
    public bool Final => State != "running";
}

/// <summary>The jobs of every person: at most <c>maxRunning</c> running per person, finished ones stay askable for an hour (decision 2; at most 20). <c>began</c> hears of each when it starts and follows it by itself, <c>ended</c> once it counts as finished (<see cref="JobNotice"/>); neither throws.</summary>
public sealed class FileJobs(TimeProvider time, Func<FileJob, Task>? ended = null, Func<FileJob, Task>? began = null)
{
    public const int MaxRunning = 2;
    private readonly ConcurrentDictionary<Guid, FileJob> _jobs = new();
    private static readonly TimeSpan Keep = TimeSpan.FromHours(1);
    private readonly object _gate = new();
    private const int KeepFinished = 20;

    /// <summary>Starts <paramref name="work"/> in the background; null when the person already has that many jobs running. <paramref name="work"/> sets Result; failure and cancel are handled here.</summary>
    public FileJob? Start(Guid user, string kind, string place, Func<FileJob, CancellationToken, Task> work, Func<FileJob, Task>? finished = null, IReadOnlyList<(string Place, string Path)>? touches = null)
    {
        var job = new FileJob(Guid.NewGuid(), user, kind, place, time.GetUtcNow()) { Touches = touches ?? [] };
        // counted and added under one lock, so parallel posts cannot both pass the limit (A4-2)
        lock (_gate)
        {
            if (_jobs.Values.Count(j => j.UserId == user && !j.Final) >= MaxRunning) return null;
            _jobs[job.Id] = job;
        }
        job.Work = Task.Run(async () =>
        {
            try { await work(job, job.Cts.Token); job.Outcome = "done"; }
            catch (OperationCanceledException) { job.Outcome = "cancelled"; }
            catch (Exception e) { job.Error = FileErrors.Code(e); job.Outcome = "failed"; }
            finally
            {
                job.Finished = time.GetUtcNow();
                try { if (finished is not null) await finished(job); } catch (Exception) { /* the history must not damage the job */ }
                job.Settle();
                // after it counts as finished, so nobody waits for the notice (decision 124)
                if (ended is not null) await ended(job);
            }
        });
        if (began is not null) _ = began(job);
        Sweep();
        return job;
    }

    public FileJob? Get(Guid user, Guid id) => _jobs.TryGetValue(id, out var j) && j.UserId == user ? j : null;

    /// <summary>What runs for a person now, the oldest first.</summary>
    public IReadOnlyList<FileJob> Running(Guid user) => [.. _jobs.Values.Where(j => j.UserId == user && !j.Final).OrderBy(j => j.Started)];

    public bool Cancel(Guid user, Guid id)
    {
        if (Get(user, id) is not { Final: false } j) return false;
        j.Cts.Cancel();
        return true;
    }

    public void Sweep()
    {
        var now = time.GetUtcNow();
        foreach (var j in _jobs.Values.Where(j => j.Final && now - j.Finished >= Keep)) _jobs.TryRemove(j.Id, out _);
        foreach (var group in _jobs.Values.Where(j => j.Final).GroupBy(j => j.UserId))
            foreach (var j in group.OrderByDescending(j => j.Finished).Skip(KeepFinished)) _jobs.TryRemove(j.Id, out _);
    }
}
