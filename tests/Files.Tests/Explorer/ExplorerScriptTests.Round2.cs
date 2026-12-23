using System.Text.RegularExpressions;

namespace Files.Tests.Explorer;

/// <summary>The second round of the user test (decision 50 on): the logic of the explorer's script that must not drift, read from the source like the tests before it (the script owns no framework to run it in).</summary>
public sealed partial class ExplorerScriptTests
{
    [Fact]
    public void Google_is_never_opened_in_the_page_itself_only_in_a_window_of_its_own()
    {
        var script = Source("FilesPage.js");
        // the page may stand in a frame of the desk, and Google refuses a frame (decision 108)
        Assert.DoesNotContain("location.assign(MANAGE)", script);
        Assert.DoesNotContain("location.assign('/drive/connect", script);
        Assert.Contains("window.open(MANAGE, '_blank')", script);
        Assert.Contains("Object.assign(offer.link, { target: '_blank', rel: 'opener' });", script);
        // what the window says is heard, and the page is not loaded again for it
        Assert.Contains("e.data !== 'drive-connected' && e.data !== 'drive-gone'", script);
    }

    [Fact]
    public void Delete_in_an_own_place_asks_nothing_and_the_undo_gives_back_exactly_the_ids_the_door_returned()
    {
        var script = Source("FilesPage.js");
        // an own place has a bin: no question; a machine keeps the question with "cannot be undone"
        Assert.Contains("if (!hasBin(place)) {", script);
        Assert.Contains("t('files.fx.delete_final')", script);
        // the note is made from the ids of the answer and from nothing else; its button restores those ids
        Assert.Contains("if (d.trash?.length) undoNote(d.trash);", script);
        Assert.Contains("run: () => undoDelete(ids)", script);
        Assert.Contains("api('/api/files/trash/restore', { ids })", script);
        Assert.Contains("const UNDO_MS = 8000;", script);
        // a bin on another disk: asked once, then the delete for good is sent with the flag (never silent)
        Assert.Contains("e.code !== 'files.trash_other_disk'", script);
        Assert.Contains("{ place, paths, recursive, permanent: true }", script);
    }

    [Fact]
    public void The_recycle_bin_is_a_view_of_the_explorer_reached_from_the_navigation_pane_and_the_start_page()
    {
        var script = Source("FilesPage.js");
        // a tab holds the view as a pseudo place; the address says ?view=trash so the way back and a reload find it again
        Assert.Contains("const BIN = '#trash', LINKS = '#links';", script);
        Assert.Contains("`/files?view=${view}`", script);
        Assert.Contains("item('trash', t('files.fx.nav_trash')", script);
        // from the start page (decision 84): a line of base's "⋮", not a tile
        Assert.Contains("{ label: t('files.fx.nav_trash'), icon: 'trash', run: () => go(BIN, '') }", script);
        // one list of both own places; restore and delete for good go through the doors of decision 47
        Assert.Contains("/api/files/trash?place=", script);
        Assert.Contains("api('/api/files/trash/restore', { ids })", script);
        Assert.Contains("api('/api/files/trash/delete', { place: p.id, all: true })", script);
        Assert.Contains("api('/api/files/trash/delete', body)", script);
        // deleting for good is asked first
        Assert.Contains("if (!await ask({ title: t('files.fx.delete_forever')", script);
    }

    [Fact]
    public void The_links_view_lists_all_links_ends_one_by_the_delete_door_and_the_details_say_how_many_are_live()
    {
        var script = Source("FilesPage.js");
        Assert.Contains("item('globe', t('files.fx.nav_links')", script);
        Assert.Contains("{ label: t('files.fx.nav_links'), icon: 'globe', run: () => go(LINKS, '') }", script);
        Assert.Contains("api('/api/files/links')", script);
        Assert.Contains("api(`/api/files/links/${encodeURIComponent(l.id)}`, undefined, 'DELETE')", script);
        // no confirm page any more (decision 72): the script never goes to /confirm and keeps no stored request
        Assert.DoesNotContain("/confirm", script);
        Assert.DoesNotContain("files.pending", script);
        // the address is never in the list: Copy only where this tab remembers the one it made
        Assert.Contains("sessionStorage.getItem('files.linkurls')", script);
        Assert.Contains("t('files.fx.link_active_one')", script);
    }

    [Fact]
    public void The_paste_bar_stays_across_folder_changes_until_pasted_or_cancelled()
    {
        var script = Source("FilesPage.js");
        // opening another folder (go) never touches the clipboard
        var go = script[script.IndexOf("async function go(", StringComparison.Ordinal)..script.IndexOf("function setAddress(", StringComparison.Ordinal)];
        Assert.DoesNotContain("clip", go);
        // it ends in exactly two places: the cut that was pasted, and the cross
        Assert.Equal(2, Regex.Matches(script, @"S\.clip = null").Count);
        Assert.Contains("if (clip.mode === 'cut' && S.clip === clip) S.clip = null;", script);
        Assert.Contains("const clipCancel = () => { S.clip = null;", script);
        // the bar's button pastes into the open folder and waits where nothing can be pasted
        Assert.Contains("dPaste.hidden = !S.clip || viewNow() === 'trash';", script);
        Assert.Contains("disabled: !canWrite(), onclick: () => paste(S.path)", script);
        Assert.Contains("paintClip();\n    paintDetails();", script);
    }

    [Fact]
    public void The_viewer_deletes_to_the_bin_goes_to_the_next_picture_and_offers_the_undo_of_exactly_that_item()
    {
        var script = Source("ViewPage.js");
        // the actions stand twice: for a computer (pill and its "⋮") and for a phone (top bar and its "⋮")
        foreach (var key in new[] { "files.vw.share", "files.vw.details", "files.vw.rename", "files.vw.delete" })
            Assert.True(Regex.Matches(script, Regex.Escape($"t('{key}')")).Count >= 2, key);
        Assert.Contains("const hasBin = place === 'mine' || place === 'shared';", script);
        Assert.Contains("if (!hasBin && !await confirmAsk(", script);
        Assert.Contains("siblings = siblings.filter((p) => p !== was);", script);
        Assert.Contains("setPath(siblings[Math.min(idx, siblings.length - 1)]);", script);
        Assert.Contains("run: () => undo(ids)", script);
        Assert.Contains("api('/api/files/trash/restore', { ids })", script);
        // the last picture goes back to the folder, which carries the undo on
        Assert.Contains("sessionStorage.setItem('files.undo'", script);
        Assert.Contains("sessionStorage.getItem('files.undo')", Source("FilesPage.js"));
        // the stage is black for pictures and video
        Assert.Contains(".vw-stage.vw-black { background: oklch(0 0 0); }", Source("ViewPage.css"));
        Assert.Contains("const dark = IMAGE.has(extOf(name))", script);
    }

    [Fact]
    public void Below_1100_px_the_details_overlay_opens_only_by_the_button_and_closes_with_the_folder()
    {
        var script = Source("FilesPage.js");
        Assert.Contains("const overlay = () => !phone() && matchMedia('(max-width: 1100px)').matches;", script);
        Assert.Contains("overlay() ? (S.detOver ? S.overKind : 'none') : S.pane", script);
        Assert.Contains("if (tab.place !== d.place || tab.path !== d.path) S.detOver = false;", script);
    }

    [Fact]
    public void The_view_menu_has_the_modes_and_the_panes_and_the_defaults_are_those_of_Windows_11()
    {
        var script = Source("FilesPage.js");
        var items = script[script.IndexOf("const viewItems = () => [", StringComparison.Ordinal)..script.IndexOf("const phoneItems", StringComparison.Ordinal)];
        foreach (var key in new[] { "view_as_details", "view_as_list", "view_as_tiles", "panes", "pane_nav", "pane_details", "pane_preview", "comfy", "hidden_show" })
            Assert.Contains($"t('files.fx.{key}')", items);
        // one pane of the two at a time: the pane has one kind, choosing one replaces the other
        Assert.Contains("setPane(paneKind() === 'preview' ? 'none' : 'preview')", items);
        // defaults: navigation on, no pane, the details view
        Assert.Contains("nav: pref('nav', '1') === '1'", script);
        Assert.Contains("pane: pref('pane', pref('details', '0') === '1' ? 'details' : 'none')", script);
        Assert.Contains("pref('view', 'details')", script);
        Assert.Contains(".fx-nonav .fx-tree { display: none; }", Source("FilesPage.css"));
        Assert.Contains("function previewOf(", script);
    }

    [Fact]
    public void On_a_phone_Properties_is_a_small_dialog_and_the_phone_has_no_pane()
    {
        var script = Source("FilesPage.js");
        Assert.Contains("const paneKind = () => (phone() ? 'none'", script);
        Assert.Contains("if (phone()) { detailsDialog(); return; }", script);
        var dlg = script[script.IndexOf("function detailsDialog()", StringComparison.Ordinal)..script.IndexOf("// ---------- upload", StringComparison.Ordinal)];
        Assert.Contains("class: 'sheet blocking size-s fx-details-dlg'", dlg);
        Assert.Contains("dlg.showModal()", dlg);
        Assert.Contains("el('div', { class: 'sheet-foot' }, el('div', { class: 'sheet-foot-end' }, closeBtn, foot))", dlg);
        Assert.Contains("t('files.fx.links_view')", dlg);
        Assert.Contains("listBox.focus(", dlg);
        Assert.DoesNotContain("S.sheet", script);
        // the menus are a sheet from below on a phone
        Assert.Contains("menu.classList.add('fx-menu-sheet')", script);
        Assert.Contains(".fx-menu.fx-menu-sheet {", Source("FilesPage.css"));
    }

    [Fact]
    public void The_phone_has_its_own_selection_menu_and_no_new_or_upload_in_the_dots()
    {
        var script = Source("FilesPage.js");
        var more = script[script.IndexOf("function phoneEntryItems()", StringComparison.Ordinal)..script.IndexOf("function newItems()", StringComparison.Ordinal)];
        Assert.DoesNotContain("key:", more);                       // no keyboard shortcuts on a phone
        Assert.DoesNotContain("newItems", more);
        Assert.Contains("t('files.fx.download')", more);
        Assert.Contains("t('files.fx.properties')", more);
        var items = script[script.IndexOf("const phoneItems = () => [", StringComparison.Ordinal)..script.IndexOf("function paintChrome()", StringComparison.Ordinal)];
        Assert.DoesNotContain("newItems()", items);
        Assert.Contains("run: () => openMenu(phoneItems(), 0, 0, null)", script);   // the line of base's "⋮" is the page options only (decisions 59 and 109); a selection has the pill's More
    }

    [Fact]
    public void A_file_that_can_be_neither_shown_nor_edited_is_downloaded_and_a_root_place_keeps_the_entry_page()
    {
        var script = Source("FilesPage.js");
        Assert.Contains("const downloads = (e, place) =>", script);
        Assert.Contains("&& !isRootPlace(place)", script);
        Assert.Contains("if (downloads(e, place)) { download(e, place); return; }", script);
    }

    [Fact]
    public void Share_is_one_entry_with_a_choice_only_where_the_device_can_send_files_and_the_status_bar_has_no_view_buttons()
    {
        var script = Source("FilesPage.js");
        Assert.DoesNotContain("label: t('files.fx.link_create')", script);
        Assert.Contains("if (!canShareFiles() || e.size > 64 * 1048576) { linkDialog(e); return; }", script);
        Assert.Contains("t('files.fx.share_file')", script);
        Assert.Contains("if (!canShareFiles()) { linkDialog(); return; }", Source("ViewPage.js"));
        Assert.DoesNotContain("bList", script);
        Assert.DoesNotContain("fx-views", script);
    }
}
