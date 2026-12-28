using Base.Core;
using Base.Service;
using Base.Ui;

namespace Files.Explorer;

/// <summary>A new folder in the folder that is open (a dialog page, DIALOG-01). The service checks the name and the switch and writes the history; a refusal is shown at the field or at the top.</summary>
[Page(FileLinks.Root + "/new-folder", Permissions.Session, MaxBody = 8192)]
[Budget(Calls = 3, Trips = 3, Kb = 100)]
public sealed class NewFolderPage(MakeFolder make, UploadFile upload) : Page
{
    private string _place = "", _dir = "";
    private bool _file;

    public override ValueTask Load(PageContext c) { _place = c.Query("place") ?? ""; _dir = c.Query("dir") ?? ""; _file = c.Query("kind") == "file"; return ValueTask.CompletedTask; }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        await Load(c);
        if (_file)          // an empty file, made like an upload of nothing: an existing one is never replaced
        {
            using var nothing = new MemoryStream();
            var made = await c.Run(upload, new UploadInput(_place, _dir, form.Get("name"), false, nothing, 0));
            return made.Ok ? PageResult.Redirect(FileLinks.Folder(_place, _dir), "files.fx.file_made") : PageResult.Again(made.Error!);
        }
        var result = await c.Run(make, new MakeFolderInput(_place, _dir, form.Get("name")));
        return result.Ok ? PageResult.Redirect(FileLinks.Folder(_place, _dir), "files.folder_made") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "folder-form";
        var back = FileLinks.Folder(_place, _dir);
        var title = _file ? "files.fx.new_file" : "files.new_folder";
        page.Title(title).AddDialog(new DialogCard(title, back,
            [
                new ProblemNotice(Form.Problem),
                new Form(FileLinks.At("new-folder", _place, _dir, "dir") + (_file ? "&kind=file" : ""), new FormControl("name", "files.name", Form, maxLength: 255).Hints("off").Raw().Required()) { Id = id },
            ],
            [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button(_file ? "files.fx.create" : "files.make", ButtonKind.Primary) { FormId = id, IconName = Ic.Plus }]));
    }
}

/// <summary>Renames an entry inside its folder (moving into another folder is the copy and move of the chosen entries). A file may replace a file when the box says so; a folder and a link never replace and are never replaced.</summary>
[Page(FileLinks.Root + "/rename", Permissions.Session, MaxBody = 8192)]
[Budget(Calls = 3, Trips = 3, Kb = 100)]
public sealed class RenamePage(RenameEntry rename) : Page
{
    private string _place = "", _path = "";

    public override ValueTask Load(PageContext c) { _place = c.Query("place") ?? ""; _path = c.Query("path") ?? ""; return ValueTask.CompletedTask; }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _place = c.Query("place") ?? ""; _path = c.Query("path") ?? "";
        var result = await c.Run(rename, new RenameInput(_place, _path, form.Get("name"), form.Get("overwrite") == "1"));
        return result.Ok ? PageResult.Redirect(FileLinks.Folder(_place, FileLinks.Up(result.Value)), "files.renamed") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "rename-form";
        var back = FileLinks.Folder(_place, FileLinks.Up(_path));
        page.Title("files.rename").AddDialog(new DialogCard("files.rename", back,
            [
                new ProblemNotice(Form.Problem),
                new Muted(new El(Tag.Code, new Text(RemotePath.Shorten(_path, 200)))),
                new Form(FileLinks.At("rename", _place, _path), new FormControl("name", "files.new_name", Form, maxLength: 255, start: RemotePath.NameOf(_path)).Hints("off").Raw().Required(), new FormCheck("overwrite", "files.rename_overwrite", Form)) { Id = id },
            ],
            [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("files.rename_go", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }]));
    }
}

/// <summary>
/// Upload files into the folder that is open. The form (the base's file drop) posts the files to this page, which works without script and takes what a form can carry (at most 256 MiB in all); the script <c>UploadPage.js</c> sends a file of ANY size
/// (up to the setting) as the raw body to the upload door instead (<see cref="ExplorerPaths.Upload"/>), with a progress bar. Both end in <see cref="UploadFile"/>: the name is checked, the file arrives under a temporary name and is renamed when all of it is there.
/// </summary>
[Page(FileLinks.Root + "/upload", Permissions.Session, MaxBody = 256 * 1024 * 1024)]
[Budget(Calls = 3, Trips = 3, Kb = 100)]
public sealed class UploadPage(UploadFile upload) : Page
{
    private string _place = "", _dir = "";
    private Error? _failed;

    /// <summary>The script that sent a file to the door comes back here with the code of a refusal (<c>?failed=too_large</c>); only a code of the list is shown, in its words.</summary>
    public override ValueTask Load(PageContext c)
    {
        _place = c.Query("place") ?? ""; _dir = c.Query("dir") ?? "";
        if (c.Query("failed") is { Length: > 0 } code && FileErrors.Known(code)) _failed = FileErrors.Of(code);
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _place = c.Query("place") ?? ""; _dir = c.Query("dir") ?? "";
        var files = c.Request.Form.Files.Where(f => f.Name == "file").ToList();
        if (files.Count == 0) return PageResult.Again(FileErrors.Of("invalid_request"));
        foreach (var file in files)
        {
            await using var body = file.OpenReadStream();
            var result = await c.Run(upload, new UploadInput(_place, _dir, Path.GetFileName(file.FileName), false, body, file.Length));
            if (!result.Ok) return PageResult.Again(result.Error!);
        }
        return PageResult.Redirect(FileLinks.Folder(_place, _dir), files.Count == 1 ? "files.uploaded_one" : "files.uploaded_many");
    }

    public override void Define(PageBody page)
    {
        var back = FileLinks.Folder(_place, _dir);
        var action = FileLinks.At("upload", _place, _dir, "dir");
        page.Title("files.upload").AddDialog(new DialogCard("files.upload", back,
            [new ProblemNotice(_failed ?? Form.Problem), new Muted(new Say("files.upload_into", ("folder", _dir))), new FileDrop(action, "file") { Multiple = true, SendOnChoose = true, HintKey = "files.upload_hint", SubmitKey = "files.upload_go" }, new UploadMeta(_place, _dir)],
            [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }]));
    }
}

/// <summary>The few facts the upload script needs, as data attributes of one element (the script reads no other place): the door's address, the place and the folder, the page to go to afterwards.</summary>
internal sealed class UploadMeta(string place, string dir) : IComponent
{
    private static readonly Attr DataDoor = Attr.Data("door"), DataPlace = Attr.Data("place"), DataDir = Attr.Data("dir"), DataBack = Attr.Data("back"), DataOwn = Attr.Data("own");

    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("upload-meta"u8); h.Flag(Attr.Hidden); h.Set(DataDoor, ExplorerPaths.Upload); h.Set(DataPlace, place); h.Set(DataDir, dir); h.Set(DataBack, FileLinks.Folder(place, dir));
        if (FilePlaces.IsLocal(place)) h.Set(DataOwn, "1");
        FxTexts.Write(ref h, ["files.fx.replace_text", "files.fx.replace_gone"]);
        h.Close(Tag.Div);
    }
}
