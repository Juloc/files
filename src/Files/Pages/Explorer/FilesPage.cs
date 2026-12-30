using Base.Core;
using Base.Service;
using Base.Ui;
using Files.Links;
using Files.Trash;

namespace Files.Explorer;

/// <summary>
/// The file explorer (decision 144): plain pages. A folder, a place, a step of the way, the sort, the view, a page of a long folder, the start page, the recycle bin and the shared links are each an address the server writes; the browser's Back, reload and phone view
/// work as on any web site. The acts are links to pages of their own or posts of forms; <c>FilesPage.js</c> only adds what a page cannot do (files dropped in, rows dragged onto a folder, a few keys, copy, cut and paste, a woken NAS kept awake).
/// Everything a person may do in a place is the place's and its own choice (decision 139); this page only offers it and shows a refusal in words. A place that asks for a password or a host key is asked here (decision 7).
/// </summary>
[Page(FileLinks.Root, Permissions.Session, Workspace = Workspace.Files, MaxBody = 64 * 1024)]
// the explorer's services are Execute services that open their own connections; the start page asks the places, the settings, the pins, the usage, the recent files and, for "free space", each machine
[Budget(Calls = 12, Trips = 30, Kb = 500)]
public sealed partial class FilesPage(ReadPlaces places, OpenFolder open, ListFolder list, SearchFiles search, ReadPins readPins, ReadAiReleases readReleases, ListLinks listLinks,
    Base.Web.Settings.ReadPersonSettings own, Base.Web.Settings.SaveSettings saveOwn) : Page
{
    private const int PageRows = 100;

    private Guid _session;          // the sign-in: what was copied or cut belongs to it (FilesPage.js)
    private PlacesView _places = new([], new FilesConfig(FilesSettings.DefaultMaxMb, FilesSettings.DefaultPreviewMb));
    private IReadOnlyList<PinView> _pins = [];
    private IReadOnlyList<AiRelease> _released = [];
    private IReadOnlyList<LinkView> _links = [];
    private FolderLook _look = new("name", false, "details", false);
    private string _view = "";
    private string _place = "";
    private string _path = "/";
    private string _query = "";
    private string _info = "";
    private int _from = 1;
    private bool _wait;
    private bool _noWake;
    private bool _slow;
    private FolderView? _folder;
    private SearchView? _found;
    private Error? _error;

    public override async ValueTask Load(PageContext c)
    {
        if (!await Frame(c)) return;
        switch (_view)
        {
            case "start": await LoadStart(c); return;
            case "trash": await LoadTrash(c); return;
            case "links": await LoadLinks(c); return;
            default: await Open(c, null, null); return;
        }
    }

    /// <summary>What every view needs: the places, the look, the favourites and what the address says.</summary>
    private async Task<bool> Frame(PageContext c)
    {
        var all = await c.Run(places, default);
        if (!all.Ok) { c.Fail(all.Error!); return false; }
        _places = all.Value;
        _session = c.Caller?.SessionId ?? Guid.Empty;
        var kept = await c.Run(own, default);
        var saved = kept.Ok ? kept.Value : new Dictionary<string, string>();
        _look = FolderLook.Of(k => c.Query(k), k => saved.GetValueOrDefault("files.look." + k) is { } json ? System.Text.Json.JsonSerializer.Deserialize<string>(json) : null);
        await Remember(c, saved);
        _view = c.Query("view") is "start" or "trash" or "links" ? c.Query("view")! : "";
        _place = c.Query("place") ?? "";
        if (_view.Length == 0 && _place.Length == 0) _view = "start";
        _path = c.Query("path") is { Length: > 0 } p ? p : "/";
        _query = (c.Query("q") ?? "").Trim();
        _info = c.Query("info") ?? "";
        _from = Math.Max(1, c.QueryInt("page") ?? 1);
        _wait = c.Query("wait") == "1";
        _noWake = c.Query("nowake") is { Length: > 0 };
        if (await c.Run(readPins, default) is { Ok: true } pins) _pins = pins.Value;
        return true;
    }

    /// <summary>How a person looks at their files belongs to the account (decision 116): a sort, a view or the hidden files chosen by an address are kept for the next folder. A choice of the own look changes nothing else.</summary>
    private async Task Remember(PageContext c, IReadOnlyDictionary<string, string> saved)
    {
        var changes = new List<Base.Web.Settings.SettingChange>();
        void Note(string key, string? asked, string value)
        {
            if (asked is null || FilesLook.Change(key, value) is not { } change) return;
            if (saved.GetValueOrDefault("files.look." + key) != System.Text.Json.JsonSerializer.Serialize(value)) changes.Add(change);
        }
        Note("sort", c.Query("sort"), _look.Sort);
        Note("dir", c.Query("dir"), _look.Descending ? "-1" : "1");
        Note("view", c.Query("as"), _look.As);
        Note("hidden", c.Query("hidden"), _look.Hidden ? "1" : "0");
        if (changes.Count > 0) await c.Run(saveOwn, new([.. changes]));
    }

    /// <summary>Lists the folder (or searches it); a refusal of the place (a password, a key, an unknown place) is shown on the page, not as an error page.</summary>
    private async Task Open(PageContext c, string? password, string? acceptKey, string? login = null, bool remember = false, string? address = null, string? may = null)
    {
        if (_query.Length > 0 && !FilePlaces.IsDrive(_place))
        {
            var found = await c.Run(search, new SearchInput(_place, _path, _query));
            if (found.Ok) { _found = found.Value; return; }
            _error = found.Error;
            return;
        }
        // a slow place does not hold the page: a short, bounded wait, then a line and a link that waits longer (decisions 112 and 144)
        var result = password is not null || acceptKey is not null || login is not null
            ? await c.Run(list, new ListInput(_place, _path, password, acceptKey, login, remember, Address: address, ReadOnly: login is null || may is null ? null : may == FilePlace.Reads))
            : await c.Run(open, new OpenInput(_place, _path, Page: true, Long: _wait));
        if (result.Ok) { _folder = result.Value; _error = null; await ForFolder(c); return; }
        var here = _places.Places.FirstOrDefault(p => p.Id == _place);
        // the family NAS that sleeps cannot be reached: the question "wake it?" (decision 71); it comes back with nowake=1, so there is no circle
        if (here?.Nas == true && !_noWake && result.Error!.Code is "files.unreachable" or "files.timeout" or "files.connection_lost" or "files.slow") { c.Redirect("/files/wake?place=" + Uri.EscapeDataString(_place)); return; }
        if (result.Error!.Code == "files.slow") { _slow = true; return; }
        if (result.Error.Kind == ErrorKind.Unauthorized || result.Error.Code.StartsWith("stepup", StringComparison.Ordinal)) { c.Fail(result.Error); return; }
        _error = result.Error;
    }

    private async Task ForFolder(PageContext c)
    {
        if (!_folder!.Place.Root && await c.Run(readReleases, default) is { Ok: true } mine) _released = mine.Value;
        if (_info.Length > 0 && _folder.Entries.FirstOrDefault(e => e.Name == _info) is { IsOpenable: false } file && FilePlaces.IsLocal(_folder.Place.Id)
            && await c.Run(listLinks, new LinkQuery(_folder.Place.Id, file.Path)) is { Ok: true } links) _links = links.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        // "Undo" of a delete is the one button of a hint: it posts no field, so its verb stands in the address (the batch it names is the person's own, once)
        var verb = form.Get("do") is { Length: > 0 } d ? d : c.Query("do") == "undo" ? "undo" : "";
        var one = form.Get("one");
        if (verb.Length > 0 || one.Length > 0) return await Act(c, form, verb, one);
        // the retry of a place that asked for a password or a key: what was typed or the key that was confirmed travels in the body, never in the address
        if (!await Frame(c)) return PageResult.Again(FileErrors.Of("failed"));
        await Open(c, form.Get("password") is { Length: > 0 } p ? p : null, form.Get("accept") is { Length: > 0 } k ? k : null, form.Get("login") is { Length: > 0 } l ? l.Trim() : null, form.Get("remember") == "1", form.Get("address"), form.Get("access") is { Length: > 0 } may ? may : null);
        return _error is null ? PageResult.Render() : PageResult.Again(_error);
    }

    public override void Define(PageBody page)
    {
        page.SideSlot(new SidePlaces(_places.Places, _view.Length == 0 ? _place : "", _view.Length == 0 ? _folder?.Path ?? _path : "/", _pins, _view, Subfolders(), _folder?.Truncated == true, TreeActs));
        page.Layout("stack fx-page");
        switch (_view)
        {
            case "start": DefineStart(page); break;
            case "trash": DefineTrash(page); break;
            case "links": DefineLinks(page); break;
            default: DefineFolder(page); break;
        }
    }

    /// <summary>The folders in the open one for the side list's tree, by name; taken from the listing the page has, never read again.</summary>
    private List<RemoteEntry>? Subfolders() => _folder is null ? null : [.. _folder.Entries.Where(e => e.IsOpenable && (_look.Hidden || !e.Name.StartsWith('.')))
        .OrderBy(e => Files.Drive.DriveShared.NameKey(_place, e.Path) is null ? 1 : 0).ThenBy(e => e.Name, Comparer<string>.Create(RemotePath.NaturalCompare))];

    private static readonly Choice[] AccessChoices = [new(FilePlace.Writes, "files.access_write"), new(FilePlace.Reads, "files.access_read")];

    /// <summary>
    /// What a place says when it cannot be listed (decisions 69 and 70): the first opening asks for a user name and a password once and may remember them (<c>login_required</c>), a known login with a missing password asks for the password only (<c>password_required</c>),
    /// and a machine whose key changed is not opened unless the person says so (<c>host_key_changed</c>). A typed password is never written back into the page (NoEcho).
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
                        new El(Tag.Div, new LinkButton("/files?view=start", "files.changed_no", ButtonKind.Quiet), new Button("files.changed_go", ButtonKind.Danger) { IconName = Ic.Check }).Class("form-actions")));
            case "drive_connect":
                return new Card(null, new Notice("danger", new ProblemText(error)), new LinkButton(Files.Drive.DriveConnectPage.Manage, "files.drive.connect", ButtonKind.Primary) { IconName = Ic.External, OwnWindow = true });
            default:
                return new Card(null, new Notice("danger", new ProblemText(error)), new LinkButton(here, "files.try_again", ButtonKind.Quiet) { IconName = Ic.Refresh });
        }
    }
}
