using Base.Core;
using Base.Service;
using Base.Ui;

namespace Files.Explorer;

/// <summary>
/// The acts on chosen entries and on one entry from its row (decision 144), all of them posts: the field <c>do</c> names the act and <c>p</c> the chosen paths, or <c>one</c> (<c>verb:path</c>) names both for one row. Delete in My files and Shared goes to
/// the recycle bin at once, with "Undo" on the next page (decision 50); a machine has no bin and asks first. Copy and move ask where to: the folders of the target are buttons, so the way there is one plain page after the other. A job that ends within a
/// moment leads straight back to the folder; a longer one is followed on its own page.
/// </summary>
[Page(FileLinks.Root + "/bulk", Permissions.Session, MaxBody = 256 * 1024, PostOnly = true)]
[Budget(Calls = 40, Trips = 6, Kb = 100)]
public sealed class BulkPage(ReadPlaces places, ListFolder list, DeleteEntries delete, CopyEntries copy, ReadTaken taken, PrepareZip zip, SetPin pin, SetAiRelease release, ReadJob read, LastDelete last) : Page
{
    /// <summary>How long the page waits for a job before it shows the job's own page.</summary>
    private static readonly TimeSpan JobWait = TimeSpan.FromSeconds(3);

    private string _place = "";
    private string _dir = "/";
    private int _page = 1;
    private bool _paste;
    private string _do = "";
    private List<string> _paths = [];
    private PlacesView _places = new([], new FilesConfig(0, 0));
    private Error? _problem;
    private string _targetPlace = "";
    private string _targetDir = "/";
    private IReadOnlyList<RemoteEntry> _folders = [];
    private Error? _targetProblem;

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    /// <summary>Where the question and its answer lead: the folder the entries were chosen in, or for a paste (Ctrl+V, "Einfügen") the folder they are pasted into.</summary>
    private string Back => _paste ? FileLinks.Folder(_targetPlace, _targetDir) : FileLinks.Folder(_place, _dir) + (_page > 1 ? "&page=" + _page : "");

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _place = c.Query("place") ?? "";
        _dir = c.Query("dir") ?? "/";
        _page = Math.Max(1, c.QueryInt("page") ?? 1);
        var verb = form.Get("do");
        if (form.Get("one") is { Length: > 0 } one && one.IndexOf(':') is var colon and > 0) { verb = one[..colon]; _paths = [one[(colon + 1)..]]; }
        else _paths = [.. form.GetAll("p").Where(p => p.Length > 0).Distinct()];
        var go = form.Get("go") == "1";
        if (verb.EndsWith("_go", StringComparison.Ordinal)) (verb, go) = (verb[..^3], true);
        _do = verb;
        _targetPlace = form.Get("at") is { Length: > 0 } at ? at : form.Get("target_place") is { Length: > 0 } t ? t : _place;
        _targetDir = form.Get("at") is { Length: > 0 } ? "/" : form.Get("into") is { Length: > 0 } into ? into : form.Get("target_dir") is { Length: > 0 } d ? d : _dir;
        _paste = form.Get("paste") == "1" && _do is "copy" or "move";
        if (_do is not ("copy" or "move" or "delete" or "zip" or "pin" or "unpin" or "ai" or "unai")) return PageResult.Redirect(Back);
        if (_paths.Count == 0) return PageResult.Redirect(Back, "files.none_chosen");
        switch (_do)
        {
            case "pin" or "unpin":
                var pinned = await c.Run(pin, new PinInput(_place, _paths[0], _do == "pin"));
                return pinned.Ok ? PageResult.Redirect(Back) : PageResult.Again(pinned.Error!);
            case "ai" or "unai":
                var released = await c.Run(release, new AiReleaseInput(_place, _paths[0], _do == "ai"));
                return released.Ok ? PageResult.Redirect(Back, _do == "ai" ? "files.fx.ai_released" : "files.fx.ai_ended") : PageResult.Again(released.Error!);
            case "zip":
                var made = await c.Run(zip, new ZipInput(_place, [.. _paths]));
                return made.Ok ? PageResult.Redirect(ExplorerPaths.Zip + "?ticket=" + Uri.EscapeDataString(made.Value.Ticket.ToString())) : PageResult.Again(made.Error!);
        }

        var all = await c.Run(places, default);
        if (!all.Ok) return PageResult.Again(all.Error!);
        _places = all.Value;

        if (_do == "delete")
        {
            // the own places have a bin, so there is nothing to ask (decision 50)
            var binned = FilePlaces.IsLocal(_place) && form.Get("permanent") != "1";
            if (!go && !binned) return PageResult.Render();
            var started = await c.Run(delete, new DeleteInput(_place, [.. _paths], binned || form.Get("recursive") == "1", form.Get("permanent") == "1"));
            if (!started.Ok)
            {
                _problem = started.Error;
                return PageResult.Render();
            }
            var (job, trash) = (started.Value.Job, started.Value.Trash);
            var batch = trash.Count > 0 && c.Caller?.UserId is { } me ? last.Keep(me, trash, Back) : (Guid?)null;
            var end = await Await(c, job);
            if (end is { State: "failed", Error: "files.trash_other_disk" or "trash_other_disk" }) { _problem = FileErrors.Of("trash_other_disk"); return PageResult.Render(); }
            if (end is not { State: "done", Skipped: 0, Left: 0 }) return PageResult.Redirect(FileLinks.Job(job, _place, _dir) + (batch is null ? "" : "&batch=" + batch));
            return batch is null ? PageResult.Redirect(Back, "files.fx.deleted")
                : PageResult.Redirect(Back, "files.fx.trashed_hint", [("n", trash.Count)], new HintAction("/files?do=undo&batch=" + batch, "files.fx.undo", Post: true));
        }

        if (go)
        {
            var move = _do == "move";
            var input = new CopyInput(_place, [.. _paths], _targetPlace, _targetDir, move, form.Get("overwrite") == "1") { Beside = _paste };
            if (_paste && move && _targetPlace == _place && RemotePath.Normalize(_targetDir, "/") is { } target)
            {
                // what already lies there is left out; with nothing else, nothing happens and the page says so
                _paths = [.. _paths.Where(p => RemotePath.Normalize(p, "/") is { } full && FileLinks.Up(full) != target)];
                if (_paths.Count == 0) return PageResult.Redirect(Back, "files.fx.paste_same");
                input = input with { Paths = [.. _paths] };
            }
            // a paste asks about names that exist before anything is written (decision 127); what cannot be looked at is said by the job itself
            var asks = _paste && !input.Overwrite && await c.Run(taken, input) is { Ok: true } there && (there.Value.Files > 0 || (move && there.Value.Merges));
            var copied = asks ? FileErrors.Of("exists") : await c.Run(copy, input);
            if (copied.Ok)
            {
                var end = await Await(c, copied.Value);
                // "cut=1" tells the script that what was cut is gone, so it forgets it
                var cut = _paste && move && end is not { State: "failed" or "cancelled" } ? "&cut=1" : "";
                if (end is not { State: "done", Skipped: 0, SkippedExisting: 0, Left: 0 }) return PageResult.Redirect(FileLinks.Job(copied.Value, _paste ? _targetPlace : _place, _paste ? _targetDir : _dir) + cut);
                return PageResult.Redirect(Back + cut, move ? "files.fx.moved_hint" : "files.fx.copied_hint", [("n", _paths.Count)]);
            }
            _problem = copied.Error;
        }
        var listed = await c.Run(list, new ListInput(_targetPlace, _targetDir));
        if (listed.Ok) { _targetDir = listed.Value.Path; _folders = [.. listed.Value.Entries.Where(e => e.IsOpenable && !e.Name.StartsWith('.'))]; }
        else _targetProblem = listed.Error;
        return PageResult.Render();
    }

    /// <summary>The job once it ended, or what it is when the wait is over.</summary>
    private async Task<JobView?> Await(PageContext c, Guid job)
    {
        JobView? view = null;
        for (var i = 0; i < 30; i++)
        {
            var result = await c.Run(read, job);
            if (!result.Ok) return view;
            view = result.Value;
            if (view.State != "running") return view;
            await Task.Delay(JobWait / 30, c.Request.HttpContext.RequestAborted);
        }
        return view;
    }

    public override void Define(PageBody page)
    {
        var titleKey = "files.bulk." + _do + "_title";
        var action = $"/files/bulk?place={Uri.EscapeDataString(_place)}&dir={Uri.EscapeDataString(_dir)}" + (_page > 1 ? "&page=" + _page : "");
        const string id = "bulk-form";
        var body = new List<IComponent> { new ProblemNotice(_problem), new Muted(new Say("files.bulk." + _do + "_text", ("count", _paths.Count.ToString()))), new NameList(_paths) };
        var children = new List<IComponent>();
        if (_paste) children.Add(new HiddenField("paste", "1"));
        foreach (var p in _paths) children.Add(new HiddenField("p", p));
        children.Add(new HiddenField("do", _do));
        IComponent go;
        if (_do == "delete")
        {
            var final = _problem?.Code == "files.trash_other_disk";
            if (final) children.Add(new HiddenField("permanent", "1"));
            children.Add(new HiddenField("go", "1"));
            children.Add(new FormCheck("recursive", "files.bulk.recursive", Form, start: final));
            go = new Button(final ? "files.fx.delete_forever" : "files.bulk.delete_go", ButtonKind.Danger) { FormId = id, IconName = Ic.Trash };
        }
        else
        {
            var name = _places.Places.FirstOrDefault(p => p.Id == _targetPlace);
            children.Add(new HiddenField("target_place", _targetPlace));
            children.Add(new HiddenField("target_dir", _targetDir));
            children.Add(new TargetPicker(_places.Places, _targetPlace, _targetDir, _folders));
            if (_targetProblem is { } problem) children.Add(new Notice("danger", new ProblemText(problem)));
            children.Add(new FormCheck("overwrite", "files.bulk.overwrite", Form));
            go = new Button("files.fx." + _do + "_here", ButtonKind.Primary) { FormId = id, IconName = Ic.Check, Name = "go", Value = "1" };
        }
        body.Add(new Form(action, [.. children]) { Id = id });
        page.SideSlot(new SidePlaces(_places.Places, _place));          // the places stay beside the question
        page.Title(titleKey).AddDialog(new DialogCard(titleKey, Back, [.. body], [], [new LinkButton(Back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, go]));
    }
}

/// <summary>Where to copy or move to: the places, the folder that is the target now and the folders in it, each a button that posts the choice again (no script, and the chosen entries stay in the form).</summary>
internal sealed class TargetPicker(IReadOnlyList<FilePlace> places, string place, string dir, IReadOnlyList<RemoteEntry> folders) : IComponent
{
    private const int Shown = 200;

    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("cluster"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, "files.bulk.target_place");
        foreach (var p in places)
        {
            h.Open(Tag.Button); h.Class("btn"u8); if (p.Id != place) h.Class("ghost"u8); h.Set(Attr.Type, "submit"); h.Set(Attr.NameOf, "at"); h.Set(Attr.Value, p.Id); if (p.Id == place) h.Set(Attr.AriaCurrent, "true");
            Icon.Write(ref h, SidePlaces.IconOf(p));
            h.Open(Tag.Span); if (FilePlaces.NameKey(p.Id) is { } key) h.T(key); else h.Text(p.Name + (p.Root ? " (root)" : "")); h.Close(Tag.Span);
            h.Close(Tag.Button);
        }
        h.Close(Tag.Div);
        h.Open(Tag.P); h.Class("muted"u8); h.T("files.bulk.target_dir"); h.Text(": "); h.Open(Tag.Code); h.Text(dir); h.Close(Tag.Code); h.Close(Tag.P);
        new ScrollList(new Choices(dir, folders)).Write(ref h);
    }

    private sealed class Choices(string dir, IReadOnlyList<RemoteEntry> folders) : IComponent
    {
        public void Write(ref Html h)
        {
            if (dir != "/") Folder(ref h, FileLinks.Up(dir), "..", "up");
            foreach (var f in folders.Take(Shown)) Folder(ref h, f.Path, f.Name, "folder");
        }
    }

    private static void Folder(ref Html h, string path, string name, string icon)
    {
        h.Open(Tag.Button); h.Class("menu-item"u8); h.Set(Attr.Type, "submit"); h.Set(Attr.NameOf, "into"); h.Set(Attr.Value, path);
        Icon.WriteSmall(ref h, icon);
        h.Open(Tag.Span); h.Class("grow"u8); h.Text(name); h.Close(Tag.Span);
        h.Close(Tag.Button);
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
