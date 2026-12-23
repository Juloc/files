using System.Net;
using System.Text.Json;

namespace Files.Tests.Explorer;

/// <summary>The door of one machine's used and free space (decision 69): the answer of the place or the JSON null, never an error and never a question, kept 60 seconds per person and place. Made-up numbers (SEC-06).</summary>
public sealed class UsageDoorTests
{
    private static JsonElement J(ExplorerHost.R r) => JsonDocument.Parse(r.Body).RootElement;

    [Fact]
    public async Task A_place_answers_with_its_numbers_and_every_other_case_with_null()
    {
        await using var h = await ExplorerHost.StartAsync();
        var drive = J(await h.GetAsync("/api/files/usage?place=host1", h.Admin));
        Assert.Equal(("host1", 600_000_000_000, 8_000_000_000_000, "2 drives, made up"), (drive.GetProperty("place").GetString(), drive.GetProperty("freeBytes").GetInt64(), drive.GetProperty("totalBytes").GetInt64(), drive.GetProperty("line").GetString()));
        foreach (var place in new[] { "host2", "nothing-like-it", "mine", "shared", "", new string('x', 70) })
        {
            var r = await h.GetAsync("/api/files/usage?place=" + place, h.Admin);
            Assert.Equal(HttpStatusCode.OK, r.Status);
            Assert.Equal(JsonValueKind.Null, J(r).ValueKind);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.AnonymousGetAsync("/api/files/usage?place=host1")).Status);
    }

    [Fact]
    public async Task A_place_that_fails_in_any_way_is_null_and_not_an_error()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.Hosts.UsageFault = new InvalidOperationException("made-up failure with /secret/path");
        var r = await h.GetAsync("/api/files/usage?place=host1", h.Admin);
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.Equal(JsonValueKind.Null, J(r).ValueKind);
        Assert.DoesNotContain("secret", r.Body);
    }

    [Fact]
    public async Task A_logon_makes_the_kept_answer_of_that_place_old_so_the_start_page_does_not_ask_to_log_on_again()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.Hosts.UsageFault = new InvalidOperationException("not logged on yet");
        Assert.Equal(JsonValueKind.Null, J(await h.GetAsync("/api/files/usage?place=host1", h.Admin)).ValueKind);
        h.Hosts.UsageFault = null;
        await h.PostJsonAsync("/api/files/list", new { place = "host1", path = "/home/pia" }, h.Admin);          // opening alone is no logon
        Assert.Equal(JsonValueKind.Null, J(await h.GetAsync("/api/files/usage?place=host1", h.Admin)).ValueKind);
        Assert.Equal(HttpStatusCode.OK, (await h.PostJsonAsync("/api/files/list", new { place = "host1", path = "/home/pia", login = "pia", password = "made-up", remember = true }, h.Admin)).Status);
        Assert.Equal("host1", J(await h.GetAsync("/api/files/usage?place=host1", h.Admin)).GetProperty("place").GetString());
    }

    [Fact]
    public async Task The_answer_is_kept_for_a_minute_per_person_and_place_and_the_start_list_is_unchanged()
    {
        await using var h = await ExplorerHost.StartAsync();
        for (var i = 0; i < 3; i++) await h.GetAsync("/api/files/usage?place=host1", h.Admin);
        Assert.Equal(1, h.Hosts.UsageCalls);
        await h.GetAsync("/api/files/usage?place=host1", h.Member);                 // another person: asked again, never from the cache of the first
        Assert.Equal(2, h.Hosts.UsageCalls);
        await h.GetAsync("/api/files/usage?place=host2", h.Admin);                  // another place
        Assert.Equal(3, h.Hosts.UsageCalls);
        // a failure is kept as well: a slow broken place is not asked again at once
        h.Hosts.UsageFault = new InvalidOperationException("x");
        await h.GetAsync("/api/files/usage?place=rootbox", h.Admin);
        await h.GetAsync("/api/files/usage?place=rootbox", h.Admin);
        Assert.Equal(4, h.Hosts.UsageCalls);
        // the start door lists the own places only; the script asks each machine by the usage door (A4-1)
        h.Hosts.UsageFault = null;
        var start = J(await h.GetAsync("/api/files/start", h.Admin)).GetProperty("drives").EnumerateArray().Select(d => d.GetProperty("place").GetString()).ToList();
        Assert.Contains("mine", start);
        Assert.Equal(["mine", "shared"], start);
    }
}
