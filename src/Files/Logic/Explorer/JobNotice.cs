using Base.Accounts;
using Base.Service;
using Base.Web.Notifications;
using Microsoft.Extensions.Logging;

namespace Files.Explorer;

/// <summary>
/// Tells a person that a large job of the explorer has ended (decision 124, the plan's "Mitteilung, wenn ein großer Auftrag fertig ist oder scheitert"): done after <see cref="LongDone"/>, failed after <see cref="LongFailed"/>. A shorter one was watched on the page, and one the
/// person cancelled needs no word. In their language, with a link to the history: a job itself is forgotten after an hour.
/// </summary>
public sealed class JobNotice(Notifier notifier, PersonTexts texts, ActivityList activities, ILogger<JobNotice> log)
{
    public static readonly TimeSpan LongDone = TimeSpan.FromSeconds(30), LongFailed = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Shown = TimeSpan.FromSeconds(1.5), Look = TimeSpan.FromSeconds(0.5);
    public const string Kind = "files.job";

    /// <summary>Whether a job that ended this way after this time is worth a notice.</summary>
    public static bool Wants(string outcome, TimeSpan took) => outcome == "done" && took >= LongDone || outcome == "failed" && took >= LongFailed;

    /// <summary>The places of a job by their names in the person's language; the app's own ones are stored by an English one, also in "from → to".</summary>
    private static string Where(Base.Ui.TextSet words, string place) => string.Join(" → ", place.Split(" → ").Select(p =>
        (p == PlaceAccess.MineName ? FilePlaces.NameKey(FilePlaces.MineId) : p == PlaceAccess.SharedName ? FilePlaces.NameKey(FilePlaces.SharedId) : null) is { } key ? PersonTexts.Plain(words, key) : p));

    /// <summary>
    /// Shows a running job on every page, as the ring at the person's picture and under "all actions" (base's <see cref="ActivityList"/>, decision 126), from <see cref="Shown"/> on, so a short one does not flash. How it ended is not said here: that is the notice.
    /// </summary>
    public async Task WatchAsync(FileJob job)
    {
        try
        {
            await Task.Delay(Shown);
            if (job.Final) return;
            var words = await texts.ForAsync(job.UserId, CancellationToken.None);
            using var run = activities.Begin(ActivityScope.Of(job.UserId), PersonTexts.Plain(words, "files.job.title_" + job.Kind) + ": " + Where(words, job.Place));
            while (!job.Final) { run.Report(Share(job.Progress)); await Task.Delay(Look); }
        }
        catch (Exception e) { log.LogWarning("A running job could not be shown ({Type})", e.GetType().Name); }
    }

    /// <summary>How far a job is, 0 to 1: by the bytes, by the entries where none are carried (a delete, a rename); null before it is counted.</summary>
    public static double? Share(TransferProgress p) => p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal : p.ItemsTotal > 0 ? (double)p.ItemsDone / p.ItemsTotal : null;

    public async Task TellAsync(FileJob job)
    {
        if (job.Finished is not { } end || !Wants(job.Outcome, end - job.Started)) return;
        try
        {
            var words = await texts.ForAsync(job.UserId, CancellationToken.None);
            var what = PersonTexts.Plain(words, "files.job.title_" + job.Kind);
            var failed = job.Outcome == "failed";
            string Count(int n, string one, string many) => n == 0 ? "" : PersonTexts.Plain(words, n == 1 ? one : many, ("n", n.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            var parts = failed ? [PersonTexts.Plain(words, "err.files." + (job.Error is { } code && FileErrors.Known(code) ? code : "failed"))]
                : new[] { Count(job.Result?.Files ?? 0, "files.notice.file", "files.notice.files"), Count(job.Result?.Directories ?? 0, "files.notice.folder", "files.notice.folders") };
            var text = string.Join(" · ", parts.Prepend(Where(words, job.Place)).Where(p => p.Length > 0));
            await notifier.SendAsync(job.UserId, new NotificationDraft(Kind, PersonTexts.Plain(words, failed ? "files.notice.failed" : "files.notice.done", ("what", what)), text.Length > NotificationRules.MaxBody ? text[..NotificationRules.MaxBody] : text,
                "/files/history", failed ? "danger" : "ok", "job-" + job.Id.ToString("N")), CancellationToken.None);
        }
        catch (Exception e) { log.LogWarning("A finished job could not be told ({Type})", e.GetType().Name); }
    }
}
