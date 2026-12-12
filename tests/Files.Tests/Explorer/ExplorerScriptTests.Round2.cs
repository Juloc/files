using System.Text.RegularExpressions;

namespace Files.Tests.Explorer;

/// <summary>The second round of the user test (decision 50 on): the logic of the explorer's script that must not drift, read from the source like the tests before it (the script owns no framework to run it in).</summary>
public sealed partial class ExplorerScriptTests
{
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
        Assert.Contains("[['trash', BIN, 'nav_trash'", script);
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
        Assert.Contains("[['trash', BIN, 'nav_trash'], ['globe', LINKS, 'nav_links']]", script);
        Assert.Contains("api('/api/files/links')", script);
        Assert.Contains("api(`/api/files/links/${encodeURIComponent(l.id)}`, undefined, 'DELETE')", script);
        // a change that waits for the proof keeps its method, so a DELETE is not replayed as a GET
        Assert.Contains("stepUp(path, body, init.method === 'DELETE' ? 'DELETE' : undefined)", script);
        Assert.Contains("api(pending.path, pending.body, pending.method)", script);
        // the address is never in the list: Copy only where this tab remembers the one it made
        Assert.Contains("sessionStorage.getItem('files.linkurls')", script);
        Assert.Contains("t('files.fx.link_active_one')", script);
    }

    [Fact]
    public void The_paste_bar_stays_across_folder_changes_until_pasted_or_cancelled_and_the_plus_gives_way()
    {
        var script = Source("FilesPage.js");
        // opening another folder (go) never touches the clipboard
        var go = script[script.IndexOf("async function go(", StringComparison.Ordinal)..script.IndexOf("function setAddress(", StringComparison.Ordinal)];
        Assert.DoesNotContain("clip", go);
        // it ends in exactly two places: the cut that was pasted, and the cross
        Assert.Equal(2, Regex.Matches(script, @"S\.clip = null").Count);
        Assert.Contains("if (clip.mode === 'cut' && S.clip === clip) S.clip = null;", script);
        Assert.Contains("const clipCancel = () => { S.clip = null;", script);
        // the + hides while the bar shows; the bar's button pastes into the open folder and waits where nothing can be pasted
        Assert.Contains("fab.hidden = !canWrite() || !!S.clip;", script);
        Assert.Contains("disabled: !canWrite(), onclick: () => paste(S.path)", script);
        Assert.Contains("paintClip();\n    paintDetails();", script);
    }
}
