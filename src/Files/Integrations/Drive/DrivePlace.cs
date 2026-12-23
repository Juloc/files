using Base.Accounts;
using Base.Web;
using Files.Explorer;

namespace Files.Drive;

/// <summary>
/// The places "Google Drive" of one person (decisions 78 and 128): one for each Google account they connected (also when its grant has ended; opening it then says <c>drive_connect</c>), never for anybody else. The connection is always one of the person
/// who asks, so nobody opens another person's Drive, whatever number they name.
/// </summary>
public sealed class DrivePlace(DriveApi api, DriveCache cache, DriveExports exports, OutsideTokens tokens, OutsideStore store)
{
    public const string Name = "Google Drive";

    /// <summary>One account: "Google Drive". Several: with the part of the address before the @, or the whole one where two would read the same.</summary>
    public static IReadOnlyList<FilePlace> Of(IReadOnlyList<OutsideAccountView> accounts)
    {
        static string Short(OutsideAccountView a) => (a.Label ?? "").Split('@')[0];
        var twice = accounts.GroupBy(Short, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. accounts.Where(a => a.Id is not null).Select(a => new FilePlace(FilePlaces.DriveOf(a.Id!.Value), accounts.Count == 1 ? Name : $"{Name} · {(twice.Contains(Short(a)) ? a.Label : Short(a))}"))];
    }

    public async Task<IReadOnlyList<FilePlace>> PlacesAsync(Guid person, CancellationToken ct) => Of(await store.ListAsync(person, DriveGoogle.Provider, ct));

    /// <summary>The address of the Google account behind a place of this person, null without one: a release of Drive holds for that account only (decision 93).</summary>
    public async Task<string?> AccountAsync(Guid person, string? placeId, CancellationToken ct) => await ViewAsync(person, placeId, ct) is { Connected: true } view ? view.Label : null;

    /// <summary>Drops the releases of a Drive that is not connected any more, or whose place stands for another account now.</summary>
    public async Task DropGoneAsync(Guid person, List<AiRelease> rows, CancellationToken ct)
    {
        if (!rows.Any(r => FilePlaces.IsDrive(r.Place))) return;
        var there = (await store.ListAsync(person, DriveGoogle.Provider, ct)).Where(a => a.Id is not null).ToDictionary(a => FilePlaces.DriveOf(a.Id!.Value), a => a.Label);
        rows.RemoveAll(r => FilePlaces.IsDrive(r.Place) && (!there.TryGetValue(r.Place, out var account) || account is null || r.Account != account));
    }

    private async Task<OutsideAccountView> ViewAsync(Guid person, string? placeId, CancellationToken ct) => FilePlaces.DriveAccount(placeId) is { } account
        ? await store.ViewAsync(person, DriveGoogle.Provider, account, ct)
        : placeId == FilePlaces.DriveId ? await store.ViewAsync(person, DriveGoogle.Provider, ct) : OutsideStore.NoView(DriveGoogle.Provider);

    public async Task<OpenedPlace> OpenAsync(Guid person, string placeId, CancellationToken ct)
    {
        var account = await ViewAsync(person, placeId, ct);
        if (!account.Connected || account.State != OutsideState.Connected || account.Id is not { } id) throw DriveSession.Ended();
        var place = (await PlacesAsync(person, ct)).FirstOrDefault(p => p.Id == FilePlaces.DriveOf(id)) ?? throw DriveSession.Ended();
        return new OpenedPlace(place, new DriveSession(api, cache, exports, tokens, person, id, account.Label!));
    }
}
