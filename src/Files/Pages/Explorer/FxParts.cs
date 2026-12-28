using Base.Ui;

namespace Files.Explorer;

/// <summary>The words the explorer's script needs (I18N-01): they travel as <c>data-t-*</c> attributes of the explorer's root (the name of the attribute is the key with "." and "_" turned into "-"), so the script has no text of its own. A test keeps this list, the script and both text files the same.</summary>
internal static class FxTexts
{
    public static readonly string[] Keys =
    [
        "files.place_mine", "files.place_shared",
        "files.fx.address", "files.fx.address_hint", "files.fx.back", "files.fx.cancel", "files.fx.cancelled", "files.fx.clear", "files.fx.close", "files.fx.col_mod", "files.fx.col_name", "files.fx.col_deleted", "files.fx.links_col_until", "files.fx.links_col_loads",
        "files.fx.col_size", "files.fx.col_type", "files.fx.collapse", "files.fx.comfy", "files.fx.copied_n", "files.fx.moved", "files.fx.pasted", "files.fx.file_made", "files.renamed", "files.folder_made", "files.fx.copy", "files.fx.copy_path", "files.fx.copying", "files.fx.create",
        "files.fx.cut", "files.fx.cut_n", "files.fx.delete", "files.fx.delete_final", "files.fx.delete_folders", "files.fx.delete_many", "files.fx.delete_one", "files.fx.deleting", "files.fx.done",
        "files.fx.download", "files.fx.empty", "files.fx.expand", "files.fx.filter", "files.fx.forward", "files.fx.hidden_hide", "files.fx.hidden_show", "files.fx.items",
        "files.fx.list", "files.fx.modified", "files.fx.more", "files.fx.moving", "files.fx.n_items", "files.fx.n_item_one", "files.fx.n_links", "files.fx.n_link_one", "files.fx.n_selected", "files.fx.name", "files.fx.name_required", "files.fx.new",
        "files.fx.new_file", "files.fx.new_folder", "files.fx.no_match", "files.fx.of_n", "files.fx.ok", "files.fx.open", "files.fx.paste", "files.fx.path", "files.fx.path_copied", "files.fx.pin",
        "files.fx.pinned", "files.fx.place", "files.fx.places", "files.fx.properties", "files.fx.read_only", "files.fx.refresh", "files.fx.rename", "files.fx.replace", "files.fx.replace_text",
        "files.fx.replace_title", "files.fx.replace_n", "files.fx.replace_title_n", "files.fx.replace_bin", "files.fx.replace_bin_n", "files.fx.replace_gone_n", "files.fx.retry", "files.fx.same_name", "files.fx.size", "files.fx.loading", "files.fx.tree_more", "files.fx.filter_in", "files.fx.col_made", "files.fx.replace_gone", "files.fx.search_cut", "files.fx.download_zip", "files.fx.zip_making", "files.fx.zip_ready", "files.fx.zip_left", "files.fx.tab_mine", "files.fx.filter_name", "files.fx.filter_reset", "files.fx.no_match_here", "files.fx.skipped", "files.fx.sort", "files.fx.tree", "files.fx.truncated",
        "files.fx.type", "files.fx.type_file", "files.fx.type_folder", "files.fx.type_plain", "files.fx.unpin", "files.fx.up", "files.fx.upload", "files.fx.uploaded", "files.fx.uploading",
        "files.fx.view_list", "files.fx.view_tiles",
        "files.fx.share", "files.fx.link_create", "files.fx.share_file",
        "files.fx.trashed_n", "files.fx.undo", "files.fx.restored_n", "files.fx.delete_forever", "files.fx.nav_trash", "files.fx.nav_links", "files.fx.bin_hint", "files.fx.bin_from", "files.fx.bin_restore", "files.fx.bin_empty_btn", "files.fx.bin_none", "files.fx.bin_empty_ask", "files.fx.bin_purge_ask", "files.fx.bin_purge_one", "files.fx.bin_deleted", "files.fx.links_none", "files.fx.links_until", "files.fx.links_dl_n", "files.fx.links_dl_none", "files.fx.links_end", "files.fx.links_ended", "files.fx.links_end_ask", "files.fx.links_hint", "files.fx.link_active_one", "files.fx.link_active_n", "files.fx.clip_cut_one", "files.fx.clip_cut_n", "files.fx.clip_copy_one", "files.fx.clip_copy_n", "files.fx.clip_hint", "files.fx.paste_here",
        // the link dialog is the viewer's: the same words
        "files.vw.share_title", "files.vw.share_text", "files.vw.share_days", "files.vw.share_day", "files.vw.share_week", "files.vw.share_month", "files.vw.share_create", "files.vw.share_ready", "files.vw.share_copy", "files.vw.share_copied", "files.vw.share_copy_failed",
        "files.fx.details", "files.fx.details_close", "files.fx.details_none", "files.fx.details_props", "files.fx.details_selection", "files.fx.details_sum", "files.fx.view_as_details", "files.fx.panes", "files.fx.pane_nav", "files.fx.pane_details", "files.fx.pane_preview", "files.fx.entries_label", "files.fx.links_view", "files.fx.free_n", "files.fx.free_of", "files.fx.nav_favorites", "files.fx.nav_machines", "files.fx.nav_places", "files.fx.nav_start", "files.fx.open_tab", "files.fx.search_in", "files.fx.searching", "files.fx.no_found", "files.fx.search_start", "files.fx.select", "files.fx.select_all", "files.fx.sort_asc", "files.fx.sort_desc", "files.fx.sort_menu", "files.fx.sort_view", "files.fx.start_favorites", "files.fx.start_places", "files.fx.start_recent", "files.fx.tap_wake", "files.fx.asleep", "files.fx.tap_connect", "files.fx.drive_readonly", "files.drive.title", "files.fx.tab_close", "files.fx.tab_new", "files.fx.phone_title", "files.fx.tab_one", "files.fx.tab_start", "files.fx.tabs_n", "files.fx.tabs_title", "files.fx.today", "files.fx.view_as_list", "files.fx.view_as_tiles", "files.fx.view_menu", "files.fx.yesterday",
        // the machines (decisions 69 and 70): the line under a drive, the logon dialog, the warning for a changed key, the card and the menu of a machine
        "files.fx.ai_release", "files.fx.ai_end", "files.fx.ai_on", "files.fx.ai_released", "files.fx.ai_ended",
        "files.fx.drive_manage", "files.drive.connect", "files.drive.shared_with_me", "files.fx.usage_used", "files.fx.usage_login", "files.fx.machine_add", "files.fx.machine_remove", "files.fx.machine_remove_text", "files.fx.machine_forget", "files.fx.machine_forget_text", "files.fx.machine_removed",
        "files.fx.login_title", "files.fx.login_text", "files.fx.password_text", "files.fx.login", "files.fx.password", "files.fx.remember", "files.fx.login_go", "files.machine_address", "files.login_address_hint", "files.access", "files.access_write", "files.access_read", "files.fx.access_allow", "files.fx.access_writes", "files.fx.access_reads", "files.fx.changed_title", "files.fx.changed_text", "files.fx.changed_no", "files.fx.changed_go"
    ];

    /// <summary>The codes of errors the script may show (<c>err.files.&lt;code&gt;</c>); any other code is shown as "failed".</summary>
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
/// The root of the scripted explorer. Its content is the explorer's first state, written by the server (the places, the folder, the table, the forms): it is what works without script and what a place's own refusal looks like. The script
/// (<c>FilesPage.js</c>) replaces it. The attributes carry what the script needs and nothing private: where the icons are, whether the person administers, and the words.
/// </summary>
/// <summary>The place in the top bar (decision 438) that the explorer's script fills with its tabs; empty (and flat) without script.</summary>
internal sealed class FxTabsSlot : IComponent
{
    // a phone's only (base's slot-phone): a computer has the side menu and no bar
    public void Write(ref Html h) { h.Open(Tag.Div); h.Set(Attr.Id, "fx-tabs-slot"); h.Class("slot-phone"u8); h.Close(Tag.Div); }
}

/// <summary>The part of base's side menu that the explorer's script fills with the places and their folders (decision 130). Without script it is empty: the bar of places on the page is the way then.</summary>
internal sealed class FxSide : IComponent
{
    public void Write(ref Html h) { h.Open(Tag.Div); h.Set(Attr.Id, "fx-side"); h.Close(Tag.Div); }
}

/// <summary>
/// The places in base's side menu beside one file (viewer, editor; decision 132): the person's own files, Shared, each Google Drive, the machines, the shared links and the bin, as real links. <c>data-bar</c> marks what a phone's
/// bar of places holds, with its short name (<c>BarKeys.js</c> draws it).
/// </summary>
internal sealed class SidePlaces(IReadOnlyList<FilePlace> places, string current) : IComponent
{
    private static readonly Attr DataBar = Attr.Data("bar");

    public void Write(ref Html h)
    {
        var machine = places.FirstOrDefault(IsNas) ?? places.FirstOrDefault(p => !FilePlaces.IsLocal(p.Id) && !FilePlaces.IsDrive(p.Id));
        h.Open(Tag.Div); h.Set(Attr.Id, "fx-side"); h.Flag(Attr.Hidden);          // the script gives the rows the look of base's menu and shows them; without it the way back in the head is the way
        foreach (var p in places)
        {
            var icon = p.Id == FilePlaces.SharedId ? "user" : FilePlaces.IsLocal(p.Id) ? "folder" : FilePlaces.IsDrive(p.Id) ? "cloud" : IsNas(p) ? "database" : Ic.Monitor;
            Row(ref h, p.Asleep ? "/files/wake?place=" + Uri.EscapeDataString(p.Id) : FileLinks.Folder(p.Id), icon, FilePlaces.NameKey(p.Id), p.Name, p.Id == current, FilePlaces.IsLocal(p.Id) || p == machine);
        }
        Row(ref h, "/files?view=links", "globe", "files.fx.nav_links", "", false, false);
        Row(ref h, "/files?view=trash", Ic.Trash, "files.fx.nav_trash", "", false, true);
        h.Close(Tag.Div);
    }

    /// <summary>A NAS as the explorer's script knows one: said so, or by what JulOS says of its system.</summary>
    private static bool IsNas(FilePlace p) => p.Nas || p.Sub is { } sub && (sub.Contains("synology", StringComparison.OrdinalIgnoreCase) || sub.Contains("nas", StringComparison.OrdinalIgnoreCase));

    private static void Row(ref Html h, string href, string icon, string? key, string name, bool here, bool bar)
    {
        h.Open(Tag.A); h.Set(Attr.Href, href); if (here) h.Set(Attr.AriaCurrent, "page");
        if (bar) { if (key == "files.place_mine") h.AttrT(DataBar, "files.fx.tab_mine"); else h.Set(DataBar, ""); }
        Icon.Write(ref h, icon);
        h.Open(Tag.Span); h.Class("grow"u8); if (key is not null) h.T(key); else h.Text(name); h.Close(Tag.Span);
        h.Close(Tag.A);
    }
}

/// <summary>"Page x of y" of the list (decision 131): base's key and card for a list whose rows the explorer's script holds. The script puts the key into the pill; hidden until a folder has more than one page.</summary>
internal sealed class FxPages(ListPlace place) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Set(Attr.Id, "fx-pages");
        h.Open(Tag.Div); h.Flag(Attr.Hidden); new PageKey(place).Write(ref h); h.Close(Tag.Div);
        Pager.Held(place).Write(ref h);
        h.Close(Tag.Div);
    }
}

internal sealed class FxRoot(bool plain, string look, ListPlace? pages, params IComponent[] first) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("c/Dock.css");           // base's bar of places at the bottom of a phone (decision 114): its frame without a menu has none, so the script writes it
        h.Use("c/Meter.css");          // the script writes the bars of the places itself, and a page only gets the looks of the parts the server wrote
        h.Open(Tag.Div); h.Set(Attr.Id, "fx"); h.Class("fx"u8); h.Set(Attr.Data("fx"), "1"); h.Set(Attr.Data("icons"), h.Icons.File);
        if (plain) h.Set(Attr.Data("plain"), "1");
        h.Set(Attr.Data("look"), look);
        FxTexts.Write(ref h, FxTexts.Keys);
        FxTexts.Write(ref h, FxTexts.ErrorCodes.Select(c => "err.files." + c));
        foreach (var c in first) c.Write(ref h);
        if (!plain && pages is not null) new FxPages(pages).Write(ref h);
        h.Close(Tag.Div);
    }
}
