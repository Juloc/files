using Base.Ui;

namespace Files.Explorer;

/// <summary>The words a scripted page needs (I18N-01): they travel as <c>data-t-*</c> attributes of its root (the name of the attribute is the key with "." and "_" turned into "-"), so a script has no text of its own.</summary>
internal static class FxTexts
{
    /// <summary>The codes of errors a page may show in words (<c>err.files.&lt;code&gt;</c>); any other code is shown as "failed".</summary>
    public static readonly string[] ErrorCodes =
    [
        "exists", "not_found", "denied", "invalid_name", "invalid_path", "too_large", "machine_read_only", "rate_limited", "busy", "not_text", "changed", "into_itself", "same_place", "not_empty",
        "type_mismatch", "target_is_link", "connection_lost", "failed", "too_many_items", "protected_path", "not_a_file", "job_not_found", "cancelled", "audit_failed", "too_deep", "link_place", "too_many_links", "trash_other_disk", "trash_place", "trash_lost", "search_place",
        "no_space", "drive_connect", "read_only", "login_required", "password_required", "password_unreadable", "logon_failed", "unreachable", "timeout", "sftp_unavailable", "too_many_sessions", "host_key_changed", "connection_not_found"
    ];

    /// <summary>The words of a scripted page as attributes of its root: one attribute per key.</summary>
    public static void Write(ref Html h, IEnumerable<string> keys)
    {
        foreach (var key in keys) h.AttrT(Attr.Data(Attribute(key)), key);
    }

    public static string Attribute(string key) => "t-" + key.Replace('.', '-').Replace('_', '-');
}

/// <summary>
/// The places in base's side menu (decisions 132 and 144) as base's <see cref="SideTree"/>: the person's own files, Shared, each Google Drive, the machines, the favourites, the shared links and the bin. Under the place that is open the way to the open folder is unfolded, and under that folder its subfolders (at most <see cref="Shown"/>), one step per level.
/// The levels above show only the names on the way, so the tree costs no read of its own: the subfolders are the ones the page has listed already. Every place and folder has a menu for the right click; the explorer gives it the acts of the folder, the other pages open and open in a new tab.
/// <c>data-bar</c> marks what a phone's bar of places holds, with its short name (<c>BarKeys.js</c> draws it).
/// </summary>
internal sealed class SidePlaces(IReadOnlyList<FilePlace> places, string current, string path = "/", IReadOnlyList<PinView>? pins = null, string view = "",
    IReadOnlyList<RemoteEntry>? folders = null, bool cut = false, Func<string, string, bool, (string Key, Func<MenuItem[]> Lines)?>? acts = null) : IComponent
{
    private const int Shown = 40, Indents = 6;          // deeper than this the lines no longer step in: the side list is narrow

    private readonly Dictionary<string, IReadOnlyList<MenuItem>> _menus = [];

    public void Write(ref Html h)
    {
        var machine = places.FirstOrDefault(IsNas) ?? places.FirstOrDefault(p => !FilePlaces.IsLocal(p.Id) && !FilePlaces.IsDrive(p.Id));
        var rows = new List<SideRow>();
        foreach (var p in places)
        {
            var href = p.Asleep ? "/files/wake?place=" + Uri.EscapeDataString(p.Id) : FileLinks.Folder(p.Id);
            var key = FilePlaces.NameKey(p.Id);
            var bar = FilePlaces.IsLocal(p.Id) || p == machine;
            rows.Add(Menu(new SideRow(href, IconOf(p), key) { Text = p.Name, Current = p.Id == current && path == "/", On = p.Id == current, Bar = bar, BarKey = key == "files.place_mine" ? "files.fx.tab_mine" : "" }, p.Asleep ? null : p.Id, "/", false));
            if (p.Id == current) Tree(rows, p.Id);
        }
        if (pins is { Count: > 0 })
        {
            rows.Add(new SideRow("", "") { HeadKey = "files.fx.nav_favorites" });
            foreach (var pin in pins.Where(pin => places.Any(p => p.Id == pin.Place)))
            {
                var name = RemotePath.NameOf(pin.Path) is { Length: > 0 } n ? n : places.First(p => p.Id == pin.Place).Name;
                rows.Add(Menu(new SideRow(FileLinks.Folder(pin.Place, pin.Path), "star", Files.Drive.DriveShared.NameKey(pin.Place, pin.Path)) { Text = name }, pin.Place, pin.Path, false));
            }
        }
        rows.Add(Menu(new SideRow("/files?view=links", "globe", "files.fx.nav_links") { Current = view == "links" }), null, "/files?view=links", false));
        rows.Add(Menu(new SideRow("/files?view=trash", Ic.Trash, "files.fx.nav_trash") { Current = view == "trash", Bar = true }), null, "/files?view=trash", false));
        rows.Add(Menu(new SideRow("/files/machines/add", Ic.Plus, "files.fx.machine_add")), null, "/files/machines/add", false));
        new SideTree(rows) { Id = "fx-side", Menus = _menus }.Write(ref h);
    }

    /// <summary>The way to the open folder and the folders in it, each level a step under the one above.</summary>
    private void Tree(List<SideRow> rows, string place)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var built = "";
        for (var i = 0; i < parts.Length; i++)
        {
            built += "/" + parts[i];
            rows.Add(Menu(new SideRow(FileLinks.Folder(place, built), "folder", Files.Drive.DriveShared.NameKey(place, built)) { Text = parts[i], Current = i == parts.Length - 1, Depth = Math.Min(i + 1, Indents) }, place, built, false));
        }
        if (folders is not { Count: > 0 }) return;
        var depth = Math.Min(parts.Length + 1, Indents);
        foreach (var f in folders.Take(Shown)) rows.Add(Menu(new SideRow(FileLinks.Folder(place, f.Path), "folder", Files.Drive.DriveShared.NameKey(place, f.Path)) { Text = f.Name, Depth = depth }, place, f.Path, true));
        if (folders.Count > Shown || cut) rows.Add(Menu(new SideRow(FileLinks.Folder(place, built.Length == 0 ? "/" : built), Ic.More, "files.fx.tree_all") { Depth = depth }, null, FileLinks.Folder(place, built.Length == 0 ? "/" : built), false));
    }

    /// <summary>
    /// The line with its menu. A folder (<paramref name="place"/>) has the acts the explorer gives (<c>{v}</c> its path, <c>{n}</c> its name); anything else (<paramref name="place"/> null: <paramref name="path"/> is its address) only opens.
    /// Lines with the same acts share one menu.
    /// </summary>
    private SideRow Menu(SideRow row, string? place, string path, bool listed)
    {
        if (place is not null && acts?.Invoke(place, path, listed) is { } own)
        {
            if (!_menus.ContainsKey(own.Key)) _menus[own.Key] = own.Lines();
            return row with { Menu = own.Key, Value = path, Name = RemotePath.NameOf(path) };
        }
        _menus.TryAdd("open", [MenuItem.Link("files.fx.open", "{v}", "folder"), MenuItem.Link("files.fx.open_tab", "{v}", Ic.External) with { NewTab = true }]);
        return row with { Menu = "open", Value = place is null ? path : FileLinks.Folder(place, path) };
    }

    public static string IconOf(FilePlace p) => p.Id == FilePlaces.SharedId ? "user" : FilePlaces.IsLocal(p.Id) ? "folder" : FilePlaces.IsDrive(p.Id) ? "cloud" : IsNas(p) ? "database" : Ic.Monitor;

    /// <summary>A NAS: said so, or by what JulOS says of its system.</summary>
    private static bool IsNas(FilePlace p) => p.Nas || p.Sub is { } sub && (sub.Contains("synology", StringComparison.OrdinalIgnoreCase) || sub.Contains("nas", StringComparison.OrdinalIgnoreCase));
}
