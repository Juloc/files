using System.Text.Json;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Files;
using Files.Explorer;

namespace Files.Pick;

/// <summary>
/// The save window of other apps (decision 74, the contract <c>files.save</c>): "In Dateien speichern" as the inner part of a dialog. The app opens it in an iframe for the file it holds (<c>/save?app=mail&amp;size=319488&amp;from=Mail</c>); the file's name never stands in an address: the app says it to its frame
/// (<c>base.files.ready</c> / <c>base.files.name</c>, <c>PickPage.js</c>) and it is posted with the form. The page shows the file (name, where it is from, size), a Name field, the places and their folders (My files first; at the top of My files the suggested folder "Aus {from}", made when saving), "Neuer Ordner" as the last row, "Abbrechen" and "Hier speichern". Framing, the public page and the popup are as for
/// <see cref="PickPage"/>; never a root place; a machine only when the person lets Files write there (decision 139). "Hier speichern" makes the slot (<see cref="MakeSlot"/>) and nothing is written yet: the app puts the bytes into the slot (<c>PUT /api/files/v1/save/{slot}</c>).
/// </summary>
[Page(PickLinks.SaveRoute, PageAttribute.Public, MaxBody = 16384)]
[Budget(Calls = 3, Trips = 8, Kb = 100)]
public sealed class SavePage(FindPickApp find, ReadPickPlaces places, ListFolder list, MakeSlot slot) : Page
{
    private PickApp? _app;
    private bool _signedIn, _cancelled, _bad, _unlinked;
    private string _appName = "", _from = "", _place = "", _path = "/", _here = "/";
    private long _size;
    private IReadOnlyList<FilePlace> _places = [];
    private FolderView? _folder;
    private Error? _error;
    private string? _slot;

    private bool _prepared;

    /// <summary>Once per request (a form that is shown again loads the page after its post).</summary>
    private async ValueTask Prepare(PageContext c)
    {
        if (_prepared) return;
        _prepared = true;
        _appName = c.Query("app") ?? "";
        _cancelled = c.Query("cancel") == "1";
        _signedIn = c.Caller is not null;
        _from = FileNames.Clean(c.Query("from")).Replace('/', '-').Replace('\\', '-');
        if (_from.Length > 40) _from = _from[..40].TrimEnd();
        _bad = !(c.Query("size") is { } s && long.TryParse(s, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _size));
        // the window of the sign-in gets the address made of what is known here, never the request's own (a name somebody put there would travel on)
        _here = Link(c.Query("place"), c.Query("path"));
        var found = await c.Run(find, new AppAsk(_appName, PickScopes.Save));
        _app = found.Ok ? found.Value.App : null;
        PickFraming.Set(c.Request.HttpContext, _app?.Origin);
    }

    public override async ValueTask Load(PageContext c)
    {
        await Prepare(c);
        if (_app is not null && PickSignIn.Needed(c)) { c.Redirect(PickSignIn.Address(_here)); return; }
        if (_app is null || _cancelled || !_signedIn || _bad) return;
        await Browse(c);
    }

    private async Task Browse(PageContext c)
    {
        var all = await c.Run(places, default);
        if (!all.Ok) { _error = all.Error; return; }
        _unlinked = !all.Value.Linked;
        _places = [.. all.Value.Places.Where(p => !p.Root && !FilePlaces.IsReadOnly(p.Id))];
        var wanted = c.Query("place") ?? "";
        _place = _places.Any(p => p.Id == wanted) ? wanted : _places.FirstOrDefault()?.Id ?? "";
        _path = c.Query("path") is { Length: > 0 } p ? p : "/";
        if (_place.Length == 0) return;
        var result = await c.Run(list, new ListInput(_place, _path));
        if (result.Ok && !result.Value.Place.Root) _folder = result.Value;
        else _error = result.Ok ? FileErrors.Of("save_place") : result.Error;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        await Prepare(c);
        if (_app is null || !_signedIn || _bad) return PageResult.Render();
        // the name is what the field holds (the app's, or what the person typed over it); a wrong one is said at the field, and the folder chosen stays
        var name = form.Get("name").Trim();
        if (!RemotePath.ValidName(name))
            return PageResult.Again(new Error(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string> { ["name"] = name.Length == 0 ? Validator.Required : Validator.NotValid }));
        var made = await c.Run(slot, new SlotInput(_appName, c.Query("place"), c.Query("path"), form.Get("dest"), name, form.Get("newdir").Trim(), form.Get("suggest"), _size));
        if (made.Ok) _slot = made.Value; else _error = made.Error;
        if (_slot is null) await Browse(c);
        return PageResult.Render();
    }

    private string Link(string? place, string? path) =>
        PickLinks.Of(PickLinks.SaveRoute, [("app", _appName), ("size", _size.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("from", _from), ("place", place), ("path", path)]);

    public override void Define(PageBody page)
    {
        page.Door().Title("files.save.title").Add(Window());
    }

    private EmbeddedPage Window()
    {
        if (_app is null) return PickFrame.Of("save", null, null, [Notice.Danger("files.pick.not_connected"), new Muted("files.pick.not_connected_text")]);
        if (_cancelled) return Only(Notice.Info("files.pick.cancelled"));
        if (_bad) return Only(Notice.Danger("files.save.bad"));
        if (!_signedIn) return PickFrame.Of("save", _app.Origin, null, [Notice.Info("files.pick.popup_text"), new PickPopupLink(_here)], signedIn: false);
        if (_slot is { } token) return PickFrame.Of("save", _app.Origin, JsonSerializer.Serialize(new { slot = token }), [Notice.Ok("files.save.done")]);
        if (_unlinked) return PickNoSubject.Frame("save", _app.Origin, PickLinks.Of(PickLinks.SaveRoute, [("app", _appName), ("cancel", "1")]));
        var inside = new List<IComponent> { SaveFileRow.Of(_from, _size), new FormControl("name", "files.save.name", Form, maxLength: 150).Raw().Required() };
        if (_error is { } error) inside.Add(Notice.Danger(new ProblemText(error)));
        if (_places.Count > 0)
            inside.Add(new Chips("files.pick.places", [.. _places.Select(p => new Chip(Link(p.Id, null), FilePlaces.NameKey(p.Id), p.Id == _place, FilePlaces.NameKey(p.Id) is null ? p.Name : null, FilePlaces.IsLocal(p.Id) ? Ic.Folder : Ic.Monitor))]));
        var canSave = false;
        if (_folder is { } folder)
        {
            inside.Add(Crumbs(folder));
            if (folder.Writable)
            {
                canSave = true;
                inside.AddRange(SaveFolders.Of(folder, _from, path => Link(folder.Place.Id, path), Form.Value("dest"), Form.Value("newdir")));
            }
            else inside.Add(Notice.Info("err.files." + PlaceAccess.Refusal(folder.Place)));
        }
        var cancel = PickCancel.To(PickLinks.Of(PickLinks.SaveRoute, [("app", _appName), ("cancel", "1")]));
        IComponent[] foot = canSave ? [cancel, new Button("files.save.go", ButtonKind.Primary) { IconName = "download" }] : [cancel];
        return PickFrame.Of("save", _app.Origin, null, inside, foot, Link(_place, _path));
    }

    /// <summary>A window of a connected app that only says something.</summary>
    private EmbeddedPage Only(params IComponent[] parts) => PickFrame.Of("save", _app!.Origin, null, parts);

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
}
