using Base.Accounts;
using Base.Web.Notifications;
using Microsoft.Extensions.Logging;

namespace Files.Explorer;

/// <summary>
/// Tells a person that a large job of the explorer has ended (decision 124, the plan's "Mitteilung, wenn ein großer Auftrag fertig ist oder scheitert"): done after <see cref="LongDone"/>, failed after <see cref="LongFailed"/>. A shorter one was watched on the page, and one the
/// person cancelled needs no word. In their language, with a link to the history: a job itself is forgotten after an hour.
/// </summary>
public sealed class JobNotice(Notifier notifier, PersonTexts texts, ILogger<JobNotice> log)
{
    public static readonly TimeSpan LongDone = TimeSpan.FromSeconds(30), LongFailed = TimeSpan.FromSeconds(10);
    public const string Kind = "files.job";

    /// <summary>Whether a job that ended this way after this time is worth a notice.</summary>
    public static bool Wants(string outcome, TimeSpan took) => outcome == "done" && took >= LongDone || outcome == "failed" && took >= LongFailed;

    /// <summary>The places of a job by their names in the person's language; the app's own ones are stored by an English one, also in "from → to".</summary>
    private static string Where(Base.Ui.TextSet words, string place) => string.Join(" → ", place.Split(" → ").Select(p =>
        (p == PlaceAccess.MineName ? FilePlaces.NameKey(FilePlaces.MineId) : p == PlaceAccess.SharedName ? FilePlaces.NameKey(FilePlaces.SharedId) : null) is { } key ? PersonTexts.Plain(words, key) : p));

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
