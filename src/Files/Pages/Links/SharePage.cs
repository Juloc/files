using Base.Core;
using Base.Service;
using Base.Ui;
using Files.Explorer;

namespace Files.Links;

/// <summary>
/// The page a person opens from a share link (decision 32): no account, no script needed. It shows the name, the size and until when the link works, a Download button and, for a picture, the picture itself (the same door with <c>?inline=1</c>). A link that
/// does not open (unknown, expired, taken back, the file moved or gone, the maker blocked) is the base's 404 page and nothing says why (FILE-04). The page asks the public service <see cref="ReadShare"/>, which holds the guessing budget of the address.
/// // stopgap until base offers path share links (C-14): the base's own public link serves a stored file by id and has no page.
/// </summary>
[Page(ExplorerPaths.SharePage, PageAttribute.Public, MaxBody = 1024)]
public sealed class SharePage(ReadShare read) : Page
{
    // the sheet of the base's "file" icon: a shared link is always a file (F20), never a folder
    private static readonly Glyph File = new("""<path d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z"/><path d="M14 3v5h5M9 13h6M9 17h6"/>""");

    private ShareView _view = null!;
    private string _token = "";

    public override async ValueTask Load(PageContext c)
    {
        _token = c.Route("token") ?? "";
        var result = await c.Run(read, _token);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override void Define(PageBody page)
    {
        var file = "/s/" + Uri.EscapeDataString(_token) + "/file";
        var parts = new List<IComponent>
        {
            new Muted(new SizeAndEnd(_view.Size, _view.Expires)),
        };
        if (_view.Picture) parts.Add(new El(Tag.Div, new SharedPicture(file + "?inline=1", _view.Name)).Class("share-pic"));
        parts.Add(new LinkButton(file, "share.download", ButtonKind.Primary) { IconName = Ic.Down, Wide = true });
        page.Door().Title("share.title").Add(new AuthCard(File, "share.title", new Text(_view.Name), null, 0, 0, [.. parts]));
    }
}

/// <summary>The picture of a shared file: an image of this server (the CSP allows no other), with the file's name as its description, as the browser loads it from the inline door.</summary>
internal sealed class SharedPicture(string src, string alt) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Img);
        h.Set(Attr.Src, src);
        h.Set(Attr.Alt, alt);
        h.Close(Tag.Img);
    }
}

/// <summary>The one quiet line under the name: the size and until when the link works ("723 kB · gilt bis …"), no labels (the owner's calm pages, 2026-12-11).</summary>
internal sealed class SizeAndEnd(long bytes, DateTimeOffset until) : IComponent
{
    public void Write(ref Html h)
    {
        h.Bytes(bytes);
        h.Text(" · ");
        h.T("share.until");
        h.Text(" ");
        h.At(until);
    }
}
