using Base.Core;
using Base.Service;
using Base.Ui;

namespace Files.Explorer;

/// <summary>
/// One file or folder of a place: what it is (kind, size, time, rights) and what may be done with it: open a folder, download a file, look at it (an image, a PDF, a video, a sound, or a text of up to 1 MiB), and where the place allows
/// changes (the switch "Write files" is on): rename, copy, move, delete. Every changing button goes to a page of its own that asks first (DIALOG-01). On a place that works as root every READ has its own question first (decision 3). The page
/// itself reads nothing of the file's content.
/// </summary>
[Page(FileLinks.Root + "/entry", Permissions.Session, Workspace = Workspace.Files, MaxBody = 4096)]
[Budget(Calls = 3, Trips = 3, Kb = 100)]
public sealed class EntryPage(ReadEntry read, ReadAiReleases releases, SetAiRelease setRelease) : Page
{
    private IReadOnlyList<AiRelease> _released = [];

    private EntryView _view = default!;
    private Error? _problem;
    private string _back = FileLinks.Root;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new FileInput(c.Query("place"), c.Query("path")));
        if (!result.Ok) { _problem = FileProblems.Keep(c, result.Error!); _back = FileLinks.Folder(c.Query("place")); return; }
        _view = result.Value;
        if (!_view.Entry.IsOpenable || _view.Place.Root) return;
        var mine = await c.Run(releases, default);
        if (mine.Ok) _released = mine.Value;
    }

    /// <summary>The one thing this page changes itself: the release of this folder for the AI (decision 93), also without script.</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var (place, path) = (c.Query("place") ?? "", c.Query("path") ?? "");
        var result = await c.Run(setRelease, new AiReleaseInput(place, path, form.Get("do") == "ai_release"));
        return result.Ok ? PageResult.Redirect(FileLinks.Entry(place, path)) : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        if (_problem is { } problem) { FileProblems.Show(page, problem, _back); return; }
        var (place, entry, config) = (_view.Place, _view.Entry, _view.Config);
        var parent = FileLinks.Up(entry.Path);
        var writable = FilePlaces.IsLocal(place.Id) || (config.Write && !FilePlaces.IsReadOnly(place.Id));
        if (Files.Drive.DriveShared.NameKey(place.Id, entry.Path) is { } title) page.Title(title).Back(FileLinks.Folder(place.Id, parent));
        else page.TitleOf(entry.Name).Back(FileLinks.Folder(place.Id, parent));
        page.Add(FileCrumbs.Of(place, parent));
        var kind = entry.IsOpenable ? "files.kind_folder" : entry.Kind switch { RemoteKind.File => "files.kind_file", RemoteKind.Link => "files.kind_link", _ => "files.kind_other" };
        var facts = new List<(string, IComponent)> { ("files.fact.kind", new T(kind)), ("files.fact.path", new PathText(place.Id, entry.Path)) };
        if (entry.Kind == RemoteKind.File && entry.Size >= 0) facts.Add(("files.fact.size", new BytesText(entry.Size)));
        if (entry.Modified > DateTimeOffset.UnixEpoch) facts.Add(("files.fact.modified", new AtText(entry.Modified)));
        if (entry.Mode.Length > 0) facts.Add(("files.fact.mode", new Mono(entry.Mode)));
        page.Add(new Card("files.entry_title", new Facts([.. facts])));
        if (place.Root) page.Add(new Notice("warn", new T("files.root_notice")));

        var actions = new List<IComponent>();
        if (entry.IsOpenable) actions.Add(new LinkButton(FileLinks.Folder(place.Id, entry.Path), "files.open", ButtonKind.Primary) { IconName = "folder" });
        if (entry.Kind == RemoteKind.File || (entry.Kind == RemoteKind.Link && entry.Resolved == RemoteKind.File))
        {
            actions.Add(Read(place, entry, "download", FileLinks.Download(place.Id, entry.Path), "files.download", "download", ButtonKind.Primary));
            if (entry.Size is >= 0 and <= TextLimit && !(entry.Size > config.MaxBytes))
                actions.Add(Read(place, entry, "text", FileLinks.At("text", place.Id, entry.Path), "files.view_text", Ic.Eye, ButtonKind.Outline));
            if (FilePreview.ByName(entry.Name) is { Kind: PreviewKind.Image or PreviewKind.Pdf or PreviewKind.Video or PreviewKind.Audio })
                actions.Add(Read(place, entry, "preview", FileLinks.At("view", place.Id, entry.Path), "files.view", Ic.Eye, ButtonKind.Outline));
        }
        if (actions.Count > 0) page.Add(new Card(null, new ActionRow([.. actions])));

        if (entry.IsOpenable && !place.Root)
        {
            var here = _released.Where(r => r.Place == place.Id).ToList();
            var exact = here.Any(r => r.Path == entry.Path);
            var address = FileLinks.Entry(place.Id, entry.Path);
            page.Add(exact ? new Card("files.ai.title", new PostButton(address, "files.fx.ai_end") { Kind = ButtonKind.Outline, Mini = false, IconName = "bot", Fields = [("do", "ai_end")] })
                : here.Any(r => RemotePath.IsInside(r.Path, entry.Path)) ? new Card("files.ai.title", new Muted("files.fx.ai_on"))
                : new Card("files.ai.title", new PostButton(address, "files.fx.ai_release") { Kind = ButtonKind.Outline, Mini = false, IconName = "bot", Fields = [("do", "ai_release")] }));
        }

        if (writable && entry.Path != "/")
        {
            var bulk = $"/files/bulk?place={Uri.EscapeDataString(place.Id)}&dir={Uri.EscapeDataString(parent)}";
            page.Add(new Card("files.change_title", new ActionRow(
                new LinkButton(FileLinks.At("rename", place.Id, entry.Path), "files.rename", ButtonKind.Outline) { IconName = Ic.Edit },
                new PostButton(bulk, "files.copy") { Kind = ButtonKind.Outline, Mini = false, IconName = Ic.Copy, Fields = [("do", "copy"), ("p", entry.Path)] },
                new PostButton(bulk, "files.move") { Kind = ButtonKind.Outline, Mini = false, IconName = "arrows", Fields = [("do", "move"), ("p", entry.Path)] },
                new PostButton(bulk, "files.delete") { Kind = ButtonKind.Danger, Mini = false, IconName = Ic.Trash, Fields = [("do", "delete"), ("p", entry.Path)] })));
        }
        else if (!entry.IsOpenable && entry.Path != "/" && !writable) page.Add(new Muted(FilePlaces.IsReadOnly(place.Id) ? "err.files.read_only" : "files.write_off_notice"));
    }

    /// <summary>The longest file the text view takes (the service says the same: 1 MiB, only text).</summary>
    private const long TextLimit = 1024 * 1024;

    /// <summary>A read: on an ordinary place the link goes straight to the page or the door; on a root place it goes to the question that issues the one-time ticket first (decision 3).</summary>
    private static IComponent Read(FilePlace place, RemoteEntry entry, string action, string direct, string labelKey, string icon, ButtonKind kind) =>
        new LinkButton(place.Root ? FileLinks.At("root", place.Id, entry.Path) + "&do=" + action : direct, labelKey, kind) { IconName = icon };
}

/// <summary>A path as code, Drive's "Shared with me" in the person's language.</summary>
internal sealed class PathText(string place, string path) : IComponent
{
    public void Write(ref Html h) { h.Open(Tag.Code); Files.Drive.DriveShared.WritePath(ref h, place == FilePlaces.DriveId, path); h.Close(Tag.Code); }
}

/// <summary>Several buttons side by side on one line (wrapping on a phone).</summary>
internal sealed class ActionRow(params IComponent[] buttons) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("cluster"u8);
        foreach (var b in buttons) b.Write(ref h);
        h.Close(Tag.Div);
    }
}

internal sealed class BytesText(long size) : IComponent
{
    public void Write(ref Html h) => h.Bytes(size);
}

internal sealed class AtText(DateTimeOffset at) : IComponent
{
    public void Write(ref Html h) => h.At(at);
}
