using System.Net.Http.Headers;
using System.Text.Json;
using Base.Web;

namespace Files.Drive;

/// <summary>
/// Google Drive as Files connects to it (decision 78): base's outside provider <c>google</c> exactly as it is (the client of the installation or of JulOS, the return address and the tokens are base's), with the one scope
/// <c>drive.readonly</c>. Only Files connects; every other app gets a Drive file through the tickets of the pick page. The person lands on <see cref="ConnectRoute"/>.
/// </summary>
public static class DriveGoogle
{
    public const string Provider = OutsideProviders.GoogleName;

    public const string Scope = "https://www.googleapis.com/auth/drive.readonly";

    public const string ConnectRoute = "/drive/connect";

    public static OutsideProvider Outside() => OutsideProviders.Google([Scope], ConnectRoute, ReadAccountAsync, guideApis: ["drive.googleapis.com"]);

    /// <summary>
    /// Which account a fresh grant is for (<c>about.get</c>): the address of the Google account, so <c>/drive/connect</c> can say which one is connected (else the person's permission id in Drive); the same for the same account every time. It is shown to that person
    /// only, never in a log or an address. The token goes to <c>www.googleapis.com</c> only and is not kept or logged here.
    /// </summary>
    internal static async Task<OutsideIdentity?> ReadAccountAsync(OutsideAccountRequest r, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://www.googleapis.com/drive/v3/about?fields=user(emailAddress,permissionId)");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", r.AccessToken);
        using var response = await r.Http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) return null;
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (!doc.RootElement.TryGetProperty("user", out var user)) return null;
            foreach (var field in new[] { "emailAddress", "permissionId" })
                if (user.TryGetProperty(field, out var value) && value.GetString() is { Length: > 0 and <= 200 } label) return new OutsideIdentity(label);
            return null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }
    }
}
