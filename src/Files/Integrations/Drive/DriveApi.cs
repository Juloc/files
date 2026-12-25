using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Files.Explorer;

namespace Files.Drive;

/// <summary>One entry as Drive answers it. <see cref="Size"/> is -1 when Drive gives none (a Google document has no bytes of its own). <see cref="Trashed"/> and <see cref="Parents"/> only come with <see cref="DriveApi.GetAsync"/>.</summary>
public sealed record DriveItem(string Id, string Name, string Type, long Size, DateTimeOffset Modified, bool Trashed = false, IReadOnlyList<string>? Parents = null);

/// <summary>Drive did not take the access token (401): the caller asks for a fresh one once.</summary>
public sealed class DriveRejected() : Exception("Drive did not take the token.");

/// <summary>
/// The server side of Google Drive (decision 78, scope <c>drive.readonly</c> only), taken over from the base's earlier client: a folder's children, the facts of one entry, the bytes of a file and the export of a Google document as PDF, with
/// the person's access token. The token goes to <c>www.googleapis.com</c> only and into no message or log line; no redirect is followed; every id that goes into an address or a query is checked first. Failures are the explorer's own
/// (<see cref="RemoteFileException"/>, <see cref="FileRuleException"/>), a refused token is <see cref="DriveRejected"/>. Nothing Drive answers is kept here.
/// </summary>
public sealed partial class DriveApi : IDisposable
{
    public const string Api = "https://www.googleapis.com/drive/v3/files";
    public const string FolderType = "application/vnd.google-apps.folder";

    /// <summary>Google's own limit of an export is 10 MB.</summary>
    public const int MaxExportBytes = 10 * 1024 * 1024;

    public const int PageSize = 1000;
    private const int MaxAnswerBytes = 4 * 1024 * 1024, MaxErrorBytes = 16 * 1024;

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{1,128}\z", RegexOptions.None, matchTimeoutMilliseconds: 200)]
    private static partial Regex IdShape();

    private readonly HttpClient _http;

    /// <summary>The network, without a redirect followed. The host puts base's handler before it that notices a Google API that is off (base decision 1058).</summary>
    public static HttpMessageHandler Network() => new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) };

    /// <summary>With the network, or another handler in its place (a test).</summary>
    public DriveApi(HttpMessageHandler handler) => _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>How long Drive may take to answer (for a download: to start answering).</summary>
    public TimeSpan HeadLimit { get; set; } = TimeSpan.FromSeconds(30);

    public void Dispose() => _http.Dispose();

    /// <summary>Whether a value may be a folder or file id of Drive (the person's top is <c>root</c>).</summary>
    public static bool IdOk(string? id) => id is not null && IdShape().IsMatch(id);

    private static bool CursorOk(string cursor) => cursor is { Length: > 0 and <= 2000 } && cursor.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '=' or '.' or '~' or '+' or '/');

    /// <summary>One page of the children of a folder (or of "Shared with me", <see cref="DriveShared.Id"/>), without trashed entries and shortcuts, and the cursor of the next page (null at the end).</summary>
    public Task<(IReadOnlyList<DriveItem> Items, string? Next)> ListAsync(string token, string folder, string? cursor, CancellationToken ct)
    {
        if (folder != DriveShared.Id) Check(folder);
        var of = folder == DriveShared.Id ? "sharedWithMe = true" : $"'{folder}' in parents";
        var query = $"{of} and trashed = false and mimeType != 'application/vnd.google-apps.shortcut'";
        var url = Api + "?pageSize=" + PageSize + "&q=" + Uri.EscapeDataString(query) + "&fields=" + Uri.EscapeDataString("nextPageToken,files(id,name,mimeType,size,modifiedTime)")
            + (cursor is null ? "" : "&pageToken=" + Uri.EscapeDataString(cursor));
        return SendAsync<(IReadOnlyList<DriveItem>, string?)>(url, token, async (response, limit) =>
        {
            using var doc = await ReadJsonAsync(response, limit);
            var items = new List<DriveItem>();
            if (doc.RootElement.TryGetProperty("files", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var e in list.EnumerateArray())
                    if (Item(e) is { } item) items.Add(item);
            var next = Text(doc.RootElement, "nextPageToken") is { } t && CursorOk(t) ? t : null;
            return (items, next);
        }, ct);
    }

    /// <summary>The facts of one entry, read now; <see cref="RemoteFileError.NotFound"/> when it is not there.</summary>
    public Task<DriveItem> GetAsync(string token, string id, CancellationToken ct)
    {
        Check(id);
        return SendAsync(Api + "/" + id + "?fields=" + Uri.EscapeDataString("id,name,mimeType,size,modifiedTime,trashed,parents"), token, async (response, limit) =>
        {
            using var doc = await ReadJsonAsync(response, limit);
            return Item(doc.RootElement) ?? throw Failed();
        }, ct);
    }

    /// <summary>
    /// The bytes of a file as they arrive (with <paramref name="part"/>: asked for that range only; the answer says whether it gave it, 206); the answer is closed with the stream's owner. <c>Length</c> is what Drive announced, null when it did not.
    /// </summary>
    public async Task<(HttpResponseMessage Response, Stream Stream, long? Length)> DownloadAsync(string token, string id, CancellationToken ct, RangeHeaderValue? part = null)
    {
        Check(id);
        HttpResponseMessage? response = null;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(HeadLimit);
            using var request = Get(Api + "/" + id + "?alt=media", token);
            request.Headers.Range = part;
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!response.IsSuccessStatusCode) throw await RefusedAsync(response, limit.Token);
            var stream = await response.Content.ReadAsStreamAsync(ct);
            var answer = response;
            response = null;
            return (answer, stream, answer.Content.Headers.ContentLength);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException && !ct.IsCancellationRequested) { throw Lost(); }
        finally { response?.Dispose(); }
    }

    /// <summary>A Google document, sheet or slide as PDF, whole in memory (at most <see cref="MaxExportBytes"/>, else <c>too_large</c>), so its length is known before a byte is given on.</summary>
    public Task<MemoryStream> ExportPdfAsync(string token, string id, CancellationToken ct)
    {
        Check(id);
        return SendAsync(Api + "/" + id + "/export?mimeType=" + Uri.EscapeDataString("application/pdf"), token, async (response, limit) =>
        {
            if (response.Content.Headers.ContentLength > MaxExportBytes) throw TooLarge();
            await using var body = await response.Content.ReadAsStreamAsync(limit);
            var all = new MemoryStream();
            var buffer = new byte[81920];
            int n;
            while ((n = await body.ReadAsync(buffer, limit)) > 0)
            {
                if (all.Length + n > MaxExportBytes) throw TooLarge();
                all.Write(buffer, 0, n);
            }
            all.Position = 0;
            return all;
        }, ct, TimeSpan.FromSeconds(60));
    }

    private static void Check(string id) { if (!IdOk(id)) throw new RemoteFileException(RemoteFileError.NotFound, "No such entry."); }

    private static HttpRequestMessage Get(string url, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private async Task<T> SendAsync<T>(string url, string token, Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken ct, TimeSpan? time = null)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(time ?? HeadLimit);
            using var request = Get(url, token);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!response.IsSuccessStatusCode) throw await RefusedAsync(response, limit.Token);
            return await read(response, limit.Token);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException && !ct.IsCancellationRequested) { throw Lost(); }
    }

    private static RemoteFileException Lost() => new(RemoteFileError.Closed, "Google Drive did not answer.");

    private static RemoteFileException Failed() => new(RemoteFileError.Failed, "Google Drive answered with a failure.");

    private static FileRuleException TooLarge() => new("too_large", "The file is too large.");

    /// <summary>A refusal by its status; a 403 is a file the person may not read, the limits of the API or an export over Google's limit (only the fixed reason word is looked at, nothing of the body goes on).</summary>
    private static async Task<Exception> RefusedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        switch (response.StatusCode)
        {
            case HttpStatusCode.Unauthorized: return new DriveRejected();
            case HttpStatusCode.NotFound: return new RemoteFileException(RemoteFileError.NotFound, "No such entry.");
            case HttpStatusCode.RequestEntityTooLarge: return TooLarge();
            case HttpStatusCode.Forbidden:
                var head = new byte[MaxErrorBytes];
                await using (var body = await response.Content.ReadAsStreamAsync(ct))
                {
                    var n = await body.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
                    var text = System.Text.Encoding.UTF8.GetString(head, 0, n);
                    if (text.Contains("exportSizeLimitExceeded", StringComparison.Ordinal)) return TooLarge();
                    if (text.Contains("ateLimitExceeded", StringComparison.Ordinal)) return Failed();
                }
                return new RemoteFileException(RemoteFileError.Denied, "Not allowed.");
            default: return Failed();
        }
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength > MaxAnswerBytes) throw Failed();
        await using var s = await response.Content.ReadAsStreamAsync(ct);
        using var all = new MemoryStream();
        var buffer = new byte[81920];
        int n;
        while ((n = await s.ReadAsync(buffer, ct)) > 0) { all.Write(buffer, 0, n); if (all.Length > MaxAnswerBytes) throw Failed(); }
        try
        {
            var doc = JsonDocument.Parse(all.ToArray());
            if (doc.RootElement.ValueKind == JsonValueKind.Object) return doc;
            doc.Dispose();
            throw Failed();
        }
        catch (JsonException) { throw Failed(); }
    }

    private static string? Text(JsonElement o, string name) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>An entry of an answer, or null for one that has no usable id, name or type.</summary>
    private static DriveItem? Item(JsonElement o)
    {
        if (Text(o, "id") is not { } id || !IdOk(id) || Text(o, "name") is not { } name || Text(o, "mimeType") is not { Length: <= 200 } type) return null;
        var size = Text(o, "size") is { } s && long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;
        var modified = Text(o, "modifiedTime") is { Length: <= 40 } m && DateTimeOffset.TryParse(m, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at) ? at : DateTimeOffset.UnixEpoch;
        var trashed = o.TryGetProperty("trashed", out var t) && t.ValueKind == JsonValueKind.True;
        var parents = o.TryGetProperty("parents", out var p) && p.ValueKind == JsonValueKind.Array
            ? p.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : null;
        return new DriveItem(id, name, type, size, modified, trashed, parents);
    }
}
