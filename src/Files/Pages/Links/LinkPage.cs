using Base.Core;
using Base.Service;
using Base.Ui;
using Files.Explorer;

namespace Files.Links;

/// <summary>
/// "Share with a link" (decision 32, 72): the person chooses 1, 7 or 30 days and presses the button, and only then the link is made. It hands a file to anybody who has the address, so it is a critical step (AUTH-15): the dialog's form carries the
/// purpose of <see cref="CreateLink"/> (<c>Confirms</c>), the press is the question, and without the press nothing is made. The address is shown ONCE on the answer page (only its hash is stored). Works without script; the explorer and the viewer only link here.
/// </summary>
[Page(FileLinks.Root + "/link", Permissions.Session, MaxBody = 4096)]
[Budget(Calls = 3, Trips = 3, Kb = 100)]
public sealed class LinkPage(CreateLink create) : Page
{
    private static readonly Choice[] Days = [new("1", "files.vw.share_day"), new("7", "files.vw.share_week"), new("30", "files.vw.share_month")];

    private string _place = "", _path = "";
    private NewLink? _made;
    private string _origin = "";

    public override ValueTask Load(PageContext c) { Read(c); return ValueTask.CompletedTask; }

    private void Read(PageContext c) { _place = c.Query("place") ?? ""; _path = c.Query("path") ?? ""; _origin = c.Origin; }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        Read(c);
        var days = int.TryParse(form.Get("days"), out var d) ? d : 7;
        var result = await c.Run(create, new LinkInput(_place, _path, days));
        if (!result.Ok) return PageResult.Again(result.Error!);
        _made = result.Value;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        var back = FileLinks.Entry(_place, _path);
        if (_made is { } made)
        {
            // a card like the question: base's dialog script takes a card as the answer of its post, and sends a post whose answer is no card a second time (decision 113: that made two links)
            page.Title("files.vw.share_title").AddDialog(new DialogCard("files.vw.share_title", back,
                [new Muted(new SayAt("files.link_ready", "date", made.Expires)), new CopyText(_origin + made.Url)], [], [new LinkButton(back, "common.close", ButtonKind.Primary) { IconName = Ic.Check }]));
            return;
        }
        page.Title("files.vw.share_title").AddDialog(new ConfirmDialog("files.vw.share_title",
            [new Muted(new Text(RemotePath.Shorten(_path, 200))), new Muted("files.vw.share_text"), new CopyScript()],
            "files.vw.share_create", FileLinks.At("link", _place, _path), back, danger: false, icon: Ic.Check, problem: Form.Problem)
        { Confirms = CreateLink.Purpose, Fields = [new FormSegmented("days", "files.vw.share_days", Form, Days, "7")] });
    }

    /// <summary>The script of base's <see cref="CopyText"/> with the question already: the answer comes into this page as a card, and base brings along a card's looks but not its scripts, so its copy button would never show.</summary>
    private sealed class CopyScript : IComponent
    {
        public void Write(ref Html h) => h.Use("c/Copy.js");
    }
}
