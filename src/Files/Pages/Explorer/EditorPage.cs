using Base.Core;
using Base.Service;
using Base.Ui;

namespace Files.Explorer;

/// <summary>
/// The text editor (decision 16). A text of up to 1 MiB in a form: without script it is a textarea and a save button that post the text (the editor then has no more than that); with script (<c>EditorPage.js</c>) it is a small editor with find and
/// replace, undo and redo, wrapping, a check of JSON, the keys and the question before unsaved changes are lost. The save is the service <see cref="SaveText"/> either way: only an EXISTING file is overwritten, only when its size is still the one that was read
/// (a change meanwhile is <c>changed</c>, never silently overwritten), under a temporary name that is renamed (decision 16, SEC-05: the text is written as text and never as markup). A place that works as root has no editor (its reads need a ticket).
/// </summary>
[Page(FileLinks.Root + "/edit", Permissions.Session, Workspace = Workspace.Files, MaxBody = 2_300_000)]
[Budget(Calls = 5, Trips = 7, Kb = 2300)]
public sealed class EditorPage(ReadFileText read, SaveText save, ReadPlaces places, NoteOpened note) : Page
{
    private TextView _view = default!;
    private Error? _problem;
    private string _place = "", _path = "";
    private string _text = "";
    private bool _crlf;
    private IReadOnlyList<FilePlace> _places = [];

    public override async ValueTask Load(PageContext c)
    {
        _place = c.Query("place") ?? ""; _path = c.Query("path") ?? "";
        var result = await c.Run(read, new FileInput(_place, _path));
        if (!result.Ok) { _problem = FileProblems.Keep(c, result.Error!); return; }
        _view = result.Value;
        await c.Run(note, new NoteOpenedInput(_place, _view.Path));          // for the start page's "recently opened"; a note, no right
        _crlf = _view.Text.Contains("\r\n");
        _text = _view.Text.Replace("\r\n", "\n");
        if (await c.Run(places, default) is { Ok: true } all) _places = all.Value.Places;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _place = c.Query("place") ?? ""; _path = c.Query("path") ?? "";
        // a browser sends the lines of a textarea with CRLF; a file that had LF keeps LF
        var text = (form.Get("text") ?? "").Replace("\r\n", "\n");
        if (form.Get("eol") == "crlf") text = text.Replace("\n", "\r\n");
        long.TryParse(form.Get("size"), out var size);
        var result = await c.Run(save, new SaveTextInput(_place, _path, text, size));
        return result.Ok ? PageResult.Redirect(FileLinks.Folder(_place, FileLinks.Up(_path)), "files.saved") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        // the file's name is the heading on a computer and the name in a phone's bar, with base's own way back (the owner, 22 Dec: every page has a heading)
        var back = FileLinks.Folder(_place, FileLinks.Up(_path));
        page.TitleOf(RemotePath.NameOf(_path) is { Length: > 0 } name ? name : _path).Back(back).HeadMenuSlot().SideSlot(new SidePlaces(_places, _place, FileLinks.Up(_path))).Layout("stack fx-page");
        if (_problem is { } problem) { FileProblems.Show(page, problem, back); return; }
        if (_view.Truncated || _view.Place.Root)
        {
            page.Add(new Card(null, new Notice("warn", new T("files.edit.too_big")), new ActionRow(new LinkButton(back, "files.edit.back", ButtonKind.Primary) { IconName = Ic.Left })));
            return;
        }
        const string id = "edit-form";
        page.Add(new EdRoot(_place, _path, _view.Size, _crlf, FileLinks.Entry(_place, _path), back,
            new Form(FileLinks.At("edit", _place, _path), new ProblemNotice(Form.Problem), new HiddenField("size", _view.Size.ToString(System.Globalization.CultureInfo.InvariantCulture)), new HiddenField("eol", _crlf ? "crlf" : "lf"),
                new FormControl("text", "files.edit.text", Form, ControlKind.Multiline, maxLength: 1_048_576, start: _text).Hints("off").Raw()) { Guard = true, Id = id }));
        var place = _view.Place;
        var writable = PlaceAccess.Refusal(place) is null;
        var acts = new List<IComponent>
        {
            new Button("files.edit.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id },
            new LinkButton(FileLinks.Download(_place, _path), "files.edit.download", ButtonKind.Quiet) { IconName = "download" },
            FileActs.Script("undo", "files.edit.undo", "undo", iconOnly: true),
            FileActs.Script("redo", "files.edit.redo", "redo", iconOnly: true),
            FileActs.Script("find", "files.edit.find", Ic.Search, iconOnly: true),
            FileActs.Script("wrap", "files.edit.wrap", "list", iconOnly: true),
        };
        if (FilePlaces.IsLocal(place.Id)) acts.Add(FileActs.Share(place.Id, _path));
        if (writable)
        {
            acts.Add(new LinkButton(FileLinks.At("rename", place.Id, _path), "files.rename", ButtonKind.Quiet) { IconName = Ic.Edit, InMenu = true });
            acts.Add(FileActs.Move());
        }
        acts.Add(FileActs.Copy());
        if (writable) acts.Add(new Button("files.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, FormId = "file-delete" });
        var bar = new ActionBar(null, null, [.. acts]) { Place = ActionPlace.Under, IconsWhenNarrow = true };
        page.Add(bar);          // base puts it into the pill of a computer and the bar of a phone
        page.Add(bar.Here);
        page.Add(FileActs.Posts(place, _path));
    }
}

/// <summary>The root of the editor: the form of the first state inside it, and what the script needs as attributes (the place, the path, the size read, the line ends, the words).</summary>
internal sealed class EdRoot(string place, string path, long size, bool crlf, string entry, string back, IComponent first) : IComponent
{
    private static readonly string[] Keys =
    [
        "files.edit.save", "files.edit.saved_now", "files.edit.find", "files.edit.replace", "files.edit.replace_all", "files.edit.next", "files.edit.previous",
        "files.edit.case", "files.edit.find_ph", "files.edit.replace_ph", "files.edit.no_match", "files.edit.n_of", "files.edit.line_col", "files.edit.unsaved", "files.edit.json_ok",
        "files.edit.json_bad", "files.edit.for_good", "files.edit.for_good_ok", "files.edit.draft", "files.edit.close_find", "files.edit.confirm_first", "files.edit.n_replaced", "files.edit.bytes", "files.edit.read_only",
    ];

    public void Write(ref Html h) => new TextEditor(Attributes, first).Write(ref h);

    private void Attributes(ref Html h)
    {
        h.Set(Attr.Id, "ed"); h.Set(Attr.Data("ed"), "1"); h.Set(Attr.Data("icons"), h.Icons.File);
        h.Set(Attr.Data("place"), place); h.Set(Attr.Data("path"), path); h.Set(Attr.Data("size"), size.ToString(System.Globalization.CultureInfo.InvariantCulture)); h.Set(Attr.Data("eol"), crlf ? "crlf" : "lf");
        h.Set(Attr.Data("entry"), entry); h.Set(Attr.Data("back"), back);
        FxTexts.Write(ref h, Keys.Concat(["err.files.changed", "err.files.not_found", "err.files.too_large", "err.files.machine_read_only", "err.files.read_only", "err.files.denied", "err.files.failed", "err.files.connection_lost", "err.files.rate_limited", "err.files.not_a_file", "err.files.busy"]));
    }
}
