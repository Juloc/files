using Base.Core;
using Base.Service;
using Base.Ui;
using Files.Links;
using Files.Trash;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Explorer;

/// <summary>The start page, the recycle bin and the shared links, and the posts of the explorer's own page (pin, release for the AI, the bin, the links).</summary>
public sealed partial class FilesPage
{
    private IReadOnlyList<UsageView> _usage = [];
    private IReadOnlyList<RecentView> _recent = [];
    private bool _driveOffer, _asked;
    private IReadOnlyList<(string Place, TrashView Item)> _bin = [];
    private IReadOnlyList<LinkView> _allLinks = [];
    private string _ask = "";
    private string _end = "";
    private Guid[] _chosen = [];

    private T Get<T>(PageContext c) where T : notnull => c.Request.HttpContext.RequestServices.GetRequiredService<T>();

    private string PlaceName(string id) => _places.Places.FirstOrDefault(p => p.Id == id)?.Name ?? id;

    private IComponent PlaceText(string id) => FilePlaces.NameKey(id) is { } key ? new T(key) : new Text(PlaceName(id));

    // ---- start (decision 84) ----

    private async Task LoadStart(PageContext c)
    {
        _asked = c.Query("space") == "1";
        if (await c.Run(Get<ReadUsage>(c), default) is { Ok: true } usage) _usage = usage.Value;
        // a machine is asked only on the person's press (it may sleep or be slow); what was asked lately stands without asking
        var cache = Get<UsageCache>(c);
        var machines = _places.Places.Where(p => !FilePlaces.IsLocal(p.Id) && !FilePlaces.IsDrive(p.Id) && !p.Asleep);
        var all = _usage.ToList();
        foreach (var m in machines)
        {
            if (_asked) { if (await c.Run(Get<ReadPlaceUsage>(c), m.Id) is { Ok: true, Value: { } view }) all.Add(view); }
            else if (c.Caller?.UserId is { } me && cache.TryGet(me, m.Id, out var kept) && kept is not null) all.Add(kept);
        }
        _usage = all;
        if (await c.Run(Get<ReadRecent>(c), default) is { Ok: true } recent) _recent = recent.Value;
        if (await c.Run(Get<Files.Drive.ReadDriveState>(c), default) is { Ok: true, Value: { HasClient: true, Connected: false } }) _driveOffer = true;
    }

    private void DefineStart(PageBody page)
    {
        page.Title("files.fx.nav_start");
        // the start page's one act (draft 1A): into the person's own files
        page.Add(new ActionBar(null, null, new LinkButton(FileLinks.At("upload", FilePlaces.MineId, "/", "dir"), "files.upload", ButtonKind.Primary) { IconName = "upload" }) { Pill = true });
        var tiles = new List<IComponent>();
        foreach (var p in _places.Places)
        {
            var usage = _usage.FirstOrDefault(u => u.Place == p.Id);
            tiles.Add(new StartTile(p.Asleep ? "/files/wake?place=" + Uri.EscapeDataString(p.Id) : FileLinks.Folder(p.Id), SidePlaces.IconOf(p), PlaceText(p.Id), usage, p.Asleep ? "files.fx.asleep" : null));
        }
        if (_driveOffer) tiles.Add(new StartTile(Files.Drive.DriveConnectPage.Manage, "cloud", new T("files.drive.connect"), null, null) { OwnWindow = true });
        tiles.Add(new StartTile("/files/machines/add", Ic.Plus, new T("files.fx.machine_add"), null, "files.fx.machine_add_sub"));
        page.Add(new TileList("files.fx.start_places", tiles));
        if (_places.Places.Any(p => !FilePlaces.IsLocal(p.Id) && !FilePlaces.IsDrive(p.Id) && !p.Asleep) && !_asked)
            page.Add(new Row(new LinkButton("/files?view=start&space=1", "files.fx.ask_space", ButtonKind.Quiet) { IconName = Ic.Refresh }));
        var known = _places.Places.ToDictionary(p => p.Id);
        var recent = _recent.Where(r => known.ContainsKey(r.Place)).Select(r => RecentTile(known[r.Place], r)).ToList();
        if (recent.Count > 0) page.Add(new Card("files.fx.start_recent", new FileGrid("files.fx.start_recent", recent)));
        var pins = _pins.Where(p => known.ContainsKey(p.Place)).ToList();
        if (pins.Count > 0) page.Add(new Card("files.fx.start_favorites", new FileGrid("files.fx.start_favorites", pins.Select(p => new FileTile(RemotePath.NameOf(p.Path) is { Length: > 0 } n ? n : known[p.Place].Name, known[p.Place].Name) { Folder = true, Href = FileLinks.Folder(p.Place, p.Path) }).ToList())));
        page.Add(new Row(new LinkButton("/files?view=links", "files.fx.nav_links", ButtonKind.Quiet) { IconName = "globe" }, new LinkButton("/files?view=trash", "files.fx.nav_trash", ButtonKind.Quiet) { IconName = Ic.Trash }));
    }

    private static FileTile RecentTile(FilePlace place, RecentView r)
    {
        var name = RemotePath.NameOf(r.Path);
        var entry = new RemoteEntry(name, r.Path, RemoteKind.File, 0, DateTimeOffset.UnixEpoch, "");
        return new FileTile(name)
        {
            Href = EntryKinds.Target(place, entry), Thumb = EntryKinds.HasThumb(entry) ? EntryKinds.Thumb(place.Id, r.Path) : null, Ending = FileTile.EndingOf(name),
            Cat = EntryKinds.Badge(name) switch { "pdf" => 8, "doc" => 0, "xls" => 3, "arc" => 7, "txt" or "md" => 4, "vid" => 2, "aud" => 5, _ => 6 }, MetaPart = new Stamped(r.At, null),
        };
    }

    // ---- the recycle bin (decision 51): one list for My files and Shared ----

    private async Task LoadTrash(PageContext c)
    {
        _ask = c.Query("ask") == "empty" ? "empty" : "";
        var all = new List<(string, TrashView)>();
        foreach (var place in new[] { FilePlaces.MineId, FilePlaces.SharedId })
        {
            var list = await c.Run(Get<ListTrash>(c), new TrashQuery(place));
            if (list.Ok) all.AddRange(list.Value.Select(v => (place, v)));
            else _error = list.Error;
        }
        _bin = [.. all.OrderByDescending(x => x.Item2.Deleted)];
    }

    private void DefineTrash(PageBody page)
    {
        page.Title("files.fx.nav_trash");
        const string here = "/files?view=trash";
        if (_ask == "purge")
        {
            page.AddDialog(new Confirm("files.fx.delete_forever", _chosen.Length == 1 ? "files.fx.bin_purge_one" : "files.fx.bin_purge_ask", "0", _chosen.Length.ToString(), "files.fx.delete_forever", here, here)
            { Fields = [("do", "purge_go"), .. _chosen.Select(id => ("id", id.ToString("D")))], IconName = Ic.Trash });
            return;
        }
        if (_ask == "empty")
        {
            page.AddDialog(new Confirm("files.fx.bin_empty_btn", "files.fx.bin_empty_ask", null, null, "files.fx.bin_empty_btn", here, here) { Fields = [("do", "empty_go")], IconName = Ic.Trash });
            return;
        }
        if (_error is { } error) page.Add(new Notice("danger", new ProblemText(error)));
        var choose = new TableSelection<(string Place, TrashView Item)>(here, "id", static (ref Html h, (string Place, TrashView Item) r) => h.SetValue(Attr.Value, r.Item.Id),
            new BulkAction("files.fx.bin_restore", "restore", "undo"), new BulkAction("files.fx.delete_forever", "purge", Ic.Trash, ButtonKind.QuietDanger));
        var columns = new Column<(string Place, TrashView Item)>[]
        {
            new("files.fx.col_name", (ref Html h, (string Place, TrashView Item) r) => { Icon.Write(ref h, r.Item.IsDir ? "folder" : "file"); h.Text(" "); h.Text(r.Item.Name); }) { Wrap = true },
            new("files.col.where", (ref Html h, (string Place, TrashView Item) r) => { h.Text(PlaceTitle(ref h, r.Place)); h.Text(FileLinks.Up(r.Item.Path)); }) { From = ColumnFrom.M },
            new("files.fx.col_size", static (ref Html h, (string Place, TrashView Item) r) => { if (!r.Item.IsDir) h.Bytes(r.Item.Size); }) { End = true, Width = ColumnWidth.Narrow },
            new("files.fx.col_deleted", static (ref Html h, (string Place, TrashView Item) r) => h.At(r.Item.Deleted)) { Width = ColumnWidth.Medium },
        };
        page.Add(new Table<(string Place, TrashView Item)>(_bin, columns, "files.fx.bin_none") { Explorer = true, LabelKey = "files.fx.nav_trash", Selection = choose, Empty = new EmptyState("trash", "files.fx.bin_none", "files.fx.bin_hint") });
        if (_bin.Count > 0)
        {
            page.Add(new Muted("files.fx.bin_hint"));
            page.Add(new ActionBar(null, null, new LinkButton(here + "&ask=empty", "files.fx.bin_empty_btn", ButtonKind.QuietDanger) { IconName = Ic.Trash }) { Pill = true, SelectionForm = choose.FormId, SelectionActions = choose.PillActions() });
        }
    }

    private string PlaceTitle(ref Html h, string place) { h.T(FilePlaces.NameKey(place) ?? "files.title"); return " "; }

    // ---- shared links (decision 52) ----

    private async Task LoadLinks(PageContext c)
    {
        _end = c.Query("end") ?? "";
        var list = await c.Run(listLinks, new LinkQuery(null, null));
        if (list.Ok) _allLinks = list.Value; else _error = list.Error;
    }

    private void DefineLinks(PageBody page)
    {
        page.Title("files.fx.nav_links");
        const string here = "/files?view=links";
        if (Guid.TryParse(_end, out var id) && _allLinks.FirstOrDefault(l => l.Id == id) is { } end)
        {
            page.AddDialog(new Confirm("files.fx.links_end", "files.fx.links_end_one", "name", RemotePath.NameOf(end.Path), "files.fx.links_end", here, here) { Fields = [("do", "end_go"), ("id", id.ToString("D"))], IconName = Ic.X });
            return;
        }
        if (_error is { } error) page.Add(new Notice("danger", new ProblemText(error)));
        var columns = new Column<LinkView>[]
        {
            new("files.fx.col_name", static (ref Html h, LinkView l) => h.Text(RemotePath.NameOf(l.Path))) { Wrap = true, Link = static (ref Html h, LinkView l) => h.Set(Attr.Href, FileLinks.Entry(l.Place, l.Path)) },
            new("files.col.where", (ref Html h, LinkView l) => { PlaceTitle(ref h, l.Place); h.Text(" " + FileLinks.Up(l.Path)); }) { From = ColumnFrom.M },
            new("files.fx.links_col_until", static (ref Html h, LinkView l) => h.At(l.Expires)) { Width = ColumnWidth.Medium },
            new("files.fx.links_col_loads", static (ref Html h, LinkView l) => h.Number(l.Downloads)) { End = true, Width = ColumnWidth.Narrow },
        };
        page.Add(new Table<LinkView>(_allLinks, columns, "files.fx.links_none")
        {
            Explorer = true, LabelKey = "files.fx.nav_links", Empty = new EmptyState("globe", "files.fx.links_none", "files.fx.links_hint"),
            Actions = static (ref Html h, LinkView l) => IconLink(ref h, "/files?view=links&end=" + l.Id.ToString("D"), "files.fx.links_end", Ic.X),
        });
    }

    // ---- the posts of this page ----

    private async Task<PageResult> Act(PageContext c, FormData form, string verb, string one)
    {
        if (!await Frame(c)) return PageResult.Again(FileErrors.Of("failed"));
        if (one.StartsWith("restore:", StringComparison.Ordinal)) (verb, one) = ("restore", one[8..]);
        Guid[] Ids() => [.. (one.Length > 0 ? [one] : form.GetAll("id")).Select(t => Guid.TryParse(t, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct()];
        switch (verb)
        {
            case "pin" or "unpin":
                var pin = await c.Run(Get<SetPin>(c), new PinInput(_place, _path, verb == "pin"));
                return pin.Ok ? PageResult.Redirect(FileLinks.Folder(_place, _path)) : PageResult.Again(pin.Error!);
            case "ai" or "unai":
                var ai = await c.Run(Get<SetAiRelease>(c), new AiReleaseInput(_place, _path, verb == "ai"));
                return ai.Ok ? PageResult.Redirect(FileLinks.Folder(_place, _path), verb == "ai" ? "files.fx.ai_released" : "files.fx.ai_ended") : PageResult.Again(ai.Error!);
            case "undo":
                var batch = c.Caller?.UserId is { } me && Guid.TryParse(c.Query("batch"), out var named) ? Get<LastDelete>(c).Take(me, named) : null;
                if (batch is not { } last) return PageResult.Redirect("/files?view=trash", "files.fx.undo_gone");
                var undone = await c.Run(Get<RestoreTrash>(c), new TrashIds(last.Ids));
                return undone.Ok ? PageResult.Redirect(last.Back, "files.fx.restored_hint", [("n", undone.Value.Restored.Count)]) : PageResult.Again(undone.Error!);
            case "restore":
                var chosen = Ids();
                if (chosen.Length == 0) return PageResult.Redirect("/files?view=trash", "files.none_chosen");
                var back = await c.Run(Get<RestoreTrash>(c), new TrashIds(chosen));
                return back.Ok ? PageResult.Redirect("/files?view=trash", "files.fx.restored_hint", [("n", back.Value.Restored.Count)]) : PageResult.Again(back.Error!);
            case "purge":
                _view = "trash"; _ask = "purge"; _chosen = Ids();
                return _chosen.Length == 0 ? PageResult.Redirect("/files?view=trash", "files.none_chosen") : PageResult.Render();
            case "purge_go" or "empty_go":
                if (verb == "purge_go") { var gone = await c.Run(Get<DeleteForever>(c), new TrashPurge(null, Ids(), false)); return gone.Ok ? PageResult.Redirect("/files?view=trash", "files.fx.bin_deleted") : PageResult.Again(gone.Error!); }
                foreach (var place in new[] { FilePlaces.MineId, FilePlaces.SharedId })
                {
                    var emptied = await c.Run(Get<DeleteForever>(c), new TrashPurge(place, null, true));
                    if (!emptied.Ok) return PageResult.Again(emptied.Error!);
                }
                return PageResult.Redirect("/files?view=trash", "files.fx.bin_deleted");
            case "end_go":
                var ended = await c.Run(Get<DeleteLink>(c), form.Get("id"));
                return ended.Ok ? PageResult.Redirect("/files?view=links", "files.fx.links_ended") : PageResult.Again(ended.Error!);
            default:
                return PageResult.Redirect(FileLinks.Root);
        }
    }
}

/// <summary>A tile of the start page (decision 84): a place, its used and free space, or a way to add one.</summary>
internal sealed class StartTile(string href, string icon, IComponent name, UsageView? usage, string? lineKey) : IComponent
{
    public bool OwnWindow { get; init; }

    public void Write(ref Html h)
    {
        h.Open(Tag.Li); h.Open(Tag.A); h.Class("fx-drive"u8); h.Set(Attr.Href, href); if (OwnWindow) h.NewTab();
        h.Open(Tag.Span); h.Class("fx-drive-head"u8); Icon.Write(ref h, icon); h.Open(Tag.B); name.Write(ref h); h.Close(Tag.B); h.Close(Tag.Span);
        if (usage is { FreeBytes: { } free, TotalBytes: { } total and > 0 })
        {
            new Meter((int)Math.Clamp((total - free) * 100 / total, 0, 100), 100) { LabelKey = "files.fx.free_label" }.Write(ref h);
            h.Open(Tag.Span); h.Class("rm"u8); h.Bytes(free); h.Text(" "); h.T("files.fx.free_word"); h.Text(" / "); h.Bytes(total); h.Close(Tag.Span);
        }
        else if (usage?.UsedBytes is { } used) { h.Open(Tag.Span); h.Class("rm"u8); h.Bytes(used); h.Close(Tag.Span); }
        else if (usage?.Line is { Length: > 0 } line) { h.Open(Tag.Span); h.Class("rm"u8); h.Text(line); h.Close(Tag.Span); }
        else if (lineKey is not null) { h.Open(Tag.Span); h.Class("rm"u8); h.T(lineKey); h.Close(Tag.Span); }
        h.Close(Tag.A); h.Close(Tag.Li);
    }
}

internal sealed class TileList(string titleKey, IReadOnlyList<IComponent> tiles) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("c/Meter.css");
        h.Open(Tag.Ul); h.Class("fx-drives"u8); h.AttrT(Attr.AriaLabel, titleKey);
        foreach (var t in tiles) t.Write(ref h);
        h.Close(Tag.Ul);
    }
}
