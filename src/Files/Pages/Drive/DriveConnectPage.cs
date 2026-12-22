using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;

namespace Files.Drive;

/// <summary>
/// <c>/drive/connect</c> (decision 78): the window "Google verbinden" opens, and where the person lands after Google. Without a result it starts the connect for the person (the form of base's connect door, pressed by <see cref="AutoStart"/>, a button without script); with
/// <c>result=ready</c> it finishes the connect under the person's own session; "denied", "failed" and "no client" are said in words. Once connected, its script tells the frames that wait (the channel of the sign-in) and closes the window.
/// Without a session the base leads to the sign-in and back. The opener is kept on the way, as for the windows of the pick page.
/// </summary>
[Page(DriveGoogle.ConnectRoute, Permissions.Session, MaxBody = 4096)]
// the services are Execute services with connections of their own: the client (own or the hub's), the connection of the person, and the finish
[Budget(Calls = 3, Trips = 12, Kb = 100)]
public sealed class DriveConnectPage(ReadDriveState read, FinishOutsideConnect finish) : Page
{
    private enum Step { Start, Done, Denied, Failed, NoClient }

    private Step _step = Step.Failed;
    private bool _canSetUp;

    public override async ValueTask Load(PageContext c)
    {
        SecurityHeaders.KeepOpener(c.Request.HttpContext);
        var result = c.Query("result");
        string? refused = null;
        if (result is not null)
        {
            if (c.Query("outside") != DriveGoogle.Provider) return;
            if (result == "denied") { _step = Step.Denied; return; }
            if (result == "ready")
            {
                var finished = await c.Run(finish, new OutsideProviderInput(DriveGoogle.Provider));
                if (finished.Ok) { _step = Step.Done; return; }
                refused = finished.Error!.Code;
            }
            else if (result != "noclient") return;
        }
        var state = await c.Run(read, default);
        if (!state.Ok) { c.Fail(state.Error!); return; }
        _canSetUp = state.Value.CanSetUp;
        if (!state.Value.HasClient || result == "noclient") _step = Step.NoClient;
        else if (result is null) _step = state.Value.Connected ? Step.Done : Step.Start;
        // a page that is loaded again after the finish: the flow is used up, the connection is there
        else if (refused == "outside.flow" && state.Value.Connected) _step = Step.Done;
    }

    public override void Define(PageBody page)
    {
        page.Door().Title("files.drive.title");
        var button = new PostButton(OutsidePaths.Connect(DriveGoogle.Provider), "files.drive.connect") { Kind = ButtonKind.Primary, Mini = false, IconName = Ic.External };
        switch (_step)
        {
            case Step.Start: page.Add(new AutoStart(button)); break;
            case Step.Done: page.Add(new DriveDone(Notice.Ok("files.drive.done"))); break;
            case Step.Denied: page.Add(Notice.Warn("files.drive.denied")); page.Add(button); break;
            case Step.Failed: page.Add(Notice.Danger("files.drive.failed")); page.Add(button); break;
            default:
                page.Add(Notice.Info("files.drive.no_client"));
                if (_canSetUp) page.Add(new LinkButton("/settings/outside", "files.drive.to_settings", ButtonKind.Outline) { IconName = Ic.Key });
                break;
        }
    }
}

/// <summary>The line that says the connect is done; its script (<c>DriveConnectPage.js</c>) tells the frames that wait and closes the window.</summary>
internal sealed class DriveDone(IComponent line) : IComponent
{
    private static readonly Attr Done = Attr.Data("drive-done");

    public void Write(ref Html h)
    {
        h.Use("p/DriveConnectPage.js");
        h.Open(Tag.Div); h.Set(Done, "1");
        line.Write(ref h);
        h.Close(Tag.Div);
    }
}
