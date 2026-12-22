using Base.Service;
using Base.Ui;

namespace Files.Explorer;

/// <summary>What the person released for the AI (decision 93), each with "End". Releasing happens in the menu of a place or folder.</summary>
[Page(FileLinks.Root + "/ai", Permissions.Session, MaxBody = 8192)]
[Budget(Calls = 3, Trips = 3, Kb = 100)]
public sealed class AiReleasesPage(ReadAiReleases releases, ReadPlaces places, SetAiRelease set) : Page
{
    private IReadOnlyList<Row> _rows = [];

    private sealed record Row(AiRelease Release, string Name);

    public override async ValueTask Load(PageContext c)
    {
        var mine = await c.Run(releases, default);
        if (!mine.Ok) { c.Fail(mine.Error!); return; }
        if (mine.Value.Count == 0) return;
        var all = await c.Run(places, default);
        var names = all.Ok ? all.Value.Places.ToDictionary(p => p.Id, p => p.Name) : [];
        _rows = mine.Value.Select(r => new Row(r, names.GetValueOrDefault(r.Place) ?? r.Place)).ToList();
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(set, new AiReleaseInput(form.Get("place"), form.Get("path"), false));
        return result.Ok ? PageResult.Redirect(FileLinks.Root + "/ai", "files.ai.ended") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("files.ai.title").Sub("files.ai.sub").Back("/settings");
        var columns = new Column<Row>[]
        {
            new("files.ai.col.place", static (ref Html h, Row r) => { if (FilePlaces.NameKey(r.Release.Place) is { } key) h.T(key); else h.Text(r.Name); }) { Width = ColumnWidth.Medium },
            new("files.ai.col.folder", static (ref Html h, Row r) => { if (r.Release.Path == "/") h.T("files.ai.whole"); else Files.Drive.DriveShared.WritePath(ref h, r.Release.Place == FilePlaces.DriveId, r.Release.Path); }) { Wrap = true },
        };
        page.Add(new Table<Row>(_rows, columns, "files.ai.empty")
        {
            Explorer = true, LabelKey = "files.ai.title", Empty = new EmptyState("bot", "files.ai.empty", "files.ai.empty_text"),
            ShowActionsOnPhone = true,
            Actions = static (ref Html h, Row r) => new PostButton(FileLinks.Root + "/ai", "files.ai.end") { Fields = [("place", r.Release.Place), ("path", r.Release.Path)] }.Write(ref h),
        });
    }
}
