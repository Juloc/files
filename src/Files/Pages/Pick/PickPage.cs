using System.Text.Json;
using Base.Core;
using Base.Service;
using Base.Ui;
using Files.Drive;
using Files.Explorer;

namespace Files.Pick;

/// <summary>
/// The pick window of other apps (decision 74, the contract <c>files.pick</c>): the explorer's places, folders and files as the inner part of a dialog, with a check box on each file, "Abbrechen" and "Anhängen". An app shows it in an iframe (<c>/pick?app=mail&amp;multiple=1&amp;accept=image/*</c>);
/// the page may be framed only by the origin of that connected app (<see cref="PickFraming"/>), any other <c>app</c> gets a plain "not connected" page that nobody may frame. It is a page without script (links and a form), and the script <c>PickPage.js</c> only sends the answer
/// to the window that holds it, to the exact origin of the app. Public, because the cookie of a session is <c>SameSite=Strict</c> and does not reach a frame on another site: such a visit says so and offers the same address as a window of its own. Never a root place:
/// not in the list of places, not as a place of the address, not in a ticket. Pressing "Anhängen" makes the tickets (<see cref="GivePick"/>); the files are read later, when the app redeems them.
/// With <c>source=drive</c> (decision 79) the window is the person's Google Drive alone, in one of three states: no Google client yet; not connected ("Google verbinden" opens <c>/drive/connect</c> in a window of its own, then this frame goes on by itself);
/// folders and files. Without <c>source</c> the place <c>drive</c> is left out, so nothing stands twice. A person without a hub subject is told to connect their account with JulOS and sees nothing (contract, after the review).
/// </summary>
[Page(PickLinks.PickRoute, PageAttribute.Public, MaxBody = 16384)]
[Budget(Calls = 3, Trips = 8, Kb = 100)]
public sealed class PickPage(FindPickApp find, ReadPickPlaces places, ListFolder list, GivePick give, ReadDriveState drive) : Page
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private PickApp? _app;
    private bool _signedIn, _cancelled, _multiple, _fromDrive, _unlinked;
    private DriveState? _drive;
    private string _accept = "", _place = "", _path = "/", _appName = "";
    private IReadOnlyList<FilePlace> _places = [];
    private FolderView? _folder;
    private Error? _error;
    private IReadOnlyList<PickedFile>? _given;
    private string _here = "/";

    private async ValueTask Prepare(PageContext c)
    {
        _appName = c.Query("app") ?? "";
        _multiple = c.Query("multiple") == "1";
        _fromDrive = c.Query("source") == FilePlaces.DriveId;
        _accept = c.Query("accept") is { Length: <= 1000 } a ? a : "";
        _cancelled = c.Query("cancel") == "1";
        _here = c.Here;
        _signedIn = c.Caller is not null;
        var found = await c.Run(find, new AppAsk(_appName, PickScopes.Pick));
        _app = found.Ok ? found.Value.App : null;
        PickFraming.Set(c.Request.HttpContext, _app?.Origin);
    }

    public override async ValueTask Load(PageContext c)
    {
        await Prepare(c);
        if (_app is not null && PickSignIn.Needed(c)) { c.Redirect(PickSignIn.Address(c.Here)); return; }
        if (_app is null || _cancelled || !_signedIn) return;
        await Browse(c);
    }

    /// <summary>The places of the person without a root place, the one that is open and its folder; a refusal of the place is shown on the page.</summary>
    private async Task Browse(PageContext c)
    {
        if (_fromDrive) { await BrowseDrive(c); return; }
        var all = await c.Run(places, default);
        if (!all.Ok) { _error = all.Error; return; }
        _unlinked = !all.Value.Linked;
        _places = [.. all.Value.Places.Where(p => !p.Root && p.Id != FilePlaces.DriveId)];
        var wanted = c.Query("place") ?? "";
        _place = _places.Any(p => p.Id == wanted) ? wanted : _places.FirstOrDefault()?.Id ?? "";
        _path = c.Query("path") is { Length: > 0 } p ? p : "/";
        if (_place.Length == 0) return;
        var result = await c.Run(list, new ListInput(_place, _path));
        if (result.Ok && !result.Value.Place.Root) _folder = result.Value;
        else _error = result.Ok ? FileErrors.Of("pick_root") : result.Error;
    }

    /// <summary>The Drive window: its state first, the folder only for a person who is connected. A connection that ends while the folder is asked is the "not connected" state.</summary>
    private async Task BrowseDrive(PageContext c)
    {
        var state = await c.Run(drive, default);
        if (!state.Ok) { _error = state.Error; return; }
        _drive = state.Value;
        _unlinked = !_drive.Linked;
        if (_unlinked || !_drive.HasClient || !_drive.Connected) return;
        _place = FilePlaces.DriveId;
        _path = c.Query("path") is { Length: > 0 } p ? p : "/";
        var result = await c.Run(list, new ListInput(_place, _path));
        if (result.Ok) _folder = result.Value;
        else if (result.Error!.Code == "files.drive_connect") _drive = _drive with { Connected = false };
        else _error = result.Error;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        await Prepare(c);
        if (_app is null || !_signedIn) return PageResult.Render();
        var given = await c.Run(give, new GiveInput(_appName, _fromDrive ? FilePlaces.DriveId : c.Query("place"), [.. form.GetAll("p")], _accept, _multiple));
        if (given.Ok) _given = given.Value;
        else _error = given.Error;
        if (_given is null) await Browse(c);
        return PageResult.Render();
    }

    private string Link(string? place, string? path) =>
        PickLinks.Of(PickLinks.PickRoute, [("app", _appName), ("multiple", _multiple ? "1" : null), ("accept", _accept), ("source", _fromDrive ? FilePlaces.DriveId : null), ("place", place), ("path", path)]);

    public override void Define(PageBody page)
    {
        page.Door().Title("files.pick.title");
        if (_app is null) { page.Add(new PickFrame("pick", null, null, new El(Tag.Div, Notice.Danger("files.pick.not_connected"), new Muted("files.pick.not_connected_text")).Class("pick-body").Class("stack"))); return; }
        if (_cancelled) { page.Add(new PickFrame("pick", _app.Origin, null, Body(Notice.Info("files.pick.cancelled")))); return; }
        if (!_signedIn)
        {
            page.Add(new PickFrame("pick", _app.Origin, null, Body(Notice.Info("files.pick.popup_text"), new PickPopupLink(_here))) { SignedIn = false });
            return;
        }
        if (_given is { } files)
        {
            var json = JsonSerializer.Serialize(new { files = files.Select(f => new { ticket = f.Ticket, name = f.Name, size = f.Size, type = f.Type }) }, Web);
            page.Add(new PickFrame("pick", _app.Origin, json, Body(Notice.Ok("files.pick.done"))));
            return;
        }
        if (_unlinked)
        {
            // no hub subject, no file for another app: one sentence, nothing listed
            page.Add(new PickFrame("pick", _app.Origin, null, PickNoSubject.Parts(PickLinks.Of(PickLinks.PickRoute, [("app", _appName), ("cancel", "1")]))));
            return;
        }
        if (_drive is { } state && !(state.HasClient && state.Connected))
        {
            if (!state.HasClient) page.Add(new PickFrame("pick", _app.Origin, null, Body(Notice.Info("files.drive.no_client"), state.CanSetUp ? new El(Tag.P, new NewWindowLink("/settings/outside", "files.drive.to_settings")) : new Nothing())));
            else page.Add(new PickFrame("pick", _app.Origin, null, Body(new PickPopupLink(DriveGoogle.ConnectRoute, "files.drive.connect"))) { AwaitsDrive = true });
            return;
        }
        var inside = new List<IComponent>();
        if (_error is { } error) inside.Add(Problem(error));
        if (_places.Count > 0)
            inside.Add(new Chips("files.pick.places", [.. _places.Select(p => new Chip(Link(p.Id, null), FilePlaces.NameKey(p.Id), p.Id == _place, FilePlaces.NameKey(p.Id) is null ? p.Name : null, FilePlaces.IsLocal(p.Id) ? Ic.Folder : Ic.Monitor))]));
        if (_folder is { } folder)
        {
            inside.Add(Crumbs(folder));
            inside.Add(new PickRows(folder.Place.Id, folder.Entries, path => Link(folder.Place.Id, path), PickAccept.Parse(_accept), "files.pick.empty"));
            if (folder.Truncated) inside.Add(Notice.Warn("files.truncated"));
        }
        var cancel = new LinkButton(PickLinks.Of(PickLinks.PickRoute, [("app", _appName), ("cancel", "1")]), "files.pick.cancel", ButtonKind.Quiet) { IconName = Ic.X };
        var body = new El(Tag.Div, [.. inside]).Class("pick-body").Class("stack");
        var foot = new El(Tag.Div, cancel, new Button("files.pick.attach", ButtonKind.Primary) { IconName = Ic.Paperclip }).Class("pick-foot");
        page.Add(new PickFrame("pick", _app.Origin, null, new Form(Link(_place, _path), body, foot) { Layout = "pick-form" }));
    }

    private static IComponent Body(params IComponent[] parts) => new El(Tag.Div, parts).Class("pick-body").Class("stack");

    private IComponent Crumbs(FolderView folder)
    {
        var steps = new List<Crumb> { new(Link(folder.Place.Id, "/"), FilePlaces.NameKey(folder.Place.Id), FilePlaces.NameKey(folder.Place.Id) is null ? folder.Place.Name : null) };
        var built = "";
        foreach (var part in folder.Path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            built += "/" + part;
            steps.Add(new Crumb(Link(folder.Place.Id, built), null, part));
        }
        return new Breadcrumb("files.path", [.. steps]);
    }

    /// <summary>A refusal in words; a place that wants a logon, a host key or the wake of the NAS is opened in Files itself, in a window of its own (those questions do not belong in a frame).</summary>
    private IComponent Problem(Error error)
    {
        var code = error.Code.StartsWith("files.", StringComparison.Ordinal) ? error.Code[6..] : error.Code;
        var open = code is "login_required" or "password_required" or "logon_failed" or "host_key_changed" or "unreachable" or "timeout" or "connection_lost";
        var link = open && _place.Length > 0
            ? new El(Tag.P, new NewWindowLink(_places.FirstOrDefault(p => p.Id == _place)?.Nas == true ? "/files/wake?place=" + Uri.EscapeDataString(_place) : "/files?place=" + Uri.EscapeDataString(_place), "files.pick.open_in_files"))
            : null;
        return link is null ? Notice.Danger(new ProblemText(error)) : Notice.Danger(new ProblemText(error), link);
    }
}

/// <summary>A link that opens Files itself in a window of its own: where a place needs a question that does not belong in a frame (a password, a key, the wake of the NAS).</summary>
internal sealed class NewWindowLink(string href, string textKey) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.A); h.Set(Attr.Href, href); h.NewTab(); h.T(textKey); h.Close(Tag.A);
    }
}
