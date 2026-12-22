using Base.Core;
using Base.Ui;

namespace Files.Explorer;

/// <summary>The places of the person as one bar of links (my files, the shared folder, then machines); the place that is open is marked. A place's name is data (a host's name), so it is written as text, never as markup (SEC-05).</summary>
internal sealed class PlaceBar(IReadOnlyList<FilePlace> places, string current) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Nav); h.Class("capsule"u8); h.Class("swipe"u8); h.AttrT(Attr.AriaLabel, "files.places");
        foreach (var p in places)
        {
            h.Open(Tag.A); h.Class("capsule-item"u8); h.Set(Attr.Href, FileLinks.Folder(p.Id)); if (p.Id == current) h.Set(Attr.AriaCurrent, "page");
            Icon.Write(ref h, FilePlaces.IsLocal(p.Id) ? "folder" : p.Root ? Ic.Shield : Ic.Monitor);
            if (FilePlaces.NameKey(p.Id) is { } key) h.T(key); else h.Text(p.Name);
            if (p.Root) { h.Text(" "); Badge.Write(ref h, "files.root_badge", "gone"); }
            h.Close(Tag.A);
        }
        h.Close(Tag.Nav);
    }
}

internal static class FileCrumbs
{
    /// <summary>The way to a folder or a file: the place, then every folder of the path (each a link), the last one the page the person is on.</summary>
    public static Breadcrumb Of(FilePlace place, string path, Func<string, string>? link = null)
    {
        link ??= folder => FileLinks.Folder(place.Id, folder);
        var steps = new List<Crumb> { new(link("/"), FilePlaces.NameKey(place.Id), place.Name) };
        var built = "";
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            built += "/" + part;
            var key = Files.Drive.DriveShared.NameKey(place.Id, built);
            steps.Add(new Crumb(link(built), key, key is null ? part : null));
        }
        return new Breadcrumb("files.path", [.. steps]);
    }
}

/// <summary>A value that is code or a fingerprint: text in a <c>code</c> element.</summary>
internal sealed class Mono(string value) : IComponent
{
    public void Write(ref Html h) { h.Open(Tag.Code); h.Text(value); h.Close(Tag.Code); }
}

/// <summary>Nothing: a part left out writes no markup.</summary>
internal sealed class Nothing : IComponent
{
    public void Write(ref Html h) { }
}

/// <summary>
/// A refusal of a read page shown on the page itself, in the words of its code (<c>err.files.&lt;code&gt;</c>, I18N-02), with the status of its kind and a way back: the general error page of the base says only "invalid request", which would hide why a file cannot be shown.
/// </summary>
internal static class FileProblems
{
    public static void Show(PageBody page, Error problem, string back) =>
        page.Title("files.title").Back(back).Add(new Card(null, new Notice("danger", new ProblemText(problem))));

    /// <summary>Remembers the refusal and answers with its status; the page's Define shows it.</summary>
    public static Error Keep(PageContext c, Error error) { c.Respond(error.Status); return error; }
}
