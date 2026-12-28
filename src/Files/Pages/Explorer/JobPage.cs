using Base.Core;
using Base.Service;
using Base.Ui;

namespace Files.Explorer;

/// <summary>
/// A copy, a move or a delete that runs (a JOB, decision 2): its state, how far it is (entries and bytes), what it skipped, and the way to cancel it. A running job reloads the page every second and a half with script (<c>JobPage.js</c>); without
/// script the page has a "Reload" link. A job belongs to the person who started it: another person's id is a 404. The job lives in memory for an hour after it ended; the result is in the history.
/// </summary>
[Page(FileLinks.Root + "/job/{id:guid}", Permissions.Session, Workspace = Workspace.Files, MaxBody = 4096)]
[Budget(Calls = 3, Trips = 3, Kb = 100)]
public sealed class JobPage(ReadJob read, CancelJob cancel) : Page
{
    private JobView _job = default!;
    private string _place = "", _dir = "/", _batch = "";

    private static Guid IdOf(PageContext c) => c.RouteGuid("id") ?? Guid.Empty;

    public override async ValueTask Load(PageContext c)
    {
        _place = c.Query("place") ?? ""; _dir = c.Query("path") ?? "/";
        _batch = Guid.TryParse(c.Query("batch"), out var batch) ? batch.ToString("D") : "";
        var result = await c.Run(read, IdOf(c));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _job = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(cancel, IdOf(c));
        return result.Ok ? PageResult.Redirect(FileLinks.Job(IdOf(c), c.Query("place") ?? "", c.Query("path") ?? "/"), "files.job_cancelling") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var job = _job;
        var running = job.State == "running";
        var here = FileLinks.Job(job.Id, _place, _dir) + (_batch.Length > 0 ? "&batch=" + _batch : "");
        page.Title("files.job.title_" + job.Kind).Back(FileLinks.Folder(_place, _dir));
        var state = job.State switch { "done" => "ok", "failed" => "no", "cancelled" => "gone", _ => "wait" };
        var facts = new List<(string, IComponent)>
        {
            ("files.job.state", new BadgeOf("files.job.state_" + job.State, state)),
            ("files.job.place", new Text(job.Place)),
            ("files.job.entries", new Text(job.Total > 0 ? $"{job.Done} / {job.Total}" : job.Done.ToString(System.Globalization.CultureInfo.InvariantCulture))),
        };
        if (job.BytesTotal > 0) facts.Add(("files.job.bytes", new Say("files.job.of_bytes", ("done", Size(job.Bytes)), ("total", Size(job.BytesTotal)))));
        if (job.Skipped > 0) facts.Add(("files.job.skipped", new Text(job.Skipped.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        if (job.SkippedExisting > 0) facts.Add(("files.job.skipped_existing", new Text(job.SkippedExisting.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        if (job.Left > 0) facts.Add(("files.job.left", new Text(job.Left.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        if (!running && job.State == "done") facts.Add(("files.job.result", new Say("files.job.result_text", ("files", job.ResultFiles.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("folders", job.ResultDirectories.ToString(System.Globalization.CultureInfo.InvariantCulture)))));
        var card = new List<IComponent> { new Facts([.. facts]) };
        if (running && job.Total > 0) card.Add(new Meter(Math.Min(job.Done, job.Total), job.Total) { LabelKey = "files.job.progress" });
        if (running && job.Current is { Length: > 0 } current) card.Add(new Muted(new Say("files.job.current", ("name", RemotePath.Shorten(current, 120)))));
        if (job.State == "failed" && job.Error is { Length: > 0 } code) card.Add(new Notice("danger", new ProblemText(FileErrors.Of(code))));
        page.Add(new Card(null, [.. card]));
        var actions = new List<IComponent>();
        if (running)
        {
            actions.Add(new LinkButton(here, "files.job.reload", ButtonKind.Outline) { IconName = Ic.Refresh });
            actions.Add(new PostButton(here, "files.job.cancel") { Kind = ButtonKind.Danger, Mini = false, IconName = Ic.X });
        }
        else
        {
            actions.Add(new LinkButton(FileLinks.Folder(_place, _dir), "files.job.back", ButtonKind.Primary) { IconName = "folder" });
            // what a delete put into the bin comes back from here too (decision 50)
            if (_batch.Length > 0) actions.Add(new PostButton("/files?do=undo&batch=" + _batch, "files.fx.undo") { IconName = "undo" });
        }
        page.Add(new ActionRow([.. actions]));
        if (running) page.Add(new JobWatch());
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " GiB",
        >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " MiB",
        >= 1L << 10 => (bytes / (double)(1L << 10)).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " KiB",
        _ => bytes.ToString(System.Globalization.CultureInfo.InvariantCulture) + " B",
    };
}

/// <summary>A badge as a component (<see cref="Badge"/> writes straight into the writer).</summary>
internal sealed class BadgeOf(string key, string kind) : IComponent
{
    public void Write(ref Html h) => Badge.Write(ref h, key, kind);
}

/// <summary>The marker the script reads: a running job (the page reloads itself while it is there).</summary>
internal sealed class JobWatch : IComponent
{
    public void Write(ref Html h) { h.Open(Tag.Div); h.Class("job-watch"u8); h.Flag(Attr.Hidden); h.Close(Tag.Div); }
}
