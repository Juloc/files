using Files.Explorer;

namespace Files.Tests.Explorer;

/// <summary>The guard of the releases by itself (<see cref="ReleasedSession"/>), over made-up places (SEC-06).</summary>
public sealed class AiGuardTests
{
    private static ReleaseSet Released(string place, params string[] folders) => new(folders.Select(f => new AiRelease(place, f)).ToList());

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
}
