using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Files.Dav;
using Files.Explorer;

namespace Files.Computers;

/// <summary>
/// "Use as a drive" (docs/DRIVE.md): the computers a person has connected, one key each. On top the one way to connect: a command, then "Allow" on the card, here or on the phone (<see cref="AllowComputerPage"/>); a computer of the person's own network that
/// waits right now stands here as that card. Under "Connect another way": <c>?new=1</c> asks for a name and answers the post with the command and a key to paste, shown this once. "Disconnect" (<c>?end=id</c>) asks first.
/// A new computer is told in a notification (<see cref="ComputerNotice"/>), so a person hears of one that is not theirs. Every person sees and ends only their own keys (the base's <see cref="ListOwnKeys"/>, <see cref="CreateOwnKey"/>,
/// <see cref="RevokeOwnKey"/>). Without an https address of the app, or when the page is open at another address than the stored one, no command is shown.
/// </summary>
[Page(Route, Permissions.Session, MaxBody = 4096)]
[Budget(Calls = 3, Trips = 3, Kb = 100)]
public sealed class ComputersPage(ListOwnKeys list, ListComputerRequests waiting, CreateOwnKey create, RevokeOwnKey revoke, PasskeySite site, Permissions permissions, TimeProvider clock, ComputerNotice notice) : Page
{
    public const string Route = "/files/computers";

    /// <summary>How long a new key lives: the longest the base gives.</summary>
    private const int Days = AccessTokenStore.MaxDays;

    private static readonly TimeSpan Soon = TimeSpan.FromDays(14);

    private IReadOnlyList<OwnKey> _keys = [];
    private IReadOnlyList<ComputerCardView> _waiting = [];
    private AccessTokenCreated? _made;
    private OwnKey? _ending;
    private string? _address;
    private bool _new, _canSetUp, _elsewhere;
    private DateTimeOffset _now;

    public override async ValueTask Load(PageContext c)
    {
        var keys = await c.Run(list, DavPaths.Scope);
        if (!keys.Ok) { c.Fail(keys.Error!); return; }
        _keys = keys.Value.Keys;
        _now = clock.GetUtcNow();
        var stored = ClientScripts.Address(site);
        _elsewhere = stored is not null && !ClientScripts.IsOpenAt(stored, c.Request);
        _address = _elsewhere ? null : stored;
        _canSetUp = permissions.Has(c.Caller!.Role, BasePermissions.Settings);
        _new = c.Query("new") == "1" && _address is not null;
        if (Guid.TryParse(c.Query("end"), out var end)) _ending = _keys.FirstOrDefault(k => k.Id == end);
        if (_address is null || Asks || ComputerDoors.OwnAddress(c.Request.HttpContext) is not { } yours) return;
        var asking = await c.Run(waiting, yours);
        if (asking.Ok) _waiting = asking.Value.Cards;
    }

    /// <summary>A window of the page is open: nothing else asks then, and the page does not load itself again (the key is shown once).</summary>
    private bool Asks => _made is not null || _new || _ending is not null;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (form.Get("do") == "end")
        {
            if (!Guid.TryParse(c.Query("end"), out var id)) return PageResult.Redirect(Route);
            var ended = await c.Run(revoke, id);
            return ended.Ok ? PageResult.Redirect(Route, "files.computers.ended") : ended.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(Route) : PageResult.Again(ended.Error);
        }
        // no key for a command that cannot be shown
        if (ClientScripts.Address(site) is not { } address || !ClientScripts.IsOpenAt(address, c.Request)) return PageResult.Redirect(Route);
        var made = await c.Run(create, new NewOwnKey(DavPaths.Scope, form.Get("name"), Days));
        if (!made.Ok) return PageResult.Again(made.Error!);
        _made = made.Value;
        await notice.TellAsync(c.Caller!.UserId, made.Value, c.Ct);
        await Load(c);          // the answer is this page itself, which the base does not load again
        return PageResult.Render();
    }

    private bool EndsSoon(OwnKey k) => k.ExpiresAt - _now < Soon;

    public override void Define(PageBody page)
    {
        page.Title("files.computers.title").Back("/settings");
        var parts = new List<IComponent> { new El(Tag.P, new T("files.computers.intro")) };
        parts.AddRange(_waiting.Select(w => new ComputerCard(w, AllowComputerPage.Route + "?r=" + w.Id.ToString("D"), Form)));          // what needs an answer stands first
        if (_address is null)
        {
            parts.Add(Notice.Warn(_elsewhere ? "files.computers.other_address" : _canSetUp ? "files.computers.no_address" : "files.computers.no_address_other"));
            if (_canSetUp) parts.Add(new ActionRow(new LinkButton("/settings/installation", "files.computers.to_address", ButtonKind.Primary) { IconName = "globe" }));
        }
        foreach (var k in _keys.Where(EndsSoon))
            parts.Add(Notice.Warn(new Said("files.computers.ends_soon", k.Name, k.ExpiresAt)));
        if (_address is not null)
        {
            var steps = new List<IComponent>
            {
                Step("files.computers.step1", ClientScripts.LinuxCommand(_address), "files.computers.copy_command"),
                new El(Tag.P, new T("files.computers.then_allow")),
                new FoldCard("files.computers.other_way",
                    new Muted("files.computers.other_way_text"),
                    new ActionRow(new LinkButton(Route + "?new=1", "files.computers.with_key", ButtonKind.Neutral) { IconName = Ic.Key })) { Quiet = true },
            };
            if (!Asks) steps.Add(new LooksOnReturn());
            parts.Add(new Card("files.computers.connect", new El(Tag.Div, [.. steps]).Class("stack")));
        }

        // on a phone the two dates stand under the name, each with its word (the header that says it on a computer is not there)
        var columns = new Column<OwnKey>[]
        {
            new("files.computers.col.name", static (ref Html h, OwnKey k) => h.Text(k.Name)) { Wrap = true },
            new("files.computers.col.used", static (ref Html h, OwnKey k) =>
            {
                Word(ref h, "files.computers.col.used");
                if (k.LastUsedAt is { } at) h.Stamp(at); else h.T("files.computers.never");
            }) { Width = ColumnWidth.Medium, OwnLine = true },
            new("files.computers.col.ends", (ref Html h, OwnKey k) =>
            {
                Word(ref h, "files.computers.col.ends");
                h.On(k.ExpiresAt);
                if (EndsSoon(k)) { h.Text(" "); Badge.Wait("files.computers.soon").Write(ref h); }
            }) { Width = ColumnWidth.Medium, OwnLine = true },
        };
        parts.Add(new Table<OwnKey>(_keys, columns, "files.computers.empty")
        {
            LabelKey = "files.computers.list", ShowActionsOnPhone = true,
            Empty = new EmptyState("laptop", "files.computers.empty"),
            Actions = static (ref Html h, OwnKey k) => new LinkButton(Route + "?end=" + k.Id.ToString("D"), "files.computers.end", ButtonKind.QuietDanger) { IconName = Ic.X }.Write(ref h),
        });
        page.Add(new El(Tag.Div, [.. parts]).Class("stack"));

        if (_made is { } made && _address is not null)
        {
            page.Add(new DialogCard("files.computers.made_title",  Route,
                [
                    new El(Tag.Div,
                        Step("files.computers.step1", ClientScripts.LinuxCommand(_address, withKey: true), "files.computers.copy_command"),
                        Step("files.computers.step2", made.Token, "files.computers.copy_key"),
                        Notice.Warn("files.computers.once"),
                        new ShownThisOnce()).Class("stack"),
                ],
                [], [new LinkButton(Route, "files.computers.done", ButtonKind.Primary) { IconName = Ic.Check }]) { Over = true });
        }
        else if (_new)
        {
            const string id = "computer-form";
            page.Add(new DialogCard("files.computers.with_key", Route,
                [
                    new ProblemNotice(Form.Problem),
                    new Form(Route + "?new=1", new FormControl("name", "files.computers.name", Form, maxLength: 60).Hint("files.computers.name_hint").Hints("off").Required().Autofocus()) { Id = id, Confirms = CreateOwnKey.Purpose },
                ],
                [], [new LinkButton(Route, "common.cancel", ButtonKind.Neutral) { IconName = Ic.X }, new Button("files.computers.connect_go", ButtonKind.Primary) { FormId = id, IconName = Ic.Key }]) { Over = true });
        }
        else if (_ending is { } ending)
        {
            const string id = "disconnect-form";
            page.Add(new DialogCard("files.computers.end_title", Route,
                [
                    new ProblemNotice(Form.Problem),
                    new El(Tag.P, new Say("files.computers.end_text", ("name", ending.Name))),
                    new Form(Route + "?end=" + ending.Id.ToString("D"), new HiddenField("do", "end")) { Id = id, Confirms = RevokeOwnKey.Purpose },
                ],
                [], [new LinkButton(Route, "common.cancel", ButtonKind.Neutral) { IconName = Ic.X }, new Button("files.computers.end", ButtonKind.Danger) { FormId = id, IconName = Ic.X }], 's') { Over = true });
        }
    }

    /// <summary>One step: what to do, the text to do it with and the key that copies it.</summary>
    private static El Step(string textKey, string text, string copyKey) =>
        new El(Tag.Div, new El(Tag.P, new T(textKey)), new CopyText(text, copyKey) { Form = PartForm.B }).Class("stack");

    /// <summary>The word in front of a date where the table is narrow and has no header (Assets/app.css).</summary>
    private static void Word(ref Html h, string key)
    {
        h.Open(Tag.Span); h.Class("row-word"u8); h.T(key); h.Text(" "); h.Close(Tag.Span);
    }

    /// <summary>Its script (<c>ComputersPage.js</c>) keeps the answer with the key out of "Back".</summary>
    private sealed class ShownThisOnce : IComponent
    {
        private static readonly Attr Once = Attr.Data("key-once");

        public void Write(ref Html h)
        {
            h.Use("p/ComputersPage.js");
            h.Open(Tag.Span); h.Set(Once, Route); h.Close(Tag.Span);
        }
    }

    /// <summary>The person starts the command in a terminal and comes back: its script loads the page again then, so the card of the computer that waits is there.</summary>
    private sealed class LooksOnReturn : IComponent
    {
        private static readonly Attr Mark = Attr.Data("computers-look");

        public void Write(ref Html h) { h.Open(Tag.Span); h.Set(Mark, ""); h.Flag(Attr.Hidden); h.Close(Tag.Span); }
    }

    /// <summary>A sentence with a name and a day in the person's own form.</summary>
    private sealed class Said(string key, string name, DateTimeOffset at) : IComponent
    {
        public void Write(ref Html h)
        {
            new Say(key, ("name", name)).Write(ref h);
            h.Text(" ");
            h.On(at);
        }
    }
}
