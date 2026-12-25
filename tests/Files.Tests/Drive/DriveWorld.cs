using Files.Explorer;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Web;
using Files.Drive;
using Files.Tests.Explorer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Files.Tests.Drive;

/// <summary>
/// A made-up Google Drive behind a fake HTTP handler (no network): accounts with their own tree, asked with their own access token; an unknown or ended token is a 401. It answers the four calls Files makes (the children of a folder in pages,
/// the facts of one entry, the bytes, the PDF export) and remembers every request, so a test can say what was asked, of whom and with which token.
/// </summary>
internal sealed partial class FakeDrive : HttpMessageHandler
{
    public const string Folder = "application/vnd.google-apps.folder", Document = "application/vnd.google-apps.document", Sheet = "application/vnd.google-apps.spreadsheet";

    internal sealed class Item
    {
        public required string Id;
        public required string Name;
        public required string Type;
        public string Parent = "root";
        public byte[] Content = [];
        public string Modified = "2026-12-20T10:00:00.000Z";
        public bool Trashed;
        /// <summary>Somebody else shares it with this account (it stands in no folder of its own).</summary>
        public bool Shared;
    }

    private readonly Dictionary<string, List<Item>> _accounts = [];
    public readonly Dictionary<string, string> Tokens = [];                  // access token -> account
    public readonly List<(string Method, Uri Url, string? Auth)> Seen = [];
    public int PageSize { get; set; } = 1000;
    /// <summary>The ranges asked for with the bytes; with <see cref="IgnoreRange"/> the whole file is sent anyway (200).</summary>
    public readonly List<string> Ranges = [];
    public bool IgnoreRange { get; set; }
    /// <summary>How long an export takes (the caller's own limit ends the wait).</summary>
    public TimeSpan ExportDelay { get; set; }
    public Func<HttpRequestMessage, HttpResponseMessage?>? Override { get; set; }

    public Item Add(string account, string id, string name, string type, string content = "", string parent = "root")
    {
        if (!_accounts.TryGetValue(account, out var list)) _accounts[account] = list = [];
        var item = new Item { Id = id, Name = name, Type = type, Parent = parent, Content = Encoding.UTF8.GetBytes(content) };
        list.Add(item);
        return item;
    }

    [GeneratedRegex("^'([^']+)' in parents and trashed = false and mimeType != 'application/vnd.google-apps.shortcut'$")]
    private static partial Regex Children();

    private static HttpResponseMessage Json(object o) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(o), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Status(HttpStatusCode status) => new(status);

    private static Dictionary<string, object?> Facts(Item i)
    {
        var facts = new Dictionary<string, object?> { ["id"] = i.Id, ["name"] = i.Name, ["mimeType"] = i.Type, ["modifiedTime"] = i.Modified, ["trashed"] = i.Trashed, ["parents"] = new[] { i.Parent == "root" ? "top-made-up" : i.Parent } };
        if (!i.Type.StartsWith("application/vnd.google-apps.", StringComparison.Ordinal)) facts["size"] = i.Content.Length.ToString();
        return facts;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var url = request.RequestUri!;
        if (url.AbsolutePath.EndsWith("/export", StringComparison.Ordinal) && ExportDelay > TimeSpan.Zero) await Task.Delay(ExportDelay, ct);
        lock (Seen)
        {
            Seen.Add((request.Method.Method, url, request.Headers.Authorization?.ToString()));
            return Override?.Invoke(request) ?? Answer(request, url);
        }
    }

    private HttpResponseMessage Answer(HttpRequestMessage request, Uri url)
    {
        if (url.Host != "www.googleapis.com" || request.Method != HttpMethod.Get) return Status(HttpStatusCode.BadRequest);
        if (request.Headers.Authorization is not { Scheme: "Bearer", Parameter: { } token } || !Tokens.TryGetValue(token, out var account)) return Status(HttpStatusCode.Unauthorized);
        if (url.AbsolutePath == "/drive/v3/about") return Json(new { user = new { permissionId = account, emailAddress = account + "@example.com" } });
        var all = _accounts.GetValueOrDefault(account) ?? [];
        var query = System.Web.HttpUtility.ParseQueryString(url.Query);
        if (url.AbsolutePath == "/drive/v3/files")
        {
            var q = query["q"] ?? "";
            var folder = Children().Match(q).Groups[1].Value;
            var shared = q == "sharedWithMe = true and trashed = false and mimeType != 'application/vnd.google-apps.shortcut'";
            var children = all.Where(i => (shared ? i.Shared : i.Parent == folder) && !i.Trashed).ToList();
            var from = int.TryParse(query["pageToken"], out var f) ? f : 0;
            var page = new Dictionary<string, object?> { ["files"] = children.Skip(from).Take(PageSize).Select(Facts).ToList() };
            if (from + PageSize < children.Count) page["nextPageToken"] = (from + PageSize).ToString();
            return Json(page);
        }
        var parts = url.AbsolutePath["/drive/v3/files/".Length..].Split('/');
        if (all.FirstOrDefault(i => i.Id == parts[0]) is not { } item) return Status(HttpStatusCode.NotFound);
        if (parts.Length == 2 && parts[1] == "export") return query["mimeType"] == "application/pdf" ? Bytes(Pdf(item)) : Status(HttpStatusCode.BadRequest);
        if (query["alt"] != "media") return Json(Facts(item));
        if (request.Headers.Range?.Ranges.SingleOrDefault() is not { From: { } first, To: { } last }) return Bytes(item.Content);
        Ranges.Add(request.Headers.Range.ToString());
        if (IgnoreRange) return Bytes(item.Content);
        var part = Bytes(item.Content[(int)first..((int)last + 1)]);
        part.StatusCode = HttpStatusCode.PartialContent;
        part.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(first, last, item.Content.Length);
        return part;
    }

    private static HttpResponseMessage Bytes(byte[] data) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };

    /// <summary>What the export of a made-up document looks like.</summary>
    public static byte[] Pdf(Item item) => Encoding.UTF8.GetBytes("%PDF-1.7\n" + item.Id + " " + Encoding.UTF8.GetString(item.Content));
}

/// <summary>Google's token door behind a fake handler: every exchange or refresh answers the next token in <see cref="Next"/> (null: the grant has ended).</summary>
internal sealed class FakeGoogleTokens : HttpMessageHandler
{
    public readonly Queue<string?> Next = new();
    public int Refreshes;
    public string Account = "account-made-up";
    public bool ApiOff;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (ApiOff && request.RequestUri!.Host == "www.googleapis.com")
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("""{"error":{"code":403,"message":"Google Drive API has not been used in project 123456789012 before or it is disabled.","errors":[{"reason":"accessNotConfigured"}],"status":"PERMISSION_DENIED"}}""", Encoding.UTF8, "application/json") });
        // the base asks which account a fresh grant is for with its own client of the network
        if (request.RequestUri!.Host == "www.googleapis.com" && request.RequestUri.AbsolutePath == "/drive/v3/about")
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { user = new { permissionId = Account, emailAddress = Account + "@example.com" } }), Encoding.UTF8, "application/json") });
        if (request.RequestUri!.Host != "oauth2.googleapis.com" || request.RequestUri.AbsolutePath != "/token") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        Refreshes++;
        var token = Next.Count > 0 ? Next.Dequeue() : null;
        var (status, body) = token is null
            ? (HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""")
            : (HttpStatusCode.OK, JsonSerializer.Serialize(new { access_token = token, refresh_token = "refresh-made-up", expires_in = 3600, token_type = "Bearer", scope = DriveGoogle.Scope }));
        return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }
}

/// <summary>Every log line of the app, as text.</summary>
internal sealed class LogLines : ILoggerProvider, ILogger
{
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Lines = new();

    public ILogger CreateLogger(string categoryName) => this;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Lines.Enqueue(formatter(state, exception) + " " + exception);
    public void Dispose() { }
}

/// <summary>The app on throwaway folders with the made-up Drive and token door in place of the network. Everything is made up (SEC-06).</summary>
internal sealed class DriveWorld : IAsyncDisposable
{
    public required ExplorerHost Host { get; init; }
    public required FakeDrive Drive { get; init; }
    public required FakeGoogleTokens Google { get; init; }
    public required LogLines Logs { get; init; }

    public static async Task<DriveWorld> StartAsync(Action<IServiceCollection>? more = null)
    {
        var drive = new FakeDrive();
        var google = new FakeGoogleTokens();
        var logs = new LogLines();
        var host = await ExplorerHost.StartAsync(s =>
        {
            s.AddSingleton(new DriveApi(drive));
            s.AddSingleton(sp => new OutsideHttp(new HttpClient(new GoogleApiOffHandler(sp.GetRequiredService<GoogleApiState>(), google))));
            s.AddSingleton<ILoggerProvider>(logs);
            more?.Invoke(s);
        });
        await host.LinkAsync();
        return new DriveWorld { Host = host, Drive = drive, Google = google, Logs = logs };
    }

    public T Get<T>() where T : notnull => Host.Kit.App.Services.GetRequiredService<T>();

    /// <summary>The installation has a Google client (made up).</summary>
    public Task SetClientAsync() => Get<OutsideStore>().SetClientAsync(DriveGoogle.Provider, "client-made-up", "secret-made-up", CancellationToken.None);

    /// <summary>A person with a finished connect: the account <paramref name="account"/> of the made-up Drive, reached with <paramref name="token"/>.</summary>
    public async Task ConnectAsync(Guid person, string account, string token)
    {
        await SetClientAsync();
        Drive.Tokens[token] = account;
        Assert.True(await Get<OutsideStore>().SaveAsync(person, DriveGoogle.Provider, account, "refresh-" + token, token, DateTimeOffset.UtcNow.AddHours(1), DriveGoogle.Scope, CancellationToken.None));
        _connections[person] = (await Get<OutsideStore>().ViewAsync(person, DriveGoogle.Provider, CancellationToken.None)).Id!.Value;
    }

    /// <summary>One more account of the same person (decision 128); the place it is.</summary>
    public async Task<string> AddAccountAsync(Guid person, string account, string token)
    {
        Drive.Tokens[token] = account;
        await using var tx = await Base.Data.SqlTx.BeginAsync(Host.Kit.Data, CancellationToken.None);
        var added = await Get<OutsideStore>().AddAsync(tx, person, DriveGoogle.Provider, account, "refresh-" + token, token, DateTimeOffset.UtcNow.AddHours(1), DriveGoogle.Scope, null, false, DriveGoogle.MaxAccounts, CancellationToken.None);
        await tx.CommitAsync(CancellationToken.None);
        Assert.Equal(OutsideAddResult.Added, added.Result);
        return FilePlaces.DriveOf(added.Id!.Value);
    }

    private readonly Dictionary<Guid, Guid> _connections = [];

    /// <summary>The place of the account of <see cref="ConnectAsync"/>.</summary>
    public string PlaceOf(Guid person) => FilePlaces.DriveOf(_connections[person]);

    public Guid ConnectionOf(Guid person) => _connections[person];

    public DriveSession Session(Guid person, string account) => new(Get<DriveApi>(), Get<DriveCache>(), Get<DriveExports>(), Get<OutsideTokens>(), person, _connections.GetValueOrDefault(person), account);

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}
