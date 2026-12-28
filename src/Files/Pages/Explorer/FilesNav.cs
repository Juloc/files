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
/// The places in base's side menu (decisions 132 and 144): the person's own files, Shared, each Google Drive, the machines, the favourites, the shared links and the bin, as plain links. Under the place that is open the way to the open folder is unfolded, and under that folder its subfolders (at most <see cref="Shown"/>), one indent with a line per level; every line is a link.
/// The levels above show only the names on the way, so the tree costs no read of its own: the subfolders are the ones the page has listed already.
/// <c>data-bar</c> marks what a phone's bar of places holds, with its short name (<c>BarKeys.js</c> draws it).
/// </summary>
internal sealed class SidePlaces(IReadOnlyList<FilePlace> places, string current, string path = "/", IReadOnlyList<PinView>? pins = null, string view = "",
    IReadOnlyList<RemoteEntry>? folders = null, bool cut = false) : IComponent
{
    private static readonly Attr DataBar = Attr.Data("bar");
    private const int Shown = 40, Indents = 6;          // deeper than this the lines no longer step in: the side list is narrow

    public void Write(ref Html h)
    {
        var machine = places.FirstOrDefault(IsNas) ?? places.FirstOrDefault(p => !FilePlaces.IsLocal(p.Id) && !FilePlaces.IsDrive(p.Id));
        h.Open(Tag.Div); h.Set(Attr.Id, "fx-side"); h.Class("fx-side"u8);
        foreach (var p in places)
        {
            var icon = IconOf(p);
            Row(ref h, p.Asleep ? "/files/wake?place=" + Uri.EscapeDataString(p.Id) : FileLinks.Folder(p.Id), icon, FilePlaces.NameKey(p.Id), p.Name, p.Id == current && path == "/", FilePlaces.IsLocal(p.Id) || p == machine, p.Id == current);
            if (p.Id == current) Tree(ref h, p.Id);
        }
        if (pins is { Count: > 0 })
        {
            h.Open(Tag.Div); h.Class("fx-side-h"u8); h.T("files.fx.nav_favorites"); h.Close(Tag.Div);
            foreach (var pin in pins.Where(pin => places.Any(p => p.Id == pin.Place)))
            {
                var name = RemotePath.NameOf(pin.Path) is { Length: > 0 } n ? n : places.First(p => p.Id == pin.Place).Name;
                Row(ref h, FileLinks.Folder(pin.Place, pin.Path), "star", Files.Drive.DriveShared.NameKey(pin.Place, pin.Path), name, false, false);
            }
        }
        Row(ref h, "/files?view=links", "globe", "files.fx.nav_links", "", view == "links", false);
        Row(ref h, "/files?view=trash", Ic.Trash, "files.fx.nav_trash", "", view == "trash", true);
        Row(ref h, "/files/machines/add", Ic.Plus, "files.fx.machine_add", "", false, false);
        h.Close(Tag.Div);
    }

    /// <summary>The way to the open folder and the folders in it, each level inside the one above.</summary>
    private void Tree(ref Html h, string place)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var open = 0;
        void Deeper(ref Html h)
        {
            if (open >= Indents) return;
            h.Open(Tag.Div); h.Class("fx-tree"u8); open++;
        }
        var built = "";
        for (var i = 0; i < parts.Length; i++)
        {
            built += "/" + parts[i];
            Deeper(ref h);
            Row(ref h, FileLinks.Folder(place, built), "folder", Files.Drive.DriveShared.NameKey(place, built), parts[i], i == parts.Length - 1, false);
        }
        if (folders is { Count: > 0 })
        {
            Deeper(ref h);
            foreach (var f in folders.Take(Shown)) Row(ref h, FileLinks.Folder(place, f.Path), "folder", Files.Drive.DriveShared.NameKey(place, f.Path), f.Name, false, false);
            if (folders.Count > Shown || cut) Row(ref h, FileLinks.Folder(place, built.Length == 0 ? "/" : built), Ic.More, "files.fx.tree_all", "", false, false);
        }
        while (open-- > 0) h.Close(Tag.Div);
    }

    public static string IconOf(FilePlace p) => p.Id == FilePlaces.SharedId ? "user" : FilePlaces.IsLocal(p.Id) ? "folder" : FilePlaces.IsDrive(p.Id) ? "cloud" : IsNas(p) ? "database" : Ic.Monitor;

    /// <summary>A NAS: said so, or by what JulOS says of its system.</summary>
    private static bool IsNas(FilePlace p) => p.Nas || p.Sub is { } sub && (sub.Contains("synology", StringComparison.OrdinalIgnoreCase) || sub.Contains("nas", StringComparison.OrdinalIgnoreCase));

    private static void Row(ref Html h, string href, string icon, string? key, string name, bool here, bool bar, bool on = false)
    {
        h.Open(Tag.A); h.Class("nav-item"u8); h.Set(Attr.Href, href); if (key is null) h.Set(Attr.Title, name); if (here) h.Set(Attr.AriaCurrent, "page");
        if (on) h.Set(Attr.Data("on"), "1");          // the place of the open folder, marked in the phone's bar
        if (bar) { if (key == "files.place_mine") h.AttrT(DataBar, "files.fx.tab_mine"); else h.Set(DataBar, ""); }
        Icon.Write(ref h, icon);
        h.Open(Tag.Span); h.Class("grow"u8); if (key is not null) h.T(key); else h.Text(name); h.Close(Tag.Span);
        h.Close(Tag.A);
    }
}
