using System.Net;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Explorer;

/// <summary>
/// What the tests of the AI's tools share: a person's access token, the calls of the tool door, the release a person presses in the browser, a freed tool, and a call of a service as the AI (past the gate, which is base's and tested there, so a
/// dangerous step can be run as the hub would after the person's yes). Made-up names and tokens (SEC-06).
/// </summary>
internal static class ToolKit
{
    public static async Task<string> TokenAsync(this ExplorerHost h, Guid person)
    {
        var token = AccessTokenStore.NewToken();
        await h.Kit.Data.ExecAsync("insert into access_tokens (id, user_id, name, hash, read_only, created_at, created_by, expires_at) values ($1, $2, 'test token', $3, false, now(), $2, now() + interval '1 day')",
            CancellationToken.None, Guid.NewGuid(), person, AccessTokenStore.Hash(token));
        return token;
    }

    public static async Task<JsonElement> RpcAsync(this ExplorerHost h, string token, string method, object? parameters)
    {
        var body = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = parameters });
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/mcp/v1") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add("Authorization", "Bearer " + token);
        var r = await h.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, r.Status);
        return JsonDocument.Parse(r.Body).RootElement.Clone();
    }

    /// <summary>What a tool answered through the door: whether it failed and its text.</summary>
    public static async Task<(bool Error, string Text)> CallAsync(this ExplorerHost h, string token, string tool, object arguments)
    {
        var result = (await h.RpcAsync(token, "tools/call", new { name = tool, arguments })).GetProperty("result");
        return (result.GetProperty("isError").GetBoolean(), result.GetProperty("content")[0].GetProperty("text").GetString()!);
    }

    public static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    /// <summary>A POST as the explorer's script sends it, with the person's session.</summary>
    public static Task<ExplorerHost.R> ScriptAsync(this ExplorerHost h, string url, string session, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
        request.Headers.Add("Cookie", ExplorerHost.Cookie(session));
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("X-Base", "1");
        return h.SendAsync(request);
    }

    /// <summary>The person releases (or ends) a folder for the AI in the browser.</summary>
    public static async Task ReleaseAsync(this ExplorerHost h, string session, string place, string path, bool released = true)
    {
        var r = await h.ScriptAsync("/api/files/ai", session, new { place, path, released });
        Assert.True(r.Status == HttpStatusCode.OK, r.Body);
    }

    /// <summary>"Without asking" on a release, as the switch of the person's page stores it.</summary>
    public static Task QuietAsync(this ExplorerHost h, Guid person, string place, string path) => h.Kit.Data.ExecAsync(
        "update files_ai_releases set no_ask = true where user_id = $1 and place_id = $2 and path = $3", CancellationToken.None, person, place, path);

    public static async Task<List<string>> ReleasesAsync(this ExplorerHost h, string session)
    {
        var r = await h.GetAsync("/api/files/ai", session);
        Assert.True(r.Status == HttpStatusCode.OK, r.Body);
        return Json(r.Body).EnumerateArray().Select(x => x.GetProperty("place").GetString() + ":" + x.GetProperty("path").GetString()).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>The person frees a routine tool for the AI (what they do on the page "AI tools"): by default "do it and tell me", which only a tool with an undo may be.</summary>
    public static Task FreeAsync(this ExplorerHost h, Guid person, params string[] tools) => FreeAsAsync(h, person, "do_and_tell", tools);

    public static Task FreeAsAsync(this ExplorerHost h, Guid person, string mode, params string[] tools) => Task.WhenAll(tools.Select(t => h.Kit.Data.ExecAsync(
        "insert into freed_tools (user_id, tool, mode, freed_at) values ($1, $2, $3, now()) on conflict (user_id, tool) do update set mode = excluded.mode", CancellationToken.None, person, t, mode)));

    /// <summary>A service run as the AI of this token, with that person's rights and every rule of the tool door but the gate.</summary>
    public static async Task<Result<TOut>> AsAiAsync<TService, TIn, TOut>(this ExplorerHost h, string token, TIn input, Via? via = null) where TService : Service<TIn, TOut>
    {
        await using var scope = h.Kit.App.Services.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
        var read = await scope.ServiceProvider.GetRequiredService<TokenCallerReader>().ReadBearerAsync(request.Sql, "Bearer " + token, "test", CancellationToken.None);
        request.UseCaller(via is { } other ? read.Caller! with { Via = other } : read.Caller!);
        request.SetClient(new ClientInfo("test", null, Host: "files.example.com"));
        return await request.Run(scope.ServiceProvider.GetRequiredService<TService>(), input, CancellationToken.None);
    }
}
