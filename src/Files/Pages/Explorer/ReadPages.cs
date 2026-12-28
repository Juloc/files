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
/// Look at a file in the browser: an image, a PDF, a Word file (.docx), a spreadsheet (.xlsx, .csv), a video or a sound. Without script the page is a link to the preview address; with script ViewPage.js shows the file: an image is drawn,
/// a PDF is drawn by pdf.js, a Word file by docx-preview, a spreadsheet by read-excel-file (vendored libraries, decision 23, loaded only when such a file is opened), video and sound play in the browser's own player. The door sends only
/// the fixed list of types, with a type of its own choosing and a strict policy (<see cref="FilePreview"/>); it is no way to run a file as a page. <c>StyleNonce</c> is for the Word view: docx-preview's styles are made as a <c>&lt;style&gt;</c> element
/// by the script (SEC-02, decision 420).
/// </summary>
[Page(FileLinks.Root + "/view", Permissions.Session, Workspace = Workspace.Files, MaxBody = 4096, StyleNonce = true)]
[Budget(Calls = 4, Trips = 5, Kb = 100)]
public sealed class ViewPage(ReadEntry read, ReadPlaces places, Assets assets) : Page
{
    private IReadOnlyList<FilePlace> _places = [];
    private EntryView _view = default!;
    private string? _ticket;
    private Error? _problem;

    public override async ValueTask Load(PageContext c)
    {
        _ticket = c.Query("ticket");
        var result = await c.Run(read, new FileInput(c.Query("place"), c.Query("path")));
        if (!result.Ok) { _problem = FileProblems.Keep(c, result.Error!); return; }
        _view = result.Value;
        if (await c.Run(places, default) is { Ok: true } all) _places = all.Value.Places;
    }

    public override void Define(PageBody page)
    {
        if (_problem is { } problem) { FileProblems.Show(page, problem, FileLinks.Root); return; }
        var (place, entry, config) = (_view.Place, _view.Entry, _view.Config);
        var parent = FileLinks.Up(entry.Path);
        // draft 3C (decisions 88 and 89): base's page head is the heading of a computer, a phone has the name in the top bar (the script fills the slot), the phone's "⋮" takes the script's lines, the details are base's sheet
        page.TitleOf(entry.Name).Back(FileLinks.Folder(place.Id, parent)).TopBarSlot(new VwSlot()).HeadMenuSlot().SideSlot(new SidePlaces(_places, place.Id, parent)).Layout("stack fx-page");
        var type = FilePreview.ByName(entry.Name);
        var reason = type is null ? "preview_type" : FilePreview.Refuse(entry.Name, entry.Size, place.Root, config.PreviewBytes, config.MaxBytes);
        if (entry.Kind != RemoteKind.File && !(entry.Kind == RemoteKind.Link && entry.Resolved == RemoteKind.File)) reason = "not_a_file";
        if (reason is not null || type is null) { page.Add(new Card(null, new Notice("danger", new ProblemText(FileErrors.Of(reason ?? "preview_type"))), new ActionRow(new LinkButton(FileLinks.Folder(place.Id, parent), "files.vw.back", ButtonKind.Primary) { IconName = Ic.Left }))); return; }
        var src = FileLinks.Preview(place.Id, entry.Path, _ticket);
        // the first state: an image is drawn, anything else is a link to the browser's own player or reader; with script the viewer takes over (ViewPage.js)
        IComponent first = type.Kind == PreviewKind.Image
            ? new PreviewImage(src, entry.Name)
            : new Muted("files.view_hint");
        page.Add(new VwRoot(ViewLibraries.Of(assets), place.Id, entry.Path, entry.Name, type.Kind.ToString().ToLowerInvariant(), src, FileLinks.Folder(place.Id, parent), FileLinks.Download(place.Id, entry.Path, _ticket), place.Root,
            new ActionRow(new LinkButton(FileLinks.Folder(place.Id, parent), "files.vw.back", ButtonKind.Quiet) { IconName = Ic.Left }, new LinkButton(src, "files.view_open", ButtonKind.Primary) { IconName = Ic.External, NewTab = true }), first));
        page.Add(new BottomSheet("details", "files.vw.details", new VwDetails()));
        // "Copy to" and "Move to" of the viewer are the explorer's own post (decision 144): the page asks where to; the script names the file shown
        page.Add(new El(Tag.Div, new Form("/files/bulk?place=" + Uri.EscapeDataString(place.Id) + "&dir=" + Uri.EscapeDataString(parent), new HiddenField("do", "copy"), new HiddenField("p", entry.Path)) { Id = "vw-carry", Layout = "" }).Class("sr-only"));
    }
}

/// <summary>
/// The addresses of the vendored libraries the viewer loads when a file needs one (decision 113). Every file has an address of its own (base's <see cref="Assets"/>), so the script is told them and never makes one up; the two decoders pdf.js's worker asks for by
/// a folder and a name are answered by a door that leads to them (<see cref="ExplorerPaths.PdfDecoder"/>).
/// </summary>
public static class ViewLibraries
{
    public static readonly string[] Decoders = ["jbig2_nowasm_fallback.js", "openjpeg_nowasm_fallback.js"];

    private static readonly (string Key, string File)[] Files =
        [("pdf", "v/pdfjs/pdf.min.js"), ("pdfWorker", "v/pdfjs/pdf.worker.min.js"), ("zip", "v/jszip/jszip.min.js"), ("docx", "v/docx-preview/docx-preview.min.js"), ("xlsx", "v/read-excel-file/read-excel-file.js")];

    public static string Of(Assets assets) => System.Text.Json.JsonSerializer.Serialize(Files.ToDictionary(f => f.Key, f => assets.Url(f.File)).Append(new("decoders", ExplorerPaths.PdfDecoder[..^"{name}".Length])).ToDictionary());

    public static string? Decoder(Assets assets, string? name) => Decoders.Contains(name) ? assets.Url("v/pdfjs/wasm/" + name) : null;
}

/// <summary>The root of the viewer: the first state inside it and, as attributes, what the script needs (where the file is, what it is, the folder to go back to, the words).</summary>
internal sealed class VwRoot(string libraries, string place, string path, string name, string kind, string src, string back, string download, bool root, params IComponent[] first) : IComponent
{
    private static readonly string[] Keys =
    [
        "files.vw.back", "files.vw.prev", "files.vw.next", "files.vw.zoom_in", "files.vw.zoom_out", "files.vw.fit", "files.vw.actual", "files.vw.download", "files.vw.open_tab", "files.vw.n_of", "files.vw.broken",
        "files.vw.audio_label", "files.vw.video_label", "files.vw.zoom",
        "files.vw.loading", "files.vw.fit_width", "files.vw.page_prev", "files.vw.page_next", "files.vw.page", "files.vw.pdf_failed", "files.vw.pdf_password", "files.vw.docx_failed", "files.vw.xlsx_failed",
        "files.vw.unpacked", "files.vw.zip_invalid", "files.vw.sheets", "files.vw.sheet_info", "files.vw.sheet_cut", "files.vw.sheet_empty",
        "files.vw.share", "files.vw.more", "files.vw.close", "files.vw.sharing", "files.vw.share_title", "files.vw.share_text", "files.vw.share_days", "files.vw.share_day", "files.vw.share_week", "files.vw.share_month",
        "files.vw.share_create", "files.vw.share_ready", "files.vw.share_copy", "files.vw.share_copied", "files.vw.share_copy_failed",
        "files.vw.share_file", "files.fx.copy_to", "files.fx.move_to", "files.vw.full", "files.vw.details", "files.vw.swipe_hint", "files.vw.no_links", "files.fx.links_until", "files.fx.links_dl_n", "files.fx.links_dl_none", "files.fx.links_end", "files.fx.links_ended", "files.fx.nav_links", "files.vw.rename", "files.vw.delete", "files.renamed", "files.vw.f_name", "files.vw.f_type", "files.vw.f_size", "files.vw.f_modified", "files.vw.f_dims", "files.vw.f_place", "files.vw.place_mine", "files.vw.place_shared", "files.drive.shared_with_me",
        "files.vw.name_required", "files.vw.delete_ask", "files.vw.delete_forever", "files.vw.trashed_n", "files.vw.undo", "files.vw.restored_n",
    ];

    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Set(Attr.Id, "vw"); h.Class("vw"u8); h.Set(Attr.Data("vw"), "1"); h.Set(Attr.Data("icons"), h.Icons.File); h.Set(Attr.Data("libs"), libraries);
        h.Set(Attr.Data("place"), place); h.Set(Attr.Data("path"), path); h.Set(Attr.Data("name"), name); h.Set(Attr.Data("kind"), kind); h.Set(Attr.Data("src"), src); h.Set(Attr.Data("back"), back); h.Set(Attr.Data("download"), download);
        if (root) h.Set(Attr.Data("root"), "1");
        FxTexts.Write(ref h, Keys);
        FxTexts.Write(ref h, FxTexts.ErrorCodes.Select(c => "err.files." + c));
        foreach (var c in first) c.Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>The viewer's place in base's top bar, empty without script: the script stands its parts beside it (name, position, tools).</summary>
internal sealed class VwSlot : IComponent
{
    public void Write(ref Html h) { h.Open(Tag.Div); h.Set(Attr.Id, "vw-slot"); h.Close(Tag.Div); }
}

/// <summary>The body of the sheet "Details": the script writes the facts and links of the file shown.</summary>
internal sealed class VwDetails : IComponent
{
    public void Write(ref Html h) { h.Open(Tag.Div); h.Set(Attr.Id, "vw-details"); h.Class("stack"u8); h.Close(Tag.Div); }
}

internal sealed class PreviewImage(string src, string name) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Img); h.Class("file-image"u8); h.Set(Attr.Src, src); h.Set(Attr.Alt, name);
    }
}

/// <summary>
/// The question before a read on a place that works as ROOT (decision 3; the old JulOS asked in a prepared step with a token): what will be read, as whom, that it is written to the history. The post is the dangerous step: the question's button is the press
/// (AUTH-15, <c>Confirms</c>), and the answer is a one-time ticket (60 seconds) for exactly this place, action and path. A text and a view go on to their page with it; a download shows the link that carries it.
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
            "files.root_go", FileLinks.At("root", _place, _path) + "&do=" + Uri.EscapeDataString(_do), back, danger: false, icon: Ic.Shield, problem: Form.Problem) { Confirms = IssueRootTicket.Purpose });
    }
}
