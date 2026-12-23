using Base.Service;
using Base.Ui;

namespace Files.Explorer;

/// <summary>
/// What the person released for the AI (decision 93), each with "End"; a release of a machine or the NAS also with the switch "Without asking" (decision 105). Releasing happens in the menu of a place or folder.
/// </summary>
[Page(FileLinks.Root + "/ai", Permissions.Session, MaxBody = 8192)]
[Budget(Calls = 3, Trips = 3, Kb = 100)]
public sealed class AiReleasesPage(ReadAiReleases releases, ReadPlaces places, SetAiRelease set, SetAiNoAsk noAsk) : Page
{
    private IReadOnlyList<Row> _rows = [];

    /// <summary>One release; <see cref="Key"/> names it in the address of its switch, which carries no path.</summary>
    private sealed record Row(AiRelease Release, string Name, string Key);

    private static string KeyOf(AiRelease r) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(r.Place + "\n" + r.Path)))[..24];

    public override async ValueTask Load(PageContext c)
    {
        var mine = await c.Run(releases, default);
        if (!mine.Ok) { c.Fail(mine.Error!); return; }
        if (mine.Value.Count == 0) return;
        var all = await c.Run(places, default);
        var names = all.Ok ? all.Value.Places.ToDictionary(p => p.Id, p => p.Name) : [];
        _rows = mine.Value.Select(r => new Row(r, names.GetValueOrDefault(r.Place) ?? r.Place, KeyOf(r))).ToList();
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        // the button of a machine's row posts "active" to the row's key; the button "End" posts the place and the folder
        if (form.Get("active") is { Length: > 0 } wanted)
        {
            var mine = await c.Run(releases, default);
            if (!mine.Ok) return PageResult.Again(mine.Error!);
            var row = mine.Value.FirstOrDefault(r => KeyOf(r) == c.Query("k"));
            var switched = await c.Run(noAsk, new AiNoAskInput(row?.Place, row?.Path, wanted == "1"));
            return switched.Ok ? PageResult.Redirect(FileLinks.Root + "/ai") : PageResult.Again(switched.Error!);
        }
        var result = await c.Run(set, new AiReleaseInput(form.Get("place"), form.Get("path"), false));
        return result.Ok ? PageResult.Redirect(FileLinks.Root + "/ai", "files.ai.ended") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("files.ai.title").Sub("files.ai.sub").Back("/settings");
        var columns = new Column<Row>[]
        {
            new("files.ai.col.place", static (ref Html h, Row r) => { if (FilePlaces.NameKey(r.Release.Place) is { } key) h.T(key); else h.Text(r.Name); }) { Width = ColumnWidth.Medium },
            new("files.ai.col.folder", static (ref Html h, Row r) => { if (r.Release.Path == "/") h.T("files.ai.whole"); else Files.Drive.DriveShared.WritePath(ref h, FilePlaces.IsDrive(r.Release.Place), r.Release.Path); }) { Wrap = true },
            new("files.ai.col.asks", static (ref Html h, Row r) => h.T(!PlaceAccess.IsMachine(r.Release.Place) ? "files.ai.asks.loss" : r.Release.NoAsk ? "files.ai.noask" : "files.ai.asks.always")) { Width = ColumnWidth.Medium },
            // the choice of a machine stands beside what it is now, in words: no symbol says "without questions"
            new("files.ai.col.change", static (ref Html h, Row r) =>
            {
                if (PlaceAccess.IsMachine(r.Release.Place)) new PostButton(FileLinks.Root + "/ai?k=" + r.Key, r.Release.NoAsk ? "files.ai.ask" : "files.ai.noask") { Fields = [("active", r.Release.NoAsk ? "0" : "1")] }.Write(ref h);
            }) { Width = ColumnWidth.Medium },
        };
        var machines = _rows.Any(r => PlaceAccess.IsMachine(r.Release.Place));
        page.Add(new Table<Row>(_rows, columns, "files.ai.empty")
        {
            Explorer = true, LabelKey = "files.ai.title", Empty = new EmptyState("bot", "files.ai.empty", "files.ai.empty_text"),
            ShowActionsOnPhone = true,
            // no row switch of base's: a row whose switch is off is greyed as if it did not hold, and a phone shows the switch without a word (decision 113)
            Actions = static (ref Html h, Row r) =>
            {
                new PostButton(FileLinks.Root + "/ai", "files.ai.end") { IconName = Ic.X, IconOnly = true, Fields = [("place", r.Release.Place), ("path", r.Release.Path)] }.Write(ref h);
            },
        });
        if (machines) page.Add(new Muted("files.ai.noask.text"));
    }
}
