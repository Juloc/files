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
}
