using Files.Explorer;

namespace Files.Tests.Explorer;

/// <summary>The guard of the releases by itself (<see cref="ReleasedSession"/>), over made-up places (SEC-06).</summary>
public sealed class AiGuardTests
{
    /// <summary>Releases "without asking", so that the guard on the way is what these tests see.</summary>
    private static ReleaseSet Released(string place, params string[] folders) => new(folders.Select(f => new AiRelease(place, f, NoAsk: true)).ToList());

    private static async Task RefusedAsync(Func<Task> step) => Assert.Equal("not_released", (await Assert.ThrowsAsync<PlaceProblem>(step)).Code);

    [Fact]
    public async Task A_machine_path_with_a_part_that_cannot_be_seen_is_not_followed()
    {
        var machine = new ListedSession { Limit = 3 }.Folder("/closed").File("/closed/key.txt").Folder("/rel").Link("/rel/door", "/closed").File("/rel/note.txt").Folder("/rel/dark").Link("/rel/zz", "/closed")
            .Link("/rel/dark/door", "/closed").File("/rel/dark/plain.txt").Link("/shortcut", "/closed");
        machine.Unlistable.Add("/rel/dark");
        var guard = new ReleasedSession(machine, "host1", Released("host1", "/rel", "/shortcut", "/REL"));

        // another writing of the link's name, a link behind the listing's limit, a link in a folder that cannot be listed
        foreach (var path in new[] { "/rel/DOOR/key.txt", "/rel/zz/key.txt", "/rel/dark/door/key.txt", "/rel/DOOR" })
        {
            await RefusedAsync(() => guard.OpenReadAsync(path, default));
            if (path != "/rel/DOOR") await RefusedAsync(() => guard.CreateAsync(RemotePath.Parent(path) + "/new.txt", default));
        }
        // the released folder itself is looked at the same way: a link, and a writing that the listing does not know
        await RefusedAsync(() => guard.OpenReadAsync("/shortcut/key.txt", default));
        await RefusedAsync(() => guard.ListAsync("/shortcut", 10, default));
        await RefusedAsync(() => guard.OpenReadAsync("/REL/note.txt", default));
        Assert.Empty(machine.Touched);

        // what is plainly there, and a new name, work as before
        await (await guard.OpenReadAsync("/rel/note.txt", default)).DisposeAsync();
        await (await guard.OpenReadAsync("/rel/dark/plain.txt", default)).DisposeAsync();
        await (await guard.CreateAsync("/rel/new.txt", default)).DisposeAsync();
        await (await guard.CreateAsync("/rel/dark/new.txt", default)).DisposeAsync();
        Assert.Equal(["/rel/note.txt", "/rel/dark/plain.txt", "/rel/new.txt", "/rel/dark/new.txt"], machine.Touched);
    }

    [Fact]
    public async Task The_AI_is_not_told_when_something_was_made_nor_by_whom()
    {
        var root = Directory.CreateTempSubdirectory("files-explorertest-who-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Fotos"));
            Directory.CreateDirectory(Path.Combine(root, "Privat"));
            await using var files = new LocalFiles(new FileBrowser(root), placeId: "mine", person: Guid.NewGuid());
            await using (var w = await files.CreateAsync("/Fotos/.files-0123456789ab.part", default)) await w.WriteAsync("x"u8.ToArray());
            await files.RenameAsync("/Fotos/.files-0123456789ab.part", "/Fotos/a.txt", false, false, default);
            Directory.CreateSymbolicLink(Path.Combine(root, "Fotos", "door"), Path.Combine(root, "Privat"));
            Assert.NotNull((await files.StatAsync("/Fotos/a.txt", false, default))!.Made);          // the person sees it
            var ai = new ReleasedLocalSession(files, "mine", Released("mine", "/Fotos"));
            var seen = (await ai.ListAsync("/Fotos", 10, default)).Entries.Append((await ai.StatAsync("/Fotos/a.txt", false, default))!).Append((await ai.StatAsync("/Fotos/door", false, default))!).ToList();
            Assert.Equal(4, seen.Count);
            Assert.All(seen, e => { Assert.Null(e.Made); Assert.Null(e.MadeBy); Assert.Null(e.ChangedBy); });
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task In_an_own_place_a_folder_swapped_for_a_link_after_the_check_leads_nowhere()
    {
        var root = Path.Combine(Path.GetTempPath(), "files-explorertest-guard-" + Guid.NewGuid().ToString("N"));
        try
        {
            string At(string relative) => Path.Combine(root, relative);
            void Write(string relative, string text) { Directory.CreateDirectory(Path.GetDirectoryName(At(relative))!); File.WriteAllText(At(relative), text); }
            Write("Trip/a.txt", "the person's own");
            Directory.CreateDirectory(At("Trip/empty"));
            var released = Released("mine", "/Fotos");

            // each step finds /Fotos/box a plain folder when it is checked, and a link to /Trip when it acts
            async Task SwappedAsync(string step, Func<ReleasedLocalSession, Task> act)
            {
                if (Directory.Exists(At("Fotos"))) Directory.Delete(At("Fotos"), recursive: true);
                Write("Fotos/box/a.txt", "released");
                Write("Fotos/other.txt", "released too");
                Directory.CreateDirectory(At("Fotos/box/empty"));
                var session = new ReleasedLocalSession(new SwappedPlace(new LocalFiles(new FileBrowser(root), placeId: "mine"), () =>
                {
                    if (new FileInfo(At("Fotos/box")).LinkTarget is not null) return;
                    Directory.Delete(At("Fotos/box"), recursive: true);
                    Directory.CreateSymbolicLink(At("Fotos/box"), At("Trip"));
                }), "mine", released);
                var refused = await Assert.ThrowsAsync<PlaceProblem>(() => act(session));
                Assert.True(refused.Code == "not_released", step + " " + refused.Code);
                Assert.Equal("the person's own", File.ReadAllText(At("Trip/a.txt")));
                Assert.Equal(["a.txt", "empty"], Directory.EnumerateFileSystemEntries(At("Trip")).Select(Path.GetFileName).Order().ToArray());
            }

            await SwappedAsync("read", async s => await (await s.OpenReadAsync("/Fotos/box/a.txt", default)).DisposeAsync());
            await SwappedAsync("list", s => s.ListAsync("/Fotos/box", 100, default));
            await SwappedAsync("create", async s => await (await s.CreateAsync("/Fotos/box/new.txt", default)).DisposeAsync());
            await SwappedAsync("make folder", s => s.CreateDirectoryAsync("/Fotos/box/new", default));
            await SwappedAsync("rename from", s => s.RenameAsync("/Fotos/box/a.txt", "/Fotos/a.txt", false, false, default));
            await SwappedAsync("rename to", s => s.RenameAsync("/Fotos/other.txt", "/Fotos/box/other.txt", false, false, default));
            await SwappedAsync("delete file", s => s.DeleteFileAsync("/Fotos/box/a.txt", false, default));
            await SwappedAsync("delete folder", s => s.DeleteDirectoryAsync("/Fotos/box/empty", default));
            await SwappedAsync("to the bin", s => s.MoveToTrashAsync("/Fotos/box/a.txt", At("binned"), default));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
/// <summary>An own place where something is swapped on disk after the guard looked and before the step acts (SEC-06).</summary>
internal sealed class SwappedPlace(ILocalFiles inner, Action swap) : ILocalFiles
{
    public string HomeDirectory => inner.HomeDirectory;
    public ValueTask DisposeAsync() => inner.DisposeAsync();
    public ILocalFiles Guarded(Func<string, bool> allowed) => new SwappedPlace(inner.Guarded(allowed), swap);
    public Task EnsureRoomAsync(long bytes, CancellationToken ct) => inner.EnsureRoomAsync(bytes, ct);
    public string? RealPathOf(string path) => inner.RealPathOf(path);
    public string? IdentityOf(string path, bool follow) => inner.IdentityOf(path, follow);
    public IReadOnlyList<string> TreeOf(string path, int maxItems, int maxDepth, CancellationToken ct) => inner.TreeOf(path, maxItems, maxDepth, ct);
    public FileSearchResult? Search(string directory, string? query, CancellationToken ct) => inner.Search(directory, query, ct);
    public Task<RemoteListing> ListAsync(string directory, int limit, CancellationToken ct) { swap(); return inner.ListAsync(directory, limit, ct); }
    public Task<RemoteEntry?> StatAsync(string path, bool follow, CancellationToken ct) => inner.StatAsync(path, follow, ct);
    public Task<Stream> OpenReadAsync(string path, CancellationToken ct) { swap(); return inner.OpenReadAsync(path, ct); }
    public Task<Stream> CreateAsync(string path, CancellationToken ct) { swap(); return inner.CreateAsync(path, ct); }
    public Task RenameAsync(string from, string to, bool overwrite, bool fromIsLink, CancellationToken ct) { swap(); return inner.RenameAsync(from, to, overwrite, fromIsLink, ct); }
    public Task DeleteFileAsync(string path, bool isLink, CancellationToken ct) { swap(); return inner.DeleteFileAsync(path, isLink, ct); }
    public Task DeleteDirectoryAsync(string path, CancellationToken ct) { swap(); return inner.DeleteDirectoryAsync(path, ct); }
    public Task CreateDirectoryAsync(string path, CancellationToken ct) { swap(); return inner.CreateDirectoryAsync(path, ct); }
    public Task MoveToTrashAsync(string path, string destination, CancellationToken ct) { swap(); return inner.MoveToTrashAsync(path, destination, ct); }
    public Task MoveFromTrashAsync(string source, string path, CancellationToken ct) { swap(); return inner.MoveFromTrashAsync(source, path, ct); }
}
