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

    /// <summary>Which account a fresh grant is for: the permission id of the person in Drive (<c>about.get</c>), the same for the same account every time. The token goes to <c>www.googleapis.com</c> only and is not kept or logged here.</summary>
    internal static async Task<OutsideIdentity?> ReadAccountAsync(OutsideAccountRequest r, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://www.googleapis.com/drive/v3/about?fields=user(permissionId)");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", r.AccessToken);
        using var response = await r.Http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) return null;
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return doc.RootElement.TryGetProperty("user", out var user) && user.TryGetProperty("permissionId", out var id) && id.GetString() is { Length: > 0 and <= 200 } label ? new OutsideIdentity(label) : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }
    }
}
