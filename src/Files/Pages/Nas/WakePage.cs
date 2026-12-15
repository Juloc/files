using Base.Core;
using Base.Service;
using Base.Ui;
using Files.Explorer;

namespace Files.Nas;

/// <summary>
/// "NAS aufwecken?" (decision 71): the question before a folder on the family NAS that sleeps, with base's <see cref="WakeAsk"/>. The page only asks; the wake leaves Files only with the POST of its button (the form's token, SEC-04), made by
/// <see cref="WakeNas"/>. After the post the same dialog shows the steps (sent, starting, ready); with script <c>/api/files/nas/status</c> is asked every three seconds and the folder opens when the NAS is ready, without script the refresh link does it.
/// A NAS that is up already goes straight to the folder (with <c>nowake=1</c>, so a failing connection to an awake NAS does not come back here in a circle).
/// </summary>
[Page(FileLinks.Root + "/wake", Permissions.Session, MaxBody = 4096)]
[Budget(Calls = 3, Trips = 3, Kb = 100)]
public sealed class WakePage(ReadNasWake read, WakeNas wake) : Page
{
    private static readonly string[] Codes = [.. NasCodes.All.Select(c => "files." + c)];

    private string _place = "";
    private WakeView? _view;
    private Error? _problem;

    public override async ValueTask Load(PageContext c)
    {
        _place = c.Query("place") ?? "";
        var result = await c.Run(read, _place);
        if (!result.Ok) { _problem = FileProblems.Keep(c, result.Error!); return; }
        _view = result.Value;
        if (_view.Up) c.Redirect(Then(_place));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _place = c.Query("place") ?? form.Get("place") ?? "";
        var result = await c.Run(wake, _place);
        if (!result.Ok) { _problem = FileProblems.Keep(c, result.Error!); return PageResult.Render(); }
        _view = result.Value;
        return _view.Up ? PageResult.Redirect(Then(_place)) : PageResult.Render();
    }

    internal static string Then(string place) => FileLinks.Folder(place) + "&nowake=1";

    public override void Define(PageBody page)
    {
        var back = FileLinks.Folder(_place);
        if (_problem is { } problem) { FileProblems.Show(page, problem, back); return; }
        var v = _view!;
        page.Title("files.nas_title").Back(back);
        if (v.Started && !v.Up)
        {
            // the three steps: what was sent is done as soon as the NAS app sees it start; the one that runs is the one the status door names
            WakeStep[] steps =
            [
                new("sent", WakeWord.Key("files.nas_s_sent"), v.Step == WakeView.Sent ? ApplyState.Running : ApplyState.Done),
                new("starting", WakeWord.Key("files.nas_s_starting"), v.Step == WakeView.Starting ? ApplyState.Running : v.Step == WakeView.Ready ? ApplyState.Done : ApplyState.Waiting),
                new("ready", WakeWord.Key("files.nas_s_ready"), v.Step == WakeView.Ready ? ApplyState.Done : ApplyState.Waiting),
            ];
            page.AddDialog(WakeAsk.Waking(WakeWord.Key("files.nas_waking_title"), steps, v.ElapsedSeconds, v.TypicalSeconds, ExplorerPaths.NasStatus + "?place=" + Uri.EscapeDataString(v.Place), Then(v.Place), back, FileLinks.Root + "/wake?place=" + Uri.EscapeDataString(v.Place), Codes));
            return;
        }
        page.AddDialog(new WakeAsk(WakeWord.Key("files.nas_title"), WakeWord.Key("files.nas_what"),
            [(WakeWord.Key("files.nas_f_folder"), v.Name), (WakeWord.Key("files.nas_f_time"), $"≈ {v.TypicalSeconds} s"), (WakeWord.Key("files.nas_f_awake"), $"{NasWakes.Minutes} min")],
            WakeWord.Key("files.nas_go"), FileLinks.Root + "/wake?place=" + Uri.EscapeDataString(v.Place), back) { Fields = [("place", v.Place)] });
    }
}
