using System.Net;
using System.Text.Json;
using Files.Explorer;
using Files.Nas;
using Files.Tests.Explorer;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Nas;

/// <summary>
/// The wake of the family NAS through the whole app (decision 71), with the NAS app in memory: the status, the list of places and the question page never make a lease; the lease is made by the POST of the question only, for the person's own NAS place;
/// the status door maps the state; the renewal does nothing without a wake of Files. Everything is made up (SEC-06): example.com, 192.0.2.x.
/// </summary>
public sealed class NasWakeTests
{
    /// <summary>The machines come from the connections (as with the SFTP engine) and every one of them cannot be reached, like a NAS that sleeps.</summary>
    private sealed class MachinesFromConnections(IFileConnections connections) : IHostFiles
    {
        public async Task<IReadOnlyList<FilePlace>> PlacesAsync(Guid userId, CancellationToken ct) => [.. (await connections.ListAsync(userId, ct)).Select(m => new FilePlace(m.PlaceId, m.Name))];

        public Task<OpenedPlace> OpenAsync(Guid userId, string placeId, PlaceLogon? logon, string? acceptHostKey, CancellationToken ct) => throw new PlaceProblem("unreachable", "No answer.");
    }

    private static async Task<(ExplorerHost Host, FakeNas Nas, ConnectionMeta Box, ConnectionMeta Laptop)> StartAsync()
    {
        var nas = new FakeNas();
        var connections = new FakeFileConnections();
        var h = await ExplorerHost.StartAsync(s =>
        {
            s.AddSingleton<IFileConnections>(connections);
            s.AddSingleton<IHostFiles>(new MachinesFromConnections(connections));
            s.AddSingleton<INasDoors>(nas);
            s.AddSingleton<INasLink>(nas);
        });
        var box = connections.Add(h.AdminId, FakeNas.Address, 22, "", null, "Family NAS");
        var laptop = connections.Add(h.AdminId, "192.0.2.50", 22, "", null, "Laptop");
        return (h, nas, box, laptop);
    }

    private static JsonElement J(ExplorerHost.R r) => JsonDocument.Parse(r.Body).RootElement;

    [Fact]
    public async Task The_places_flag_the_NAS_and_neither_they_nor_the_question_nor_the_status_make_a_lease()
    {
        var (h, nas, box, laptop) = await StartAsync();
        await using var _ = h;
        for (var i = 0; i < 3; i++)
        {
            var places = J(await h.GetAsync("/api/files/places", h.Admin)).GetProperty("places").EnumerateArray().ToDictionary(p => p.GetProperty("id").GetString()!, p => p.GetProperty("nas").GetBoolean());
            Assert.True(places[box.PlaceId]);
            Assert.False(places[laptop.PlaceId]);
            Assert.False(places["mine"]);
        }
        Assert.Equal(1, nas.Calls.Count(c => c == "status"));
        // the start page's tile of a sleeping NAS (decision 84): the NAS place says it sleeps, no other place does
        var asleep = J(await h.GetAsync("/api/files/places", h.Admin)).GetProperty("places").EnumerateArray().Where(p => p.GetProperty("asleep").GetBoolean()).Select(p => p.GetProperty("id").GetString()!).ToList();
        Assert.Equal([box.PlaceId], asleep);
        var page = await h.GetAsync("/files/wake?place=" + box.PlaceId, h.Admin);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("Wake the NAS?", page.Body);
        var status = J(await h.GetAsync("/api/files/nas/status?place=" + box.PlaceId, h.Admin));
        Assert.Equal(("error", "files.nas_lease_lost"), (status.GetProperty("state").GetString(), status.GetProperty("error").GetString()));
        Assert.Equal(0, nas.LeaseCalls);
    }

    [Fact]
    public async Task Without_a_connection_to_the_NAS_app_the_places_are_as_before_and_the_page_refuses()
    {
        var (h, nas, box, _) = await StartAsync();
        await using var _ = h;
        nas.Connected = false;
        var places = J(await h.GetAsync("/api/files/places", h.Admin)).GetProperty("places").EnumerateArray();
        Assert.All(places, p => Assert.False(p.GetProperty("nas").GetBoolean()));
        var page = await h.GetAsync("/files/wake?place=" + box.PlaceId, h.Admin);
        Assert.Contains("not connected", page.Body);
        Assert.Equal(0, nas.LeaseCalls);
    }

    [Fact]
    public async Task The_lease_is_made_by_the_post_of_the_question_only_and_only_for_the_NAS_place_of_the_person()
    {
        var (h, nas, box, laptop) = await StartAsync();
        await using var _ = h;
        // a post without the own Origin and the form's header is not the press of the button
        var request = new HttpRequestMessage(HttpMethod.Post, "/files/wake?place=" + box.PlaceId) { Content = new FormUrlEncodedContent([new("place", box.PlaceId)]) };
        request.Headers.Add("Cookie", ExplorerHost.Cookie(h.Admin));
        await h.SendAsync(request);
        Assert.Equal(0, nas.LeaseCalls);
        // another machine, another folder, another person's place: no lease
        foreach (var place in new[] { laptop.PlaceId, "mine", "shared", "nothing", new string('x', 80) })
            await h.PostAsync("/files/wake?place=" + place, h.Admin, ("place", place));
        Assert.Equal(0, nas.LeaseCalls);
        // the press: one lease, 30 minutes, confirmed, the person's hub id and the reason with the place's name
        var press = await h.PostAsync("/files/wake?place=" + box.PlaceId, h.Admin, ("place", box.PlaceId));
        Assert.Equal(HttpStatusCode.OK, press.Status);
        Assert.Contains("api/files/nas/status", press.Body);
        var lease = Assert.Single(nas.Leases);
        Assert.Equal(("Ordner Family NAS öffnen", 30, true, FakeNas.PersonOf(h.AdminId)), lease);
        // the status door: waking while it starts, ready when it is up
        nas.State = NasState.Waking;
        Assert.Equal(("waking", "starting"), (J(await h.GetAsync("/api/files/nas/status?place=" + box.PlaceId, h.Admin)).GetProperty("state").GetString(), J(await h.GetAsync("/api/files/nas/status?place=" + box.PlaceId, h.Admin)).GetProperty("step").GetString()));
        nas.State = NasState.Awake;
        Assert.Equal("ready", J(await h.GetAsync("/api/files/nas/status?place=" + box.PlaceId, h.Admin)).GetProperty("state").GetString());
        Assert.Equal(1, nas.LeaseCalls);
    }

    [Fact]
    public async Task A_refusal_of_the_NAS_app_comes_back_as_its_text_and_the_other_person_has_no_wake_to_renew()
    {
        var (h, nas, box, _) = await StartAsync();
        await using var _ = h;
        nas.Refuse = NasCodes.QuietHours;
        var press = await h.PostAsync("/files/wake?place=" + box.PlaceId, h.Admin, ("place", box.PlaceId));
        Assert.Contains("quiet hours", press.Body);
        Assert.DoesNotContain("api/files/nas/status", press.Body);
        nas.Refuse = null;
        // the renewal does nothing for a person without a wake of Files, and after a wake it renews that lease; the other person never renews it
        Assert.False(J(await h.PostJsonAsync("/api/files/nas/renew", new { }, h.Admin)).GetProperty("renewed").GetBoolean());
        Assert.DoesNotContain(nas.Calls, c => c.StartsWith("renew"));
        await h.PostAsync("/files/wake?place=" + box.PlaceId, h.Admin, ("place", box.PlaceId));
        Assert.True(J(await h.PostJsonAsync("/api/files/nas/renew", new { }, h.Admin)).GetProperty("renewed").GetBoolean());
        Assert.Contains("renew lease-1", nas.Calls);
        Assert.False(J(await h.PostJsonAsync("/api/files/nas/renew", new { }, h.Member)).GetProperty("renewed").GetBoolean());
        Assert.Equal(1, nas.Calls.Count(c => c.StartsWith("renew")));
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.AnonymousGetAsync("/api/files/nas/status?place=" + box.PlaceId)).Status);
    }
}
