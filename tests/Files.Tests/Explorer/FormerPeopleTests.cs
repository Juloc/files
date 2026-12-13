using System.Net;
using System.Text.Json;

namespace Files.Tests.Explorer;

/// <summary>The folders of persons who no longer exist (decision 66): listed only when no person of the base has the id, kept into Shared or deleted for good by the administrator alone. Everything is made up (SEC-06).</summary>
public sealed class FormerPeopleTests
{
    private const string List = "/api/files/people/former", Keep = List + "/keep", Delete = List + "/delete";

    private static JsonElement J(ExplorerHost.R r) => JsonDocument.Parse(r.Body).RootElement;

    private static Guid Former(ExplorerHost h, string file = "note.txt", string content = "made up")
    {
        var id = Guid.NewGuid();
        h.MineFile(id, "docs/" + file, content);
        return id;
    }

    [Fact]
    public async Task The_list_has_only_folders_of_missing_persons_with_size_and_count_and_never_a_living_person()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "mine.txt", "alive");
        h.MineFile(h.MemberId, "mine.txt", "alive too");
        var gone = Former(h, "a.txt", "12345");
        h.MineFile(gone, "b.txt", "123");
        Directory.CreateDirectory(Path.Combine(h.Root, "data", "people", "not-a-guid"));
        var r = await h.GetAsync(List);
        Assert.Equal(HttpStatusCode.OK, r.Status);
        var people = J(r).GetProperty("people").EnumerateArray().ToArray();
        var one = Assert.Single(people);
        Assert.Equal(gone, one.GetProperty("id").GetGuid());
        Assert.Equal(8, one.GetProperty("bytes").GetInt64());
        Assert.Equal(2, one.GetProperty("files").GetInt32());
    }

    [Fact]
    public async Task Keep_moves_the_folder_into_shared_under_former_people_and_writes_the_history()
    {
        await using var h = await ExplorerHost.StartAsync();
        var gone = Former(h);
        var r = await h.PostJsonAsync(Keep, new { id = gone.ToString() });
        Assert.Equal(HttpStatusCode.OK, r.Status);
        var path = J(r).GetProperty("path").GetString()!;
        Assert.Equal("/Frühere Personen/" + gone.ToString("N")[..8], path);
        Assert.Equal("made up", File.ReadAllText(Path.Combine(h.Shared, path.TrimStart('/'), "docs", "note.txt")));
        Assert.False(Directory.Exists(h.Mine(gone)));
        Assert.Empty(J(await h.GetAsync(List)).GetProperty("people").EnumerateArray());
        Assert.Equal(1, await h.CountAsync("select count(*) from files_audit where action = 'former_keep' and result = 'ok'"));
        Assert.Equal(1, await h.CountAsync("select count(*) from files_audit where action = 'former_keep' and result = 'started'"));
    }

    [Fact]
    public async Task Delete_removes_the_folder_for_good_after_a_proof_and_asks_for_it_first()
    {
        await using var h = await ExplorerHost.StartAsync();
        var gone = Former(h);
        var without = await h.PostJsonAsync(Delete, new { id = gone.ToString("N") });
        Assert.NotEqual(HttpStatusCode.OK, without.Status);
        Assert.True(Directory.Exists(h.Mine(gone)));
        await h.ProofAsync(h.AdminId);
        var r = await h.PostJsonAsync(Delete, new { id = gone.ToString("N") });
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.False(Directory.Exists(h.Mine(gone)));
        Assert.Equal(1, await h.CountAsync("select count(*) from files_audit where action = 'former_delete' and result = 'ok'"));
    }

    [Fact]
    public async Task Keep_and_delete_refuse_a_living_person_a_missing_folder_and_anything_that_is_not_a_guid()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.MemberId, "mine.txt", "alive");
        await h.ProofAsync(h.AdminId);
        foreach (var url in new[] { Keep, Delete })
        {
            var alive = await h.PostJsonAsync(url, new { id = h.MemberId.ToString() });
            Assert.Equal(HttpStatusCode.Conflict, alive.Status);
            Assert.Contains("person_alive", alive.Body);
            Assert.Equal(HttpStatusCode.NotFound, (await h.PostJsonAsync(url, new { id = Guid.NewGuid().ToString() })).Status);
            foreach (var bad in new[] { "../shared", "..", "", "people/x", h.MemberId.ToString("N") + "/x", "shared" })
                Assert.Equal(HttpStatusCode.BadRequest, (await h.PostJsonAsync(url, new { id = bad })).Status);
        }
        Assert.True(File.Exists(Path.Combine(h.Mine(h.MemberId), "mine.txt")));
        Assert.True(Directory.Exists(h.Shared));
    }

    [Fact]
    public async Task Only_the_administrator_may_list_keep_or_delete()
    {
        await using var h = await ExplorerHost.StartAsync();
        var gone = Former(h);
        await h.ProofAsync(h.MemberId);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.GetAsync(List, h.Member)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.PostJsonAsync(Keep, new { id = gone.ToString() }, h.Member)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.PostJsonAsync(Delete, new { id = gone.ToString() }, h.Member)).Status);
        Assert.True(Directory.Exists(h.Mine(gone)));
    }

    [Fact]
    public async Task A_link_inside_a_folder_is_not_followed_by_the_delete_and_not_counted_in_the_list()
    {
        await using var h = await ExplorerHost.StartAsync();
        var outside = Path.Combine(h.Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "must stay");
        var gone = Former(h);
        Directory.CreateSymbolicLink(Path.Combine(h.Mine(gone), "link"), outside);
        Assert.Equal(7, J(await h.GetAsync(List)).GetProperty("people")[0].GetProperty("bytes").GetInt64());
        await h.ProofAsync(h.AdminId);
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync(Delete, new { id = gone.ToString() })).Status);
        Assert.True(File.Exists(Path.Combine(outside, "keep.txt")));
    }
}
