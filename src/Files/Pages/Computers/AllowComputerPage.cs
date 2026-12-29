using Base.Core;
using Base.Service;
using Base.Ui;

namespace Files.Computers;

/// <summary>
/// The page a waiting computer's link leads to (docs/DRIVE.md): the card with "Allow" and "Do not allow". <c>?c=</c> is the code of the link; <c>?r=</c> is the id of a request, from the card on the person's own page (only one of their own network, or one
/// they allowed). A visit changes nothing; both keys are posts with the form token. After "Allow" the page says that the computer goes on by itself, and "connected" only when it has fetched its key (the page loads itself again until then).
/// </summary>
[Page(Route, Permissions.Session, MaxBody = 4096)]
[Budget(Calls = 2, Trips = 3, Kb = 100)]
public sealed class AllowComputerPage(ReadComputerRequest read, AllowComputerRequest allow, DenyComputerRequest deny) : Page
{
    public const string Route = ComputersPage.Route + "/allow";

    private ComputerCardView? _view;
    private Error? _problem;
    private string _here = Route;

    private static ComputerRequestHandle Handle(PageContext c) =>
        new(c.QueryOnce("c"), c.QueryGuid("r"), ComputerDoors.OwnAddress(c.Request.HttpContext));

    public override async ValueTask Load(PageContext c)
    {
        _here = c.Here;
        var found = await c.Run(read, Handle(c));
        if (found.Ok) { _view = found.Value; return; }
        _problem = found.Error;
        c.Respond(found.Error!.Status);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        switch (form.Get("do"))
        {
            case "allow":
                var allowed = await c.Run(allow, new ComputerAllow(Handle(c), form.Get("number"), form.Get("replace") == "1"));
                return allowed.Ok ? PageResult.Redirect(c.Here) : PageResult.Again(allowed.Error!);
            case "deny":
                var denied = await c.Run(deny, Handle(c));
                return denied.Ok ? PageResult.Redirect(ComputersPage.Route, "files.computers.denied") : PageResult.Again(denied.Error!);
            default:
                return PageResult.Fail(Error.Invalid("invalid", "This page takes no such step."));
        }
    }

    public override void Define(PageBody page)
    {
        page.Title("files.computers.connect").Back(ComputersPage.Route);
        if (_view is not { } view)
        {
            page.Add(_problem is { Kind: ErrorKind.TooMany } many
                ? new ProblemNotice(many)
                : new EmptyState("laptop", "files.computers.gone", "files.computers.gone_text", ComputersPage.Route, "files.computers.list", "laptop"));
            return;
        }
        switch (view.State)
        {
            case ComputerCardState.Waiting:
                page.Add(new ComputerCard(view, _here, Form));
                break;
            case ComputerCardState.Allowed:
                page.Add(new Card(null, new El(Tag.Div,
                    new El(Tag.P, new Say("files.computers.allowed", ("name", view.Name))).Class("computer-asks"),
                    new Muted("files.computers.allowed_text"),
                    new Form(_here, new Button("files.computers.deny", ButtonKind.Neutral) { Name = "do", Value = "deny", IconName = Ic.X, Wide = true }) { Id = "computer-back", Layout = "computer-keys" },
                    new LooksAgain(), new NoScriptRefresh(3)).Class("stack")));
                break;
            default:
                page.Add(new Card(null, new El(Tag.Div,
                    Notice.Ok(new Say("files.computers.connected", ("name", view.Name))),
                    new Muted("files.computers.connected_text"),
                    new El(Tag.Div, new LinkButton(ComputersPage.Route, "files.computers.done", ButtonKind.Primary) { IconName = Ic.Check, Wide = true }).Class("computer-keys")).Class("stack")));
                break;
        }
    }

    /// <summary>The mark its script looks for (<c>AllowComputerPage.js</c>): written only while the computer has not fetched its key.</summary>
    private sealed class LooksAgain : IComponent
    {
        private static readonly Attr Mark = Attr.Data("computer-allowed");

        public void Write(ref Html h) { h.Open(Tag.Span); h.Set(Mark, ""); h.Flag(Attr.Hidden); h.Close(Tag.Span); }
    }
}
