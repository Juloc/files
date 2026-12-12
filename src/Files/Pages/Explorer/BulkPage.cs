using Base.Core;
using Base.Service;
using Base.Ui;

namespace Files.Explorer;

/// <summary>
/// Copy, move or delete the entries the person chose (or the one of the entry page): the question first (DIALOG-01: what will happen to which entries, a folder with its content only when the box says so, for a copy or a move where to and whether an
/// existing file may be replaced), then the job. The page takes a POST only: a choice is a form of the listing, never an address. The step 2 post (<c>go</c>) is the dangerous step: the base asks for the proof first (AUTH-15) and runs the post again after it;
/// the job is followed on its own page. Both stages are this one page, so the chosen paths travel in the form and nowhere else.
/// </summary>
[Page(FileLinks.Root + "/bulk", Permissions.Session, MaxBody = 256 * 1024, PostOnly = true)]
[Budget(Calls = 3, Trips = 3, Kb = 100)]
public sealed class BulkPage(ReadPlaces places, DeleteEntries delete, CopyEntries copy) : Page
{
    private string _place = "";
    private string _dir = "/";
    private string _do = "";
    private List<string> _paths = [];
    private PlacesView _places = new([], new FilesConfig(false, 0, 0));
    private Error? _problem;

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _place = c.Query("place") ?? "";
        _dir = c.Query("dir") ?? "/";
        var verb = form.Get("do");
        var go = verb.EndsWith("_go", StringComparison.Ordinal);
        _do = go ? verb[..^3] : verb;
        _paths = [.. form.GetAll("p").Where(p => p.Length > 0).Distinct()];
        var back = FileLinks.Folder(_place, _dir);
        if (_do is not ("copy" or "move" or "delete")) return PageResult.Redirect(back);
        if (_paths.Count == 0) return PageResult.Redirect(back, "files.none_chosen");
        var all = await c.Run(places, default);
        if (!all.Ok) return PageResult.Again(all.Error!);
        _places = all.Value;
        if (!go) return PageResult.Render();

        Result<Guid> job;
        if (_do == "delete") { var started = await c.Run(delete, new DeleteInput(_place, [.. _paths], form.Get("recursive") == "1")); if (started.Ok) job = started.Value.Job; else job = started.Error!; }
        else
        {
            var target = form.Get("target_place") is { Length: > 0 } t ? t : _place;
            job = await c.Run(copy, new CopyInput(_place, [.. _paths], target, form.Get("target_dir"), _do == "move", form.Get("overwrite") == "1"));
        }
        if (job.Ok) return PageResult.Redirect(FileLinks.Job(job.Value, _place, _dir));
        _problem = job.Error;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        var titleKey = "files.bulk." + _do + "_title";
        var action = $"/files/bulk?place={Uri.EscapeDataString(_place)}&dir={Uri.EscapeDataString(_dir)}";
        var back = FileLinks.Folder(_place, _dir);
        const string id = "bulk-form";
        var body = new List<IComponent> { new ProblemNotice(_problem), new Muted(new Say("files.bulk." + _do + "_text", ("count", _paths.Count.ToString()))), new NameList(_paths) };
        var children = new List<IComponent>();
        foreach (var p in _paths) children.Add(new HiddenField("p", p));
        children.Add(new HiddenField("do", _do + "_go"));
        if (_do == "delete") children.Add(new FormCheck("recursive", "files.bulk.recursive", Form));
        else
        {
            var choices = _places.Places.Select(p => FilePlaces.NameKey(p.Id) is { } key ? new Choice(p.Id, key) : new Choice(p.Id, "", Text: p.Name + (p.Root ? " (root)" : ""))).ToArray();
            children.Add(new FormSelect("target_place", "files.bulk.target_place", Form, choices, _place));
            children.Add(new FormControl("target_dir", "files.bulk.target_dir", Form, maxLength: 4096, start: _dir).Hints("off").Raw());
            children.Add(new FormCheck("overwrite", "files.bulk.overwrite", Form));
        }
        body.Add(new Form(action, [.. children]) { Id = id });
        var go = new Button("files.bulk." + _do + "_go", _do == "delete" ? ButtonKind.Danger : ButtonKind.Primary) { FormId = id, IconName = _do == "delete" ? Ic.Trash : Ic.Check };
        page.Title(titleKey).AddDialog(new DialogCard(titleKey, back, [.. body], [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, go]));
    }
}

/// <summary>The names of the chosen entries (the first ten; the rest as a count), as text.</summary>
internal sealed class NameList(IReadOnlyList<string> paths) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Ul); h.Class("name-list"u8);
        foreach (var p in paths.Take(10)) { h.Open(Tag.Li); h.Open(Tag.Code); h.Text(RemotePath.Shorten(p, 120)); h.Close(Tag.Code); h.Close(Tag.Li); }
        if (paths.Count > 10) { h.Open(Tag.Li); h.T("files.bulk.more", [("count", paths.Count - 10)]); h.Close(Tag.Li); }
        h.Close(Tag.Ul);
    }
}
