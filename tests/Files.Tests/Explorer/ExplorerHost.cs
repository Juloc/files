using System.Net;
using Base.Accounts;
using Base.Service;
using Base.Data;
using Files.Explorer;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Explorer;

/// <summary>
/// The app with the explorer on throwaway folders: the shared folder is <c>data/shared</c> of a temp directory, the machines are <see cref="FakeHostFiles"/> (the stand-in for step 6's engine behind <see cref="IHostFiles"/>), an administrator and a member
/// with real sessions. Everything is made up (SEC-06).
/// </summary>
internal sealed class ExplorerHost : IAsyncDisposable
{
    public sealed record R(HttpStatusCode Status, string Body, string? Location, IReadOnlyDictionary<string, string> Headers, byte[] Bytes);

    public required AppKit Kit { get; init; }
    public required string Root { get; init; }
    public required FakeHostFiles Hosts { get; init; }
    public Guid AdminId { get; private set; }
    public string Admin { get; private set; } = "";
    public Guid MemberId { get; private set; }
    public string Member { get; private set; } = "";

    public string Shared => Path.Combine(Root, "data", "shared");

    public static async Task<ExplorerHost> StartAsync(Action<IServiceCollection>? more = null, Action<Microsoft.AspNetCore.Builder.WebApplicationBuilder>? configure = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "files-explorertest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "data", "shared"));
        var hosts = new FakeHostFiles(Path.Combine(root, "hosts"));
        var kit = await AppKit.StartAsync(background: false, services: s => { s.AddSingleton<IHostFiles>(hosts); more?.Invoke(s); }, configure: b => { b.Configuration["BASE_DATA"] = Path.Combine(root, "data"); configure?.Invoke(b); });
        var host = new ExplorerHost { Kit = kit, Root = root, Hosts = hosts };
        (host.AdminId, host.Admin) = await kit.AddPersonAsync("Files Admin", "admin");
        (host.MemberId, host.Member) = await kit.AddPersonAsync("Files Member", "member");
        return host;
    }

    /// <summary>The made-up hub subject <see cref="LinkAsync"/> gives a person.</summary>
    public static string SubOf(Guid user) => "sub-" + user.ToString("N");

    /// <summary>Both people are connected with the hub (a made-up subject each): what the windows for other apps need.</summary>
    public async Task<ExplorerHost> LinkAsync()
    {
        foreach (var id in new[] { AdminId, MemberId })
            await Kit.Data.ExecAsync("update users set hub_sub = $2 where id = $1", CancellationToken.None, id, SubOf(id));
        return this;
    }

    public async ValueTask DisposeAsync()
    {
        await Kit.DisposeAsync();
        if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
    }

    public static string Cookie(string token) => Cookies.SessionName(new AppId(FilesHost.AppIdValue), https: false) + "=" + token;

    /// <summary>The folder of a person's own files on disk (what the server derives from the id).</summary>
    public string Mine(Guid user) => Path.Combine(Root, "data", "people", user.ToString("N"));

    public string MineFile(Guid user, string relative, string content)
    {
        var p = Path.Combine(Mine(user), relative);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        return p;
    }

    public string SharedFile(string relative, string content)
    {
        var p = Path.Combine(Shared, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        return p;
    }

    public string HostFile(string place, string relative, string content)
    {
        var p = Path.Combine(Hosts.Dir(place), relative);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        return p;
    }

    public string HostPath(string place, string relative) => Path.Combine(Hosts.Dir(place), relative);

    // ---- the settings ----

    public Task WriteOnAsync(bool on = true, int? maxMb = null) => Kit.Data.ExecAsync(
        "insert into instance_settings (key, value) values ('files.write', $1::jsonb) on conflict (key) do update set value = excluded.value", CancellationToken.None, on ? "true" : "false")
        .ContinueWith(_ => maxMb is { } m ? Kit.Data.ExecAsync("insert into instance_settings (key, value) values ('files.max_mb', $1::jsonb) on conflict (key) do update set value = excluded.value", CancellationToken.None, m.ToString()) : Task.CompletedTask).Unwrap();

    public Task<long> CountAsync(string sql, params object[] args) => Kit.Data.ScalarAsync<long>(sql, CancellationToken.None, args);

    // ---- requests ----

    public async Task<R> SendAsync(HttpRequestMessage request)
    {
        using var response = await Kit.Client.SendAsync(request);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        var headers = response.Headers.Concat(response.Content.Headers).ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        return new(response.StatusCode, System.Text.Encoding.UTF8.GetString(bytes), response.Headers.Location?.OriginalString, headers, bytes);
    }

    public Task<R> GetAsync(string url, string? token = null, params (string, string)[] headers)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Cookie", Cookie(token ?? Admin));
        request.Headers.Add("Accept-Language", "en");
        foreach (var (k, v) in headers) request.Headers.Add(k, v);
        return SendAsync(request);
    }

    /// <summary>
    /// The press of the button of a critical step (AUTH-15, decision 72): the page is read for the person's form token, then its form is posted as the browser does, with the purpose in <c>_confirms</c> when <paramref name="press"/> is true and without it when not
    /// (then the answer is the "Really?" and nothing changed). No <c>X-Base</c> header: the header of a script never presses.
    /// </summary>
    public async Task<R> PostFormAsync(string url, string? token, string? purpose, params (string, string)[] fields)
    {
        var page = await GetAsync(url, token);
        var form = System.Text.RegularExpressions.Regex.Match(page.Body, "name=\"_token\"[^>]*value=\"([^\"]*)\"");
        Assert.True(form.Success, "the page holds no form token: " + page.Body[..Math.Min(300, page.Body.Length)]);
        var all = fields.Append(("_token", System.Net.WebUtility.HtmlDecode(form.Groups[1].Value)));
        if (purpose is not null) all = all.Append(("_confirms", purpose));
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(all.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))) };
        request.Headers.Add("Cookie", Cookie(token ?? Admin));
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Accept-Language", "en");
        return await SendAsync(request);
    }

    /// <summary>Whether an answer is the "Really?" of a critical step: the same page with status 200 and the form of the question, no redirect.</summary>
    public static bool IsReally(R r) => r.Status == HttpStatusCode.OK && r.Body.Contains("id=\"really-form\"", StringComparison.Ordinal);

    public Task<R> AnonymousGetAsync(string url) => SendAsync(new HttpRequestMessage(HttpMethod.Get, url));

    /// <summary>A post as the page's own form sends it (the Origin and the header of the form).</summary>
    public Task<R> PostAsync(string url, string? token, params (string, string)[] fields) => PostManyAsync(url, token, fields);

    public Task<R> PostManyAsync(string url, string? token, IEnumerable<(string, string)> fields)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))) };
        request.Headers.Add("Cookie", Cookie(token ?? Admin));
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("X-Base", "1");
        request.Headers.Add("Accept-Language", "en");
        return SendAsync(request);
    }

    /// <summary>A JSON door as the script calls it: the own Origin, <c>X-Base: 1</c>, the session.</summary>
    public Task<R> PostJsonAsync(string url, object body, string? token = null, bool withHeader = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json") };
        request.Headers.Add("Cookie", Cookie(token ?? Admin));
        request.Headers.Add("Origin", "http://localhost");
        if (withHeader) request.Headers.Add("X-Base", "1");
        return SendAsync(request);
    }

    /// <summary>The upload door: the raw body, as the script sends it.</summary>
    public Task<R> UploadAsync(string place, string dir, string name, byte[] body, string? token = null, bool withHeader = true, bool overwrite = false)
    {
        var url = $"/api/files/upload?place={Uri.EscapeDataString(place)}&dir={Uri.EscapeDataString(dir)}&name={Uri.EscapeDataString(name)}" + (overwrite ? "&overwrite=1" : "");
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(body) };
        request.Headers.Add("Cookie", Cookie(token ?? Admin));
        request.Headers.Add("Origin", "http://localhost");
        if (withHeader) request.Headers.Add("X-Base", "1");
        return SendAsync(request);
    }

    public static string Q(string place, string path) => $"place={Uri.EscapeDataString(place)}&path={Uri.EscapeDataString(path)}";

    /// <summary>Waits for a job page to say it ended (the jobs run in the background of the server).</summary>
    public async Task<string> JobEndAsync(R started, string? token = null)
    {
        Assert.Equal(HttpStatusCode.SeeOther, started.Status);
        var location = started.Location!;
        Assert.Contains("/files/job/", location);
        for (var i = 0; i < 100; i++)
        {
            var page = await GetAsync(location, token);
            if (!page.Body.Contains("Running", StringComparison.Ordinal)) return page.Body;
            await Task.Delay(50);
        }
        throw new TimeoutException("the job did not end");
    }
}
