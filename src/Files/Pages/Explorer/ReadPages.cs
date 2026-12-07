using Base.Core;
using Base.Service;
using Base.Ui;

namespace Files.Explorer;

/// <summary>
/// The text of a file, up to 1 MiB, only text (the service refuses a file with a NUL byte or bytes that are no UTF-8). The text is written as text in a <c>pre</c>, never as markup (SEC-05). There is no editor in the new JulOS (decision 10); a file is changed
/// on the machine or uploaded again. On a root place the address carries the one-time ticket of <see cref="RootPage"/>; without it the service refuses.
/// </summary>
[Page(FileLinks.Root + "/text", Permissions.Session, Workspace = Workspace.Files, MaxBody = 4096)]
[Budget(Calls = 3, Trips = 3, Kb = 2048)]
public sealed class TextPage(ReadFileText read) : Page
{
    private TextView _view = default!;
    private Error? _problem;
    private string _back = FileLinks.Root;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new FileInput(c.Query("place"), c.Query("path"), c.Query("ticket")));
        if (!result.Ok) { _problem = FileProblems.Keep(c, result.Error!); _back = FileLinks.Entry(c.Query("place") ?? "", c.Query("path") ?? ""); return; }
        _view = result.Value;
    }

    public override void Define(PageBody page)
    {
        if (_problem is { } problem) { FileProblems.Show(page, problem, _back); return; }
        var parent = FileLinks.Up(_view.Path);
        page.TitleOf(RemotePath.NameOf(_view.Path)).Back(FileLinks.Entry(_view.Place.Id, _view.Path));
        page.Add(FileCrumbs.Of(_view.Place, parent));
        if (_view.Place.Root) page.Add(new Notice("warn", new T("files.root_notice")));
        page.Add(new Card(null, new TextBlock(_view.Text)));
        if (_view.Truncated) page.Add(new Notice("warn", new T("files.text_truncated")));
    }
}

internal sealed class TextBlock(string text) : IComponent
{
    public void Write(ref Html h) { h.Open(Tag.Pre); h.Class("file-text"u8); h.Text(text); h.Close(Tag.Pre); }
}

/// <summary>
/// Look at a file in the browser: an image is drawn from the preview door; a video, a sound or a PDF is opened at the preview address in a tab of its own, where the browser's own player or reader shows it (the old JulOS carried a viewer made of vendored
/// libraries; the new one has no package and no build step, decision 10). The door sends only the fixed list of types, with a type of its own choosing and a strict policy (<see cref="FilePreview"/>); it is no way to run a file as a page.
/// </summary>
[Page(FileLinks.Root + "/view", Permissions.Session, Workspace = Workspace.Files, MaxBody = 4096)]
[Budget(Calls = 3, Trips = 3, Kb = 100)]
public sealed class ViewPage(ReadEntry read) : Page
{
    private EntryView _view = default!;
    private string? _ticket;
    private Error? _problem;

    public override async ValueTask Load(PageContext c)
    {
        _ticket = c.Query("ticket");
        var result = await c.Run(read, new FileInput(c.Query("place"), c.Query("path")));
        if (!result.Ok) { _problem = FileProblems.Keep(c, result.Error!); return; }
        _view = result.Value;
    }

    public override void Define(PageBody page)
    {
        if (_problem is { } problem) { FileProblems.Show(page, problem, FileLinks.Root); return; }
        var (place, entry, config) = (_view.Place, _view.Entry, _view.Config);
        page.TitleOf(entry.Name).Back(FileLinks.Entry(place.Id, entry.Path));
        page.Add(FileCrumbs.Of(place, FileLinks.Up(entry.Path)));
        var type = FilePreview.ByName(entry.Name);
        var reason = type is null ? "preview_type" : FilePreview.Refuse(entry.Name, entry.Size, place.Root, config.PreviewBytes, config.MaxBytes);
        if (entry.Kind != RemoteKind.File && !(entry.Kind == RemoteKind.Link && entry.Resolved == RemoteKind.File)) reason = "not_a_file";
        if (reason is not null || type is null) { page.Add(new Card(null, new Notice("danger", new ProblemText(FileErrors.Of(reason ?? "preview_type"))))); return; }
        var src = FileLinks.Preview(place.Id, entry.Path, _ticket);
        if (type.Kind == PreviewKind.Image) page.Add(new Card(null, new PreviewImage(src, entry.Name)));
        else page.Add(new Card("files.view_title", new Muted("files.view_hint"), new ActionRow(new LinkButton(src, "files.view_open", ButtonKind.Primary) { IconName = Ic.External, NewTab = true })));
    }
}

internal sealed class PreviewImage(string src, string name) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Img); h.Class("file-image"u8); h.Set(Attr.Src, src); h.Set(Attr.Alt, name);
    }
}

/// <summary>
/// The question before a read on a place that works as ROOT (decision 3; the old JulOS asked in a prepared step with a token): what will be read, as whom, that it is written to the history. The post is the dangerous step: the base asks for a fresh proof
/// (AUTH-15), which is SPENT by this one read, and the answer is a one-time ticket (60 seconds) for exactly this place, action and path. A text and a view go on to their page with it; a download shows the link that carries it.
/// </summary>
[Page(FileLinks.Root + "/root", Permissions.Session, MaxBody = 4096)]
[Budget(Calls = 3, Trips = 3, Kb = 100)]
public sealed class RootPage(IssueRootTicket issue) : Page
{
    private string _place = "", _path = "", _do = "";
    private string? _ticket;

    public override ValueTask Load(PageContext c) { Read(c); return ValueTask.CompletedTask; }

    private void Read(PageContext c) { _place = c.Query("place") ?? ""; _path = c.Query("path") ?? ""; _do = c.Query("do") ?? ""; }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        Read(c);
        var result = await c.Run(issue, new RootReadInput(_place, _path, _do));
        if (!result.Ok) return PageResult.Again(result.Error!);
        _ticket = result.Value;
        return _do switch
        {
            RootActions.Text => PageResult.Redirect(FileLinks.At("text", _place, _path, ticket: _ticket)),
            RootActions.Preview => PageResult.Redirect(FileLinks.At("view", _place, _path, ticket: _ticket)),
            _ => PageResult.Render(),
        };
    }

    public override void Define(PageBody page)
    {
        var back = FileLinks.Entry(_place, _path);
        if (_ticket is { } ticket)
        {
            page.Title("files.root_ready_title").AddDialog(new DialogCard("files.root_ready_title", back,
                [new Muted("files.root_ready_text"), new ActionRow(new LinkButton(FileLinks.Download(_place, _path, ticket), "files.download", ButtonKind.Primary) { IconName = "download" })],
                [], [new LinkButton(back, "common.close", ButtonKind.Quiet) { IconName = Ic.X }]));
            return;
        }
        page.Title("files.root_title").AddDialog(new ConfirmDialog("files.root_title",
            [new Muted(new El(Tag.Code, new Text(RemotePath.Shorten(_path, 200)))), new Muted("files.root_text"), new Muted("files.root_text_" + (RootActions.Ok(_do) ? _do : "download"))],
            "files.root_go", FileLinks.At("root", _place, _path) + "&do=" + Uri.EscapeDataString(_do), back, danger: false, icon: Ic.Shield, problem: Form.Problem));
    }
}
