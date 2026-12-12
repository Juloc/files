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
}
