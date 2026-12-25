using Base.Core;
using Base.Service;
using Base.Ui;

namespace Files.Explorer;

/// <summary>
/// The file explorer (decision 1): the places of the person (the shared folder, and the machines the host engine offers) and, in one of them, a folder. A WORKSPACE page (PAGE-01 names the file explorer as one of the four things that are script by nature),
/// but its first state is the whole explorer, written by the server: browse, open a folder, choose entries and copy, move or delete them, make a folder, upload, search the shared folder; the optional script only adds the upload of files of any size
/// (<c>FilesPage.js</c> sends the raw body to the upload door). Everything a person may do in a place is the place's and the switch "Write files" (decision 3); this page only offers it and shows a refusal in words.
/// A place that asks for a password or a host key is asked here: the password is typed for this one listing and never kept (decision 7).
/// </summary>
[Page(FileLinks.Root, Permissions.Session, Workspace = Workspace.Files, MaxBody = 8192)]
// the explorer's services are Execute services that open their own connections (a transfer holds no transaction): the places and the settings, the listing's settings, the history line of a refusal, and the second round of a retry (password, host key)
[Budget(Calls = 4, Trips = 9, Kb = 100)]
public sealed class FilesPage(ReadPlaces places, ListFolder list, OpenFolder open, SearchFiles search, Base.Web.Settings.ReadPersonSettings own) : Page
{
    private const int PageRows = 100;

    private PlacesView _places = new([], new FilesConfig(FilesSettings.DefaultMaxMb, FilesSettings.DefaultPreviewMb));
    private string _place = "";
    private string _path = "";
    private string _query = "";
    private int _from;
    private FolderView? _folder;
    private SearchView? _found;
    private Error? _error;
    private bool _slow;
    private bool _plain;
    private readonly List<IComponent> _actions = [];
    private string _look = "{}";
    private ListPlace? _pages;

    public override async ValueTask Load(PageContext c)
    {
        _plain = c.Query("plain") is { Length: > 0 };
        _pages = ListPlace.Of(c, "files", 0);          // the rows per page of this browser; how many rows there are says the script
        var all = await c.Run(places, default);
        if (!all.Ok) { c.Fail(all.Error!); return; }
        _places = all.Value;
        if (await c.Run(own, default) is { Ok: true } kept) _look = FilesLook.Of(kept.Value);
        _place = c.Query("place") ?? "";
        if (_place.Length == 0 && _places.Places.Count > 0) _place = _places.Places[0].Id;
        _path = c.Query("path") ?? "";
        _query = (c.Query("q") ?? "").Trim();
        _from = Math.Max(0, c.QueryInt("from") ?? 0);
        if (_place.Length == 0) return;
        await Open(c, null, null);
    }

    /// <summary>Lists the folder (or searches it); a refusal of the place (a password, a key, an unknown place) is shown on the page, not as an error page.</summary>
    private async Task Open(PageContext c, string? password, string? acceptKey, string? login = null, bool remember = false, string? address = null, string? may = null)
    {
        if (_query.Length > 0 && FilePlaces.IsLocal(_place))
        {
            var found = await c.Run(search, new SearchInput(_place, _path, _query));
            if (found.Ok) { _found = found.Value; _folder = null; return; }
            _error = found.Error;
            return;
        }
        // without script (?plain=1) and with something typed the page waits for the place; else the script reads on, so a slow place does not hold the page (decision 112)
        var result = _plain || password is not null || acceptKey is not null || login is not null
            ? await c.Run(list, new ListInput(_place, _path, password, acceptKey, login, remember, Address: address, ReadOnly: login is null || may is null ? null : may == FilePlace.Reads)) : await c.Run(open, new OpenInput(_place, _path, Page: true));
        if (!result.Ok && result.Error!.Code == "files.slow") { _slow = true; return; }
        if (result.Ok) { _folder = result.Value; _error = null; return; }
        if (result.Error!.Kind == ErrorKind.Unauthorized || result.Error.Code.StartsWith("stepup", StringComparison.Ordinal)) { c.Fail(result.Error); return; }
        _error = result.Error;
    }

    /// <summary>The retry of a place that asked for a password or a key: the form of the card posts here with what was typed or the key that was confirmed.</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _place = c.Query("place") ?? "";
        _path = c.Query("path") ?? "";
        await Open(c, form.Get("password") is { Length: > 0 } p ? p : null, form.Get("accept") is { Length: > 0 } k ? k : null, form.Get("login") is { Length: > 0 } l ? l.Trim() : null, form.Get("remember") == "1", form.Get("address"), form.Get("access") is { Length: > 0 } may ? may : null);
        if (_error is not null) return PageResult.Again(_error);
        var all = await c.Run(places, default);
        if (!all.Ok) return PageResult.Again(all.Error!);
        _places = all.Value;
        if (await c.Run(own, default) is { Ok: true } kept) _look = FilesLook.Of(kept.Value);
        return PageResult.Render();
    }

    private TableSelection<RemoteEntry>? _choose;

    public override void Define(PageBody page)
    {
        // the explorer fills the page (decision 16): no head of its own; its first state is everything below, which the script replaces when it runs
        // a refusal of the place (a password, a key), a plain page asked for (?plain=1) and no place at all are the server's own page: no slot for the explorer's bar, else a phone's bar would stand empty
        var plain = _error is not null || _plain || _places.Places.Count == 0;
        page.Title("files.title").Layout(plain ? _error is not null ? "narrow stack" : "stack" : "stack fx-page");
        page.SideSlot(plain ? new SidePlaces(_places.Places, _place) : new FxSide());
        if (!plain) page.TopBarSlot(new FxTabsSlot()).HeadMenuSlot();      // base's page head is the heading of a computer (decision 89); the script names it after the folder
        var first = new List<IComponent>();
        if (_places.Places.Count == 0) first.Add(new Card(null, new EmptyState("folder", "files.no_places", "files.no_places_text")));
        else
        {
            first.Add(new PlaceBar(_places.Places, _place));
            if (_error is { } error) first.Add(ProblemCard(error));
            else if (_found is { } found) SearchResults(first, found);
            else if (_folder is { } folder) Folder(first, folder);
            else if (_slow) first.Add(new Card(null, new Muted("files.slow"), new LinkButton(FileLinks.Folder(_place, _path) + "&plain=1", "files.slow_go", ButtonKind.Quiet)));
        }
        // the actions of the page stand in the first state itself, not in the frame's action bar: the frame would write them into the top bar as well, beside the explorer's own pill and "+"
        // (the script replaces the whole first state; without script these links and the table's own bulk buttons are the way, PAGE-01)
        if (_actions.Count > 0) first.Insert(1, new El(Tag.Div, [.. _actions]).Class("cluster"));
        page.Add(new FxRoot(plain, _look, _pages, [.. first]));          // plain: the script leaves it alone
    }

    private static readonly Choice[] AccessChoices = [new(FilePlace.Writes, "files.access_write"), new(FilePlace.Reads, "files.access_read")];

    /// <summary>
    /// What a place says when it cannot be listed (decisions 69 and 70): the first opening asks for a user name and a password once and may remember them (<c>login_required</c>), a known login with a missing password asks for the password only (<c>password_required</c>),
    /// and a machine whose key changed is not opened unless the person says so (<c>host_key_changed</c>). A form on the page works without script; the script shows the same content in a dialog. A typed password is never written back into the page (NoEcho).
    /// </summary>
    private IComponent ProblemCard(Error error)
    {
        var here = FileLinks.Folder(_place, _path);
        var code = error.Code.StartsWith("files.", StringComparison.Ordinal) ? error.Code[6..] : error.Code;
        var name = _places.Places.FirstOrDefault(p => p.Id == _place)?.Name ?? "";
        IComponent Heading(string key) => new El(Tag.H2, new Say(key, ("name", name))).Class("ct");
        var where = error.Fields?.ContainsKey("address") == true;          // the name of the machine is not found: the card asks for its address too (decision 137)
        if (where && code is ("unreachable" or "timeout")) code = "login_required";
        switch (code)
        {
            case "login_required" or "password_required" or "logon_failed":
                var first = code != "password_required";
                return new Card(null,
                    Heading("files.login_title"),
                    new ProblemNotice(Form.Problem),
                    new Muted(first ? "files.login_text" : "files.password_text"),
                    new Form(here,
                        where ? new FormControl("address", "files.machine_address", Form, maxLength: 260).Hint("files.login_address_hint").Hints("off").Raw().Required() : new Nothing(),
                        first ? new FormControl("login", "files.login", Form, maxLength: 128).Hints("username").Raw().Required() : new Nothing(),
                        new FormControl("password", "files.password", Form, ControlKind.Password, maxLength: 256).Hints("current-password").NoEcho().Required(),
                        first ? new FormSegmented("access", "files.access", Form, AccessChoices, FilePlace.Writes) : new Nothing(),          // decision 139
                        new FormCheck("remember", "files.remember", Form, start: true),
                        new Button("files.login_go") { IconName = Ic.Lock }));
            case "host_key_changed":
                var fields = error.Fields ?? new Dictionary<string, string>();
                return new Card(null,
                    Heading("files.changed_title"),
                    new ProblemNotice(Form.Problem),
                    new Notice("danger", new Say("files.changed_text", ("name", name))),
                    new Form(here, new HiddenField("accept", fields.GetValueOrDefault("key") ?? ""),
                        new El(Tag.Div, new LinkButton(FileLinks.Root, "files.changed_no", ButtonKind.Quiet) { Back = true }, new Button("files.changed_go", ButtonKind.Danger) { IconName = Ic.Check }).Class("form-actions")));
            case "drive_connect":
                return new Card(null, new Notice("danger", new ProblemText(error)), new LinkButton(Files.Drive.DriveConnectPage.Manage, "files.drive.connect", ButtonKind.Primary) { IconName = Ic.External, OwnWindow = true });
            default:
                return new Card(null, new Notice("danger", new ProblemText(error)));
        }
    }

    private void Folder(List<IComponent> page, FolderView view)
    {
        var place = view.Place.Id;
        if (view.Place.Root) page.Add(new Notice("warn", new T("files.root_notice")));
        if (view.Place.Id == FilePlaces.SharedId) page.Add(new Notice("info", new T("files.shared_notice")));
        else if (PlaceAccess.Refusal(view.Place) is { } refusal)
        {
            page.Add(new Notice("info", new T("err.files." + refusal)));
            if (view.Place.Access is not null) _actions.Add(new PostButton(FileLinks.Root + "/machines/access?id=" + Uri.EscapeDataString(place), "files.fx.access_allow") { Kind = ButtonKind.Primary, Mini = false, IconName = Ic.Edit, Fields = [("access", FilePlace.Writes)] });
        }
        var folder = view.Path;
        page.Add(FileCrumbs.Of(view.Place, folder));
        if (FilePlaces.IsDrive(place)) _actions.Add(new LinkButton(Files.Drive.DriveConnectPage.Manage, "files.drive.manage", ButtonKind.Quiet) { IconName = "sliders", OwnWindow = true });
        if (view.Writable)
        {
            _actions.Add(new LinkButton(FileLinks.At("new-folder", place, folder, "dir"), "files.new_folder", ButtonKind.Quiet) { IconName = Ic.Plus });
            _actions.Add(new LinkButton(FileLinks.At("upload", place, folder, "dir"), "files.upload", ButtonKind.Primary) { IconName = "upload" });
        }
        if (view.Searchable) page.Add(SearchBar(place, folder, ""));
        var rows = view.Entries.Skip(_from).Take(PageRows).ToList();
        var columns = new Column<RemoteEntry>[]
        {
            new("files.col.name", (ref Html h, RemoteEntry e) => EntryName(ref h, place, e)) { Wrap = true, Link = (ref Html h, RemoteEntry e) => h.Set(Attr.Href, e.IsOpenable ? FileLinks.Folder(place, e.Path) : FileLinks.Entry(place, e.Path)) },
            new("files.col.size", static (ref Html h, RemoteEntry e) => { if (e.Kind == RemoteKind.File && e.Size >= 0) h.Bytes(e.Size); }) { End = true, From = ColumnFrom.M },
            new("files.col.modified", static (ref Html h, RemoteEntry e) => { if (e.Modified > DateTimeOffset.UnixEpoch) h.At(e.Modified); }) { From = ColumnFrom.M },
        };
        var table = new Table<RemoteEntry>(rows, columns, "files.empty_folder") { Explorer = true, LabelKey = "files.title", Empty = new EmptyState("folder", "files.empty_folder", "files.empty_folder_text") };
        if (view.Writable)
        {
            var choose = _choose = new TableSelection<RemoteEntry>($"/files/bulk?place={Uri.EscapeDataString(place)}&dir={Uri.EscapeDataString(folder)}", "p", static (ref Html h, RemoteEntry e) => h.Set(Attr.Value, e.Path),
                new BulkAction("files.copy", "copy", "copy"), new BulkAction("files.move", "move", "arrows"), new BulkAction("files.delete", "delete", Ic.Trash, ButtonKind.QuietDanger));
            table = new Table<RemoteEntry>(rows, columns, "files.empty_folder") { Explorer = true, LabelKey = "files.title", Selection = choose, Empty = new EmptyState("folder", "files.empty_folder", "files.empty_folder_text") };
        }
        page.Add(table);
        if (view.Truncated) page.Add(new Notice("warn", new T("files.truncated")));
        if (view.Hidden > 0) page.Add(new Muted("files.hidden"));
        var next = _from + PageRows < view.Entries.Count ? FileLinks.Folder(place, folder, _from + PageRows) : null;
        page.Add(new Pager(next));
    }

    private static Toolbar SearchBar(string place, string folder, string query) =>
        new("files.search_label", FileLinks.Root) { SearchValue = query, SearchPlaceholderKey = "files.search_placeholder", Keep = [("place", place), ("path", folder)] };

    private static void EntryName(ref Html h, string place, RemoteEntry e)
    {
        Icon.Write(ref h, e.IsOpenable ? "folder" : "file");
        h.Text(" ");
        Files.Drive.DriveShared.WriteName(ref h, place, e.Path, e.Name);
        if (e.Kind == RemoteKind.Link) { h.Text(" "); Badge.Write(ref h, "files.link", ""); }
    }

    private void SearchResults(List<IComponent> page, SearchView found)
    {
        var place = found.Place.Id;
        page.Add(FileCrumbs.Of(found.Place, found.Path));
        page.Add(SearchBar(place, found.Path, found.Query));
        var columns = new Column<RemoteEntry>[]
        {
            new("files.col.name", (ref Html h, RemoteEntry e) => EntryName(ref h, place, e)) { Wrap = true, Link = (ref Html h, RemoteEntry e) => h.Set(Attr.Href, e.IsDirectory ? FileLinks.Folder(place, e.Path) : FileLinks.Entry(place, e.Path)) },
            new("files.col.where", (ref Html h, RemoteEntry e) => h.Text(FileLinks.Up(e.Path))) { From = ColumnFrom.M },
            new("files.col.size", static (ref Html h, RemoteEntry e) => { if (e.Kind == RemoteKind.File && e.Size >= 0) h.Bytes(e.Size); }) { End = true, From = ColumnFrom.M },
        };
        page.Add(new Table<RemoteEntry>(found.Results, columns, "files.search_none") { Explorer = true, LabelKey = "files.search_results", Empty = new EmptyState("search", "files.search_none", "files.search_none_text") });
        if (found.Truncated) page.Add(new Notice("warn", new T("files.search_truncated")));
    }
}
