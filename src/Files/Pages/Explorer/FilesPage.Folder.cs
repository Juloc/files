using Base.Core;
using Base.Service;
using Base.Ui;

namespace Files.Explorer;

/// <summary>A folder and a search in it: the way, the one bar with the search, the table (or the list of names, or the tiles), the details of a chosen entry, the pages of a long folder and the folder's acts in the page's one bar.</summary>
public sealed partial class FilesPage
{
    private const string Bulk = "bulk-p";

    private string Folder(int page = 1) => FileLinks.Folder(_place, _path) + (_query.Length > 0 ? "&q=" + Uri.EscapeDataString(_query) : "") + (page > 1 ? "&page=" + page : "");

    private bool Writable => _folder?.Writable ?? _places.Places.FirstOrDefault(p => p.Id == _place) is { } p && PlaceAccess.Refusal(p) is null;

    private void DefineFolder(PageBody page)
    {
        var place = _folder?.Place ?? _found?.Place ?? _places.Places.FirstOrDefault(p => p.Id == _place) ?? new FilePlace(_place, _place);
        if (_path != "/")
        {
            if (Files.Drive.DriveShared.NameKey(place.Id, _path) is { } title) page.Title(title); else page.TitleOf(RemotePath.NameOf(_path));
            page.Back(FileLinks.Folder(place.Id, FileLinks.Up(_path)));
        }
        else if (FilePlaces.NameKey(place.Id) is { } key) page.Title(key); else page.TitleOf(place.Name);

        if (_error is { } error) { page.Add(ProblemCard(error)); return; }
        page.Add(FileCrumbs.Of(place, _found?.Path ?? _folder?.Path ?? _path));
        if (_slow)
        {
            page.Add(new Card(null, new Muted("files.slow"), new LinkButton(Folder(_from) + "&wait=1", "files.try_again", ButtonKind.Tonal) { IconName = Ic.Refresh }));
            return;
        }
        if (_folder is null && _found is null) return;
        if (place.Root) page.Add(new Notice("warn", new T("files.root_notice")));
        if (place.Id == FilePlaces.SharedId) page.Add(new Notice("info", new T("files.shared_notice")));
        else if (PlaceAccess.Refusal(place) is { } refusal) page.Add(new Notice("info", new T("err.files." + refusal)));

        var entries = _found is { } found ? _look.Order(found.Results, place.Id) : _look.Order(_folder!.Entries, place.Id);
        var pages = Math.Max(1, (entries.Count + PageRows - 1) / PageRows);
        var at = Math.Min(_from, pages);
        var rows = entries.Skip((at - 1) * PageRows).Take(PageRows).ToList();
        var writable = _folder?.Writable ?? Writable;
        var choose = Choose(place, writable, at);
        var content = new List<IComponent>();
        if (_look.As == "details" || _found is not null) content.Add(Table(place, rows, choose, writable, entries.Count));
        else
        {
            // the tray of the tiles and the list of names: the bar and the count in one line, the entries under it (no text stands bare on the page's ground)
            content.Add(new ListTray(SearchBar(place), Count(entries.Count),
                new EntryTiles(rows.Select(e => TileOf(place, e, writable)).ToList(), "files.title", Bulk, "p", new EmptyState("folder", "files.empty_folder", "files.empty_folder_text")) { Names = _look.As == "list" },
                new Form($"/files/bulk?{BulkQuery(place, at)}", [.. choose.Actions.Select(a => (IComponent)new Button(a.LabelKey, a.Kind) { IconName = a.Icon, Name = TableSelection<RemoteEntry>.ActionField, Value = a.Value })]) { Id = Bulk, Layout = "cluster script-hides" }));
        }
        if (pages > 1) content.Add(new PageLinks(n => Folder(n), at, pages));
        if (_folder?.Truncated == true) content.Add(new Notice("warn", new T("files.truncated")));
        if (_found?.Truncated == true) content.Add(new Notice("warn", new T(FilePlaces.IsLocal(place.Id) ? "files.search_truncated" : "files.fx.search_cut")));
        if (_folder?.Hidden > 0) content.Add(new Muted("files.hidden"));

        if (_folder is not null && _info.Length > 0 && _folder.Entries.FirstOrDefault(e => e.Name == _info) is { } chosen)
            page.Add(new MainSide([.. content], [InfoCard(place, chosen)]) { SideFirst = true });
        else foreach (var part in content) page.Add(part);

        page.Add(new ScriptFacts(place, _folder?.Path ?? _path, _folder is not null && writable, _session));
        page.Add(new FileMoves());
        if (_folder is not null) page.Add(new SurfaceMenu(SurfaceItems(place, writable)));
        var actions = _folder is null ? [] : Actions(place, writable);
        page.Add(new ActionBar(null, null, [.. actions]) { Pill = true, SelectionForm = Bulk, SelectionActions = choose.PillActions() });
    }

    private string BulkQuery(FilePlace place, int page) => "place=" + Uri.EscapeDataString(place.Id) + "&dir=" + Uri.EscapeDataString(_path) + (page > 1 ? "&page=" + page : "");

    private TableSelection<RemoteEntry> Choose(FilePlace place, bool writable, int page)
    {
        // "take-" is FilesPage.js's own: it remembers the chosen rows for a paste (without script the post just leads back)
        var actions = new List<BulkAction> { new("files.fx.copy", "take-copy", Ic.Copy) };
        if (writable) actions.Add(new("files.fx.cut", "take-cut", Ic.Scissors));
        actions.Add(new("files.fx.copy_to", "copy", Ic.Copy));
        if (writable) actions.Add(new("files.fx.move_to", "move", "arrows"));
        if (!place.Root) actions.Add(new("files.fx.download_zip", "zip", "download"));
        if (writable) actions.Add(new("files.delete", "delete", Ic.Trash, ButtonKind.QuietDanger));
        return new TableSelection<RemoteEntry>($"/files/bulk?{BulkQuery(place, page)}", "p", static (ref Html h, RemoteEntry e) => h.Set(Attr.Value, e.Path), [.. actions]);
    }

    private IComponent Count(int shown)
    {
        var text = new Counted(shown == 1 ? "files.fx.n_item_one" : "files.fx.n_items", shown);
        var hidden = _folder is { } f ? f.Entries.Count(e => e.Name.StartsWith('.')) : 0;
        return hidden == 0 || _look.Hidden ? text : new Row(text, new LinkButton(Folder() + "&hidden=1", "files.fx.hidden_show", ButtonKind.Quiet));
    }

    /// <summary>The order, the view and the hidden entries, each a plain link that the account remembers.</summary>
    private List<MenuItem> ViewItems(FilePlace place)
    {
        var items = new List<MenuItem> { MenuItem.Heading("files.fx.sort_menu") };
        items.AddRange(FolderLook.Sorts.Where(s => s != "made" || FilePlaces.IsLocal(place.Id))
            .Select(s => MenuItem.Link("files.fx.col_" + s, Folder() + "&sort=" + s, current: _look.Sort == s)));
        items.Add(MenuItem.Separator());
        items.Add(MenuItem.Link("files.fx.sort_asc", Folder() + "&dir=asc", current: !_look.Descending));
        items.Add(MenuItem.Link("files.fx.sort_desc", Folder() + "&dir=desc", current: _look.Descending));
        items.Add(MenuItem.Separator());
        items.Add(MenuItem.Link("files.fx.view_as_details", Folder() + "&as=details", "list", current: _look.As == "details"));
        items.Add(MenuItem.Link("files.fx.view_as_list", Folder() + "&as=list", "menu", current: _look.As == "list"));
        items.Add(MenuItem.Link("files.fx.view_as_tiles", Folder() + "&as=tiles", "grid", current: _look.As == "tiles"));
        items.Add(MenuItem.Separator());
        items.Add(MenuItem.Link(_look.Hidden ? "files.fx.hidden_hide" : "files.fx.hidden_show", Folder() + "&hidden=" + (_look.Hidden ? "0" : "1"), Ic.Eye));
        return items;
    }

    /// <summary>The one bar of the folder: the search (not on Drive, where it cannot go below the folder), the order and the view.</summary>
    private Toolbar SearchBar(FilePlace place) => new("files.search_label", FileLinks.Root)
    {
        Search = !FilePlaces.IsDrive(place.Id), SearchValue = _query, SearchPlaceholderKey = "files.search_placeholder", Keep = [("place", place.Id), ("path", _path)],
        // the other view one press away, as the bar had its switch
        Filters = [_look.As == "tiles" ? new(Folder() + "&as=details", "files.fx.view_as_details", "list") : new(Folder() + "&as=tiles", "files.fx.view_as_tiles", "grid")],
        Menu = new Menu("files.fx.sort_view", [.. ViewItems(place)]) { IconName = "sort" },
    };

    private Table<RemoteEntry> Table(FilePlace place, List<RemoteEntry> rows, TableSelection<RemoteEntry> choose, bool writable, int all)
    {
        var local = FilePlaces.IsLocal(place.Id);
        var searching = _found is not null;
        var columns = new List<Column<RemoteEntry>>
        {
            new("files.fx.col_name", (ref Html h, RemoteEntry e) => Name(ref h, place, e)) { SortKey = "name", Link = (ref Html h, RemoteEntry e) => h.Set(Attr.Href, EntryKinds.Target(place, e)) },
        };
        if (searching) columns.Add(new("files.col.where", (ref Html h, RemoteEntry e) => h.Text(FileLinks.Up(e.Path))) { From = ColumnFrom.M });
        columns.Add(new("files.fx.col_mod", (ref Html h, RemoteEntry e) => Stamp(ref h, e.Modified, e.ChangedBy)) { SortKey = "mod", From = ColumnFrom.M, Width = ColumnWidth.Medium });
        if (local && !searching) columns.Add(new("files.fx.col_made", (ref Html h, RemoteEntry e) => Stamp(ref h, e.Made, e.MadeBy)) { SortKey = "made", From = ColumnFrom.Xl, Width = ColumnWidth.Medium, PhoneHide = true });
        columns.Add(new("files.fx.col_size", static (ref Html h, RemoteEntry e) => { if (e.Kind == RemoteKind.File && e.Size >= 0) h.Bytes(e.Size); }) { SortKey = "size", End = true, Width = ColumnWidth.Narrow });
        var empty = searching ? new EmptyState("search", "files.search_none", "files.search_none_text") : new EmptyState("folder", "files.empty_folder", "files.empty_folder_text");
        return new Table<RemoteEntry>(rows, [.. columns], searching ? "files.search_none" : "files.empty_folder")
        {
            Explorer = true, FileList = true, LabelKey = "files.title", Key = "files", Empty = empty, Selection = choose,
            Head = SearchBar(place), Status = new TableStatus(Count(all)),
            Sort = new TableSort(_look.Sort, _look.Descending, Folder()),
            Actions = (ref Html h, RemoteEntry e) => RowActions(ref h, place, e, writable),
        };
    }

    private void Stamp(ref Html h, DateTimeOffset? when, Guid? by)
    {
        if (when is not { } at || at <= DateTimeOffset.UnixEpoch) return;
        h.At(at);
        if (by is { } id && _folder?.People.GetValueOrDefault(id) is { } person) { h.Text(" · "); h.Text(person); }
    }

    private FileMark Mark(FilePlace place, RemoteEntry e)
    {
        var badge = e.IsOpenable || EntryKinds.HasThumb(e) ? "" : EntryKinds.Badge(e.Name);
        return new FileMark { Folder = e.IsOpenable, Thumb = !e.IsOpenable && EntryKinds.HasThumb(e) ? EntryKinds.Thumb(place.Id, e.Path) : null, Kind = badge, Ending = badge.Length > 0 ? EntryKinds.Extension(e.Name) : "" };
    }

    private void Name(ref Html h, FilePlace place, RemoteEntry e) =>
        Mark(place, e).Entry(ref h, (ref Html h) => Files.Drive.DriveShared.WriteName(ref h, place.Id, e.Path, e.Name), (ref Html h) =>
        {
            if (e.Kind == RemoteKind.Link) Badge.Write(ref h, "files.link", "");
            if (e.IsOpenable && _released.Any(r => r.Place == place.Id && r.Path == e.Path)) { h.Open(Tag.Span); h.Class("muted"u8); h.AttrT(Attr.Title, "files.fx.ai_on"); Icon.WriteSmall(ref h, "bot"); h.Close(Tag.Span); }
        }, e.IsOpenable ? e.Path : null, e.Name.StartsWith('.'));          // a row dragged onto a folder, or files dropped on it (FilesPage.js)

    /// <summary>
    /// The acts of one entry, as the menu of its row, its tile and its line of the side tree has them (a right click and a long press open it). <paramref name="tree"/>: a line of the side tree, which is no row, so the link says its path;
    /// <paramref name="listed"/> false there: a folder on the way to the open one, which is not moved, renamed or deleted from under the view.
    /// </summary>
    private MenuItem[] ItemsOf(FilePlace place, RemoteEntry e, bool writable, bool tree = false, bool listed = true, FolderState? state = null)
    {
        var target = EntryKinds.Target(place, e);
        var items = new List<MenuItem>
        {
            MenuItem.Link("files.fx.open", target, e.IsOpenable ? "folder" : Ic.Eye),
            MenuItem.Link("files.fx.open_tab", target, Ic.External) with { NewTab = true },
            MenuItem.Link("files.fx.copy_path", "#path=" + Uri.EscapeDataString(e.Path), Ic.Copy),          // FilesPage.js puts it on the device's clipboard
            MenuItem.Separator(),
        };
        if (listed) items.Insert(2, MenuItem.Link("files.fx.details", Folder(_from) + "&info=" + Uri.EscapeDataString(e.Name), Ic.Info));
        var at = tree ? "&p=" + Uri.EscapeDataString(e.Path) : "";
        if (writable && listed) items.Add(MenuItem.Link("files.rename", FileLinks.At("rename", place.Id, e.Path), Ic.Edit));
        items.Add(MenuItem.Link("files.fx.copy", "#take=copy" + at, Ic.Copy));          // of this row: FilesPage.js, as "Copy path"
        if (writable && listed) items.Add(MenuItem.Link("files.fx.cut", "#take=cut" + at, Ic.Scissors));
        if (writable && e.IsOpenable) items.Add(MenuItem.Link("files.fx.paste", "#paste-into=" + Uri.EscapeDataString(e.Path), Ic.Clipboard));          // shown while something is taken
        items.Add(MenuItem.Submit("files.fx.copy_to", "one", "copy:" + e.Path, Ic.Copy, Bulk));
        if (writable && listed) items.Add(MenuItem.Submit("files.fx.move_to", "one", "move:" + e.Path, "arrows", Bulk));
        if (e.Kind == RemoteKind.File && !place.Root) items.Add(MenuItem.Link("files.download", FileLinks.Download(place.Id, e.Path), "download"));
        else if (e.IsOpenable && !place.Root) items.Add(MenuItem.Submit("files.fx.download_zip", "one", "zip:" + e.Path, "download", Bulk));
        if (e.Kind == RemoteKind.File && FilePlaces.IsLocal(place.Id)) items.Add(MenuItem.Link("files.fx.share", FileLinks.At("link", place.Id, e.Path), "upload"));
        if (e.IsOpenable)
        {
            var (pinned, released, inside) = state ?? new(_pins.Any(p => p.Place == place.Id && p.Path == e.Path), _released.Any(r => r.Place == place.Id && r.Path == e.Path),
                _released.Any(r => r.Place == place.Id && r.Path != e.Path && RemotePath.IsInside(r.Path, e.Path)));
            items.Add(MenuItem.Submit(pinned ? "files.fx.unpin" : "files.fx.pin", "one", (pinned ? "unpin:" : "pin:") + e.Path, "star", Bulk));
            if (!place.Root && !inside)
            {
                items.Add(MenuItem.Submit(released ? "files.fx.ai_end" : "files.fx.ai_release", "one", (released ? "unai:" : "ai:") + e.Path, "bot", Bulk));
            }
        }
        if (writable && listed) { items.Add(MenuItem.Separator()); items.Add(MenuItem.Submit("files.delete", "one", "delete:" + e.Path, Ic.Trash, Bulk, danger: true)); }
        return [.. items];
    }

    /// <summary>What the menu of a folder depends on: pinned, released for the AI, or holding a released folder.</summary>
    private readonly record struct FolderState(bool Pinned, bool Released, bool HoldsReleased);

    /// <summary>A wide table shows download, rename and delete as icons, and every row has its menu (the owner, 22 Dec).</summary>
    private void RowActions(ref Html h, FilePlace place, RemoteEntry e, bool writable)
    {
        if (e.Kind == RemoteKind.File && !place.Root) IconLink(ref h, FileLinks.Download(place.Id, e.Path), "files.download", "download");
        if (writable)
        {
            IconLink(ref h, FileLinks.At("rename", place.Id, e.Path), "files.rename", Ic.Edit);
            h.Open(Tag.Button); h.Class("btn"u8); h.Class("tbl"u8); h.Class("quiet"u8); h.Class("icon-only"u8); h.Class("danger-ink"u8); h.Class("row-wide"u8);
            h.Set(Attr.Type, "submit"); h.Set(Attr.FormId, Bulk); h.Set(Attr.NameOf, "one"); h.Set(Attr.Value, "delete:" + e.Path); h.AttrT(Attr.AriaLabel, "files.delete"); h.AttrT(Attr.Title, "files.delete");
            Icon.WriteSmall(ref h, Ic.Trash);
            h.Close(Tag.Button);
        }
        h.Open(Tag.Span); h.Class("t-more"u8);          // base's place of the row's menu (its right click and long press open it)
        new Menu("table.row_menu", ItemsOf(place, e, writable)).Write(ref h);
        h.Close(Tag.Span);
    }

    private static void IconLink(ref Html h, string href, string labelKey, string icon)
    {
        h.Open(Tag.A); h.Class("btn"u8); h.Class("tbl"u8); h.Class("quiet"u8); h.Class("icon-only"u8); h.Class("row-wide"u8); h.Set(Attr.Href, href); h.AttrT(Attr.AriaLabel, labelKey); h.AttrT(Attr.Title, labelKey);
        Icon.WriteSmall(ref h, icon);
        h.Close(Tag.A);
    }

    private EntryTile TileOf(FilePlace place, RemoteEntry e, bool writable) =>
        new(EntryKinds.Target(place, e), e.Path, e.Name, Mark(place, e), (ref Html h) => Files.Drive.DriveShared.WriteName(ref h, place.Id, e.Path, e.Name), new Menu("table.row_menu", ItemsOf(place, e, writable))) { Dir = e.IsOpenable ? e.Path : null };

    /// <summary>
    /// The menu of a line of the side tree: a folder of the open place has the acts of an entry (written once for all folders alike, <c>{v}</c> the path, <c>{n}</c> the name), anything else only opening (null).
    /// A folder on the way to the open one is not renamed, moved or deleted from under the view.
    /// </summary>
    private (string Key, Func<MenuItem[]> Lines)? TreeActs(string placeId, string folder, bool listed)
    {
        if (_folder is null || folder == "/" || placeId != _folder.Place.Id) return null;
        var place = _folder.Place;
        var writable = Writable;
        var pinned = _pins.Any(p => p.Place == placeId && p.Path == folder);
        var released = _released.Any(r => r.Place == placeId && r.Path == folder);
        var inside = _released.Any(r => r.Place == placeId && r.Path != folder && RemotePath.IsInside(r.Path, folder));
        return ($"folder-{(listed ? 1 : 0)}{(pinned ? 1 : 0)}{(released ? 1 : 0)}{(inside ? 1 : 0)}",
            () => ItemsOf(place, new RemoteEntry("{n}", "{v}", RemoteKind.Directory, 0, DateTimeOffset.UnixEpoch, ""), writable, tree: true, listed, new(pinned, released, inside)));
    }

    /// <summary>The menu of the empty room of the folder: the acts of the folder's bar.</summary>
    private MenuItem[] SurfaceItems(FilePlace place, bool writable)
    {
        var here = FileLinks.Folder(place.Id, _path);
        var items = new List<MenuItem>();
        if (writable)
        {
            items.Add(MenuItem.Link("files.fx.paste", "#paste", Ic.Clipboard));
            items.Add(MenuItem.Link("files.fx.paste_clear", "#paste-clear", Ic.X));
            items.Add(MenuItem.Link("files.upload", FileLinks.At("upload", place.Id, _path, "dir"), "upload", dialog: true));
            items.Add(MenuItem.Link("files.new_folder", FileLinks.At("new-folder", place.Id, _path, "dir"), "folder", dialog: true));
            items.Add(MenuItem.Link("files.fx.new_file", FileLinks.At("new-folder", place.Id, _path, "dir") + "&kind=file", "file", dialog: true));
        }
        if (_path != "/")
        {
            var pinned = _pins.Any(p => p.Place == place.Id && p.Path == _path);
            items.Add(MenuItem.Post(pinned ? "files.fx.unpin" : "files.fx.pin", here, "star", false, ("do", pinned ? "unpin" : "pin")));
        }
        if (!place.Root)
        {
            var exact = _released.Any(r => r.Place == place.Id && r.Path == _path);
            if (exact || !_released.Any(r => r.Place == place.Id && RemotePath.IsInside(r.Path, _path)))
                items.Add(MenuItem.Post(exact ? "files.fx.ai_end" : "files.fx.ai_release", here, "bot", false, ("do", exact ? "unai" : "ai")));
        }
        return [.. items];
    }

    /// <summary>The details of one entry beside the list (above it on a phone): the picture, the facts and the acts, all of them links and forms.</summary>
    private IComponent InfoCard(FilePlace place, RemoteEntry e)
    {
        var facts = new List<(string, IComponent)> { ("files.fact.kind", new T(e.IsOpenable ? "files.kind_folder" : e.Kind == RemoteKind.Link ? "files.kind_link" : "files.kind_file")) };
        if (e.Kind == RemoteKind.File && e.Size >= 0) facts.Add(("files.fact.size", new BytesText(e.Size)));
        if (e.Modified > DateTimeOffset.UnixEpoch) facts.Add(("files.fact.modified", new Stamped(e.Modified, e.ChangedBy is { } c ? _folder!.People.GetValueOrDefault(c) : null)));
        if (e.Made is { } made) facts.Add(("files.fx.col_made", new Stamped(made, e.MadeBy is { } m ? _folder!.People.GetValueOrDefault(m) : null)));
        facts.Add(("files.fact.path", new PathText(place.Id, e.Path)));
        var parts = new List<IComponent>();
        var x = EntryKinds.Extension(e.Name);
        if (e.Kind == RemoteKind.File && !place.Root && x is "png" or "jpg" or "jpeg" or "gif" or "webp" or "avif")
            parts.Add(new Figure(e.Size <= _folder!.Config.PreviewBytes ? FileLinks.Preview(place.Id, e.Path) : EntryKinds.Thumb(place.Id, e.Path)));
        parts.Add(new Facts([.. facts]));
        if (_links.Count > 0) parts.Add(new Row(new Muted(new Say(_links.Count == 1 ? "files.fx.link_active_one" : "files.fx.link_active_n", ("0", _links.Count.ToString()))), new LinkButton("/files?view=links", "files.fx.links_view", ButtonKind.Quiet)));
        var buttons = new List<IComponent> { new LinkButton(EntryKinds.Target(place, e), "files.open", ButtonKind.Primary) { IconName = e.IsOpenable ? "folder" : Ic.Eye } };
        buttons.Add(new LinkButton(FileLinks.Entry(place.Id, e.Path), "files.more", ButtonKind.Quiet) { IconName = Ic.More });
        buttons.Add(new LinkButton(Folder(_from), "common.close", ButtonKind.Quiet) { IconName = Ic.X });
        parts.Add(new ActionRow([.. buttons]));
        return new Card(null, [new El(Tag.H2, new Text(e.Name)).Class("ct wrap-anywhere"), .. parts]);
    }

    /// <summary>The acts of the folder itself, in the page's one bar.</summary>
    private List<IComponent> Actions(FilePlace place, bool writable)
    {
        var here = FileLinks.Folder(place.Id, _path);
        var actions = new List<IComponent>();
        if (writable)
        {
            actions.Add(new LinkButton(FileLinks.At("upload", place.Id, _path, "dir"), "files.upload", ButtonKind.Primary) { IconName = "upload" });
            // shown by FilesPage.js while something is taken (copied or cut), with the number
            actions.Add(new LinkButton("#paste", "files.fx.paste", ButtonKind.Tonal) { IconName = Ic.Clipboard });
            actions.Add(new LinkButton("#paste-clear", "files.fx.paste_clear", ButtonKind.Quiet) { IconName = Ic.X, IconOnly = true });
            actions.Add(new LinkButton(FileLinks.At("new-folder", place.Id, _path, "dir"), "files.new_folder", ButtonKind.Quiet) { IconName = "folder" });
            actions.Add(new LinkButton(FileLinks.At("new-folder", place.Id, _path, "dir") + "&kind=file", "files.fx.new_file", ButtonKind.Quiet) { IconName = "file" });
        }
        else if (place.Access is not null)          // a machine set to "Read only": its one key allows writing (decision 139)
            actions.Add(new PostButton(FileLinks.Root + "/machines/access?id=" + Uri.EscapeDataString(place.Id), "files.fx.access_allow") { Kind = ButtonKind.Primary, IconName = Ic.Edit, Fields = [("access", FilePlace.Writes)] });
        if (_path != "/")
        {
            var pinned = _pins.Any(p => p.Place == place.Id && p.Path == _path);
            actions.Add(new PostButton(here, pinned ? "files.fx.unpin" : "files.fx.pin") { IconName = "star", Fields = [("do", pinned ? "unpin" : "pin")] });
        }
        else if (_pins.Any(p => p.Place == place.Id && p.Path == "/")) actions.Add(new PostButton(here, "files.fx.unpin") { IconName = "star", Fields = [("do", "unpin")] });
        if (!place.Root)
        {
            var exact = _released.Any(r => r.Place == place.Id && r.Path == _path);
            if (exact || !_released.Any(r => r.Place == place.Id && RemotePath.IsInside(r.Path, _path)))
                actions.Add(new PostButton(here, exact ? "files.fx.ai_end" : "files.fx.ai_release") { IconName = "bot", Fields = [("do", exact ? "unai" : "ai")] });
        }
        if (FilePlaces.IsDrive(place.Id)) actions.Add(new LinkButton(Files.Drive.DriveConnectPage.Manage, "files.drive.manage", ButtonKind.Quiet) { IconName = "sliders", OwnWindow = true, InMenu = true });
        if (place.Access == FilePlace.Writes)
            actions.Add(new PostButton(FileLinks.Root + "/machines/access?id=" + Uri.EscapeDataString(place.Id), "files.access_read") { IconName = Ic.Eye, Fields = [("access", FilePlace.Reads)] });
        if (_path == "/" && !FilePlaces.IsLocal(place.Id) && !FilePlaces.IsDrive(place.Id))
            actions.Add(new LinkButton("/files/machines/remove?id=" + Uri.EscapeDataString(place.Id), place.Id.StartsWith("h-", StringComparison.Ordinal) ? "files.fx.machine_forget" : "files.fx.machine_remove", ButtonKind.Quiet) { IconName = Ic.Trash, InMenu = true });
        return actions;
    }
}
