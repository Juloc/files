using Base.Accounts;
using Base.Web;
using Files.Explorer;

namespace Files.Drive;

/// <summary>
/// The place "Google Drive" of one person (decision 78): there for a person who has connected (also when the grant has ended; opening it then says <c>drive_connect</c>), never for anybody else. The connection is always the one of the person
/// who asks, so nobody opens another person's Drive.
/// </summary>
public sealed class DrivePlace(DriveApi api, DriveCache cache, DriveExports exports, OutsideTokens tokens, OutsideStore store)
{
    public static readonly FilePlace Place = new(FilePlaces.DriveId, "Google Drive");

    public async Task<bool> HasAsync(Guid person, CancellationToken ct) => (await store.ViewAsync(person, DriveGoogle.Provider, ct)).Connected;

    /// <summary>The address of the person's connected Google account, null without one: a release of Drive holds for that account only (decision 93).</summary>
    public async Task<string?> AccountAsync(Guid person, CancellationToken ct) => await store.ViewAsync(person, DriveGoogle.Provider, ct) is { Connected: true } view ? view.Label : null;

    public async Task<OpenedPlace> OpenAsync(Guid person, CancellationToken ct)
    {
        var account = await store.ViewAsync(person, DriveGoogle.Provider, ct);
        if (!account.Connected || account.State != OutsideState.Connected) throw DriveSession.Ended();
        return new OpenedPlace(Place, new DriveSession(api, cache, exports, tokens, person, account.Label!));
    }
}
