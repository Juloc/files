using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Files.Explorer;

namespace Files.Drive;

/// <summary>
/// <c>/drive/connect</c> (decisions 78 and 80): a page of the settings: the window "Google verbinden" opens, where the person lands after Google, and where they manage the connection. With <c>go=1</c> (the press on "connect") and without a connection it
/// starts the connect for them (the form of base's connect door, pressed by <see cref="AutoStart"/>, a button without script); with <c>result=ready</c> it finishes it under the person's own session; "denied", "failed" and "no client" are said in words. Once connected, its script tells the frames that wait (the channel of the sign-in),
/// and after a finished connect it closes the window. A connected person sees WHICH Google account it is, "Neu verbinden" and "Google Drive trennen" (the button is the confirmation; base's <see cref="DisconnectOutside"/>, then Files lets its folders in
/// memory and the open tickets go). <c>manage=1</c> (the explorer's "Verbindung verwalten") never starts a connect by itself, also for a connection that has ended. Without a session the base leads to the sign-in and back.
/// </summary>
[Page(DriveGoogle.ConnectRoute, Permissions.Session, MaxBody = 4096)]
// the services are Execute services with connections of their own: the client (own or the hub's), the connection of the person, the finish and the disconnect; asking for the way also looks up the hub's right (base 2.0.1-dev.114), 17 trips measured
[Budget(Calls = 4, Trips = 17, Kb = 100)]
public sealed class DriveConnectPage(ReadDriveState read, FinishOutsideConnect finish, DisconnectOutsideAccount disconnect, ForgetDrive forget, ReadOutsideWay ways) : Page
{
    public const string Manage = DriveGoogle.ConnectRoute + "?manage=1";

    private enum Step { Start, Offer, Manage, Done, Denied, Failed, NoClient, Gone }

    private Step _step = Step.Failed;
    private DriveState? _state;
    private Error? _refused;
    private OutsideWay? _way;      // what is missing before an account can be connected (base decisions 1054 and 1058)

    public override async ValueTask Load(PageContext c)
    {
        SecurityHeaders.KeepOpener(c.Request.HttpContext);
        var result = c.Query("result");
        var finished = false;
        string? refused = null;
        if (result is not null && c.Query("outside") != DriveGoogle.Provider) result = "failed";
        if (result == "ready")
        {
            var done = await c.Run(finish, new OutsideProviderInput(DriveGoogle.Provider));
            finished = done.Ok;
            if (!done.Ok) refused = (_refused = done.Error!).Code;
        }
        var state = await c.Run(read, default);
        if (!state.Ok) { c.Fail(state.Error!); return; }
        var now = _state = state.Value;
        _step = result switch
        {
            "ready" when finished => Step.Done,
            // a page that is loaded again after the finish: the flow is used up, the connection is there
            "ready" when refused == "outside.flow" && now.Connected => Step.Done,
            "denied" => Step.Denied,
            "noclient" => Step.NoClient,
            // the right was just given in JulOS
            "allowed" => now.HasClient ? Step.Offer : Step.NoClient,
            not null => Step.Failed,
            null when c.Query("gone") == "1" => Step.Gone,
            null when now.Accounts.Count > 0 && (now.Connected || c.Query("manage") == "1") => Step.Manage,
            null when !now.HasClient => Step.NoClient,
            _ => c.Query("go") == "1" ? Step.Start : Step.Offer,
        };
        if ((_step == Step.NoClient || _refused?.Code == "outside.api_off") && await c.Run(ways, new OutsideProviderInput(DriveGoogle.Provider)) is { Ok: true } way && way.Value.Kind != OutsideWayKind.Ready) _way = way.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (form.Get("do") != "disconnect") return PageResult.Render();
        if (!Guid.TryParse(form.Get("account"), out var account)) return PageResult.Render();
        var gone = await c.Run(disconnect, new OutsideAccountInput(DriveGoogle.Provider, account));
        if (!gone.Ok) return PageResult.Fail(gone.Error!);
        var forgotten = await c.Run(forget, default);
        return forgotten.Ok ? PageResult.Redirect(DriveGoogle.ConnectRoute + "?gone=1") : PageResult.Fail(forgotten.Error!);
    }

    // one press, also in a window of the JulOS desk and in an installed app (base decision 1054)
    private static OutsideConnectForm Connect(string textKey, ButtonKind kind, Guid? account = null, bool add = false) =>
        new(DriveGoogle.Provider, textKey) { Kind = kind, IconName = Ic.External, Account = account, Add = add };

    public override void Define(PageBody page)
    {
        page.Title("files.drive.title");
        var connect = Connect("files.drive.connect", ButtonKind.Primary);
        if (_step is Step.Start or Step.Offer) { page.Add(new El(Tag.Div, new El(Tag.P, new T("files.drive.intro")), _step == Step.Start ? new AutoStart(new PostButton(OutsidePaths.Connect(DriveGoogle.Provider), "files.drive.connect") { Kind = ButtonKind.Primary, Mini = false, IconName = Ic.External }) : connect).Class("stack")); return; }
        var parts = new List<IComponent>();
        switch (_step)
        {
            case Step.Done: parts.Add(new DriveDone(Notice.Ok("files.drive.connected"), close: true)); parts.Add(new LinkButton("/files", "files.drive.to_files", ButtonKind.Primary) { IconName = "folder" }); break;
            case Step.Manage when _state!.Connected: parts.Add(new DriveDone(Notice.Ok("files.drive.connected"), close: false)); break;
            case Step.Manage: parts.Add(Notice.Warn("files.drive.ended")); break;
            case Step.Denied: parts.Add(Notice.Warn("files.drive.denied")); break;
            case Step.Failed when _way is { } off: parts.Add(new OutsideMissing(off, DriveGoogle.Provider)); break;
            case Step.Failed: parts.Add(_refused is { } error && error.Code.StartsWith("outside.", StringComparison.Ordinal) && error.Code != "outside.flow" ? Notice.Danger(new ProblemText(error)) : Notice.Danger("files.drive.failed")); break;
            case Step.Gone: parts.Add(new DriveDone(Notice.Ok("files.drive.gone"), close: false, gone: true)); break;
            case Step.NoClient when _way is { } missing: parts.Add(new OutsideMissing(missing, DriveGoogle.Provider)); break;
            default:
                parts.Add(Notice.Info("files.drive.no_client"));
                if (_state?.CanSetUp == true) parts.Add(new LinkButton("/settings/outside", "files.drive.to_settings", ButtonKind.Outline) { IconName = Ic.Key });
                break;
        }
        // each account by its address with its own way back and its own end (decision 128); one more below them
        foreach (var account in _state?.Accounts ?? [])
        {
            // connecting again is offered only where the connection ended: one key less for each account that works
            var keys = new List<IComponent>();
            if (!account.Connected && _step != Step.NoClient) keys.Add(Connect("files.drive.reconnect", ButtonKind.Primary, account.Id));
            keys.Add(new PostButton(DriveGoogle.ConnectRoute, "files.drive.disconnect") { Kind = ButtonKind.QuietDanger, Mini = false, IconName = Ic.X, Fields = [("do", "disconnect"), ("account", account.Id.ToString())] });
            var line = new List<IComponent> { new El(Tag.P, new Say("files.drive.account", ("name", account.Name))) };
            if (!account.Connected && _step != Step.Manage) line.Add(Notice.Warn("files.drive.ended"));
            line.Add(new ActionRow([.. keys]));
            parts.Add(new Card(null, [.. line]));
        }
        if (_state is { Accounts: { Count: > 0 } accounts })
        {
            // with JulOS's client only this app forgets the account; the whole access ends in JulOS (base decision 892)
            parts.Add(new Muted(accounts.Any(a => a.HubClient) ? "outside.disconnect_hub" : "files.drive.disconnect_note"));
            if (_state.HasClient && accounts.Count < DriveGoogle.MaxAccounts) parts.Add(Connect("files.drive.add", ButtonKind.Outline, add: true));
        }
        else if (_way is null && (_step is Step.Denied or Step.Failed or Step.Gone) && _state?.HasClient == true) parts.Add(connect);
        page.Add(new El(Tag.Div, [.. parts]).Class("stack"));
    }
}

/// <summary>The line that says Google is connected (or ended); its script (<c>DriveConnectPage.js</c>) tells the frames that wait and, after a finished connect, closes the window.</summary>
internal sealed class DriveDone(IComponent line, bool close, bool gone = false) : IComponent
{
    private static readonly Attr Done = Attr.Data("drive-done");

    public void Write(ref Html h)
    {
        h.Use("p/DriveConnectPage.js");
        h.Open(Tag.Div); h.Set(Done, gone ? "gone" : close ? "close" : "stay");
        line.Write(ref h);
        h.Close(Tag.Div);
    }
}
