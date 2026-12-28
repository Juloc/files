using System.Net;
using System.Text;
using Base.Accounts;
using Base.Data;
using Files.Tests.Explorer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Files.Tests.Dav;

/// <summary>The app with two people and a way to talk to <c>/dav</c> with a key, as a file manager does: HTTPS, Basic, no cookie. Every value is made up.</summary>
internal sealed class DavKit : IAsyncDisposable
{
    public required ExplorerHost H { get; init; }

    /// <summary>A key of the administrator (person A) and one of the member (person B).</summary>
    public string A { get; private set; } = "";
    public string B { get; private set; } = "";

    public Guid PersonA => H.AdminId;
    public Guid PersonB => H.MemberId;

    public static async Task<DavKit> StartAsync(Action<IServiceCollection>? more = null, Action<WebApplicationBuilder>? configure = null)
    {
        var kit = new DavKit { H = await ExplorerHost.StartAsync(more: s => { s.AddTransient<IStartupFilter, AsSent>(); more?.Invoke(s); }, configure: configure) };
        kit.A = await kit.KeyAsync(kit.PersonA);
        kit.B = await kit.KeyAsync(kit.PersonB);
        return kit;
    }

    /// <summary>The test server's client leaves the request's target as sent empty, which the real server never does; the door reads only that.</summary>
    private sealed class AsSent : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((ctx, n) =>
            {
                var request = ctx.Features.Get<IHttpRequestFeature>()!;
                if (string.IsNullOrEmpty(request.RawTarget)) request.RawTarget = ctx.Request.Path.ToUriComponent() + ctx.Request.QueryString;
                return n(ctx);
            });
            next(app);
        };
    }

    public async Task<string> KeyAsync(Guid person, bool readOnly = false, string scope = "drive")
    {
        var store = H.Kit.App.Services.GetRequiredService<AccessTokenStore>();
        await using var tx = await SqlTx.BeginAsync(H.Kit.Data, CancellationToken.None);
        var made = await store.CreateAsync(tx, person, person, "test computer", 30, readOnly, DateTimeOffset.UtcNow, CancellationToken.None, scope);
        await tx.CommitAsync(CancellationToken.None);
        return made!.Token;
    }

    public static string Basic(string key) => "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("anyone:" + key));

    /// <summary>A request as a client sends it. <paramref name="path"/> is already encoded ("/dav/My%20files/a.txt").</summary>
    public async Task<ExplorerHost.R> Send(string method, string path, string? key, byte[]? body = null, params (string, string)[] headers)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), new Uri("https://localhost" + path));
        if (key is not null) request.Headers.TryAddWithoutValidation("Authorization", Basic(key));
        if (body is not null) request.Content = new ByteArrayContent(body);
        foreach (var (name, value) in headers)
            if (!request.Headers.TryAddWithoutValidation(name, value)) request.Content!.Headers.TryAddWithoutValidation(name, value);
        return await H.SendAsync(request);
    }

    public Task<ExplorerHost.R> Put(string path, string key, string content, params (string, string)[] headers) => Send("PUT", path, key, Encoding.UTF8.GetBytes(content), headers);

    public static string Dest(string path) => "https://localhost" + path;

    public Task<ExplorerHost.R> Move(string from, string to, string key, params (string, string)[] headers) => Send("MOVE", from, key, null, [("Destination", Dest(to)), .. headers]);

    public Task<ExplorerHost.R> Copy(string from, string to, string key, params (string, string)[] headers) => Send("COPY", from, key, null, [("Destination", Dest(to)), .. headers]);

    public const string LockBody = "<?xml version=\"1.0\" encoding=\"utf-8\"?><D:lockinfo xmlns:D=\"DAV:\"><D:lockscope><D:exclusive/></D:lockscope><D:locktype><D:write/></D:locktype><D:owner><D:href>a &amp; b</D:href></D:owner></D:lockinfo>";

    public Task<ExplorerHost.R> Lock(string path, string key, params (string, string)[] headers) => Send("LOCK", path, key, Encoding.UTF8.GetBytes(LockBody), headers);

    /// <summary>The request with the target exactly as written (no client that tidies up "..").</summary>
    public async Task<(int Status, string Body)> Raw(string method, string rawTarget, string key, Stream? body = null, long? length = null, params (string, string)[] headers)
    {
        var answered = new MemoryStream();
        var context = await H.Kit.App.GetTestServer().SendAsync(c =>
        {
            c.Request.Method = method;
            c.Request.Scheme = "https";
            c.Request.Host = new HostString("localhost");
            var query = rawTarget.IndexOf('?');
            var path = query < 0 ? rawTarget : rawTarget[..query];
            // the real server refuses a NUL itself; the test server's helper cannot even hold one
            c.Request.Path = path.Contains("%00") ? new PathString("/dav/x") : PathString.FromUriComponent(path);
            c.Features.Get<IHttpRequestFeature>()!.RawTarget = rawTarget;
            c.Request.Headers.Authorization = Basic(key);
            foreach (var (name, value) in headers) c.Request.Headers[name] = value;
            if (body is not null) c.Request.Body = body;
            if (length is not null) c.Request.ContentLength = length;
        });
        using var reader = new StreamReader(context.Response.Body);
        return (context.Response.StatusCode, await reader.ReadToEndAsync());
    }

    public string MineA(string relative) => Path.Combine(H.Mine(PersonA), relative);
    public string MineB(string relative) => Path.Combine(H.Mine(PersonB), relative);
    public string Shared(string relative) => Path.Combine(H.Shared, relative);

    public Task<long> InBin(Guid person, string name) => H.CountAsync("select count(*) from files_trash where user_id = $1 and name = $2", person, name);

    /// <summary>The bytes of the one item of this name in the bin.</summary>
    public string BinText(string name) => File.ReadAllText(Directory.GetFiles(Path.Combine(H.Root, "data", "trash"), name, SearchOption.AllDirectories).Single());

    /// <summary>Leftovers of a write anywhere below the data folder.</summary>
    public string[] TempFiles() => Directory.GetFiles(Path.Combine(H.Root, "data"), ".files-*", SearchOption.AllDirectories);

    public static void Status(HttpStatusCode expected, ExplorerHost.R r) => Assert.True(expected == r.Status, $"expected {(int)expected}, got {(int)r.Status}: {r.Body}");

    public ValueTask DisposeAsync() => H.DisposeAsync();

    /// <summary>Holds the next request that writes such a row, at exactly that step, until <see cref="Gate.ReleaseAsync"/>: what happens between two steps of a service is then done by the test.</summary>
    public async Task<Gate> HoldAsync(string table, string when)
    {
        var key = Random.Shared.Next(1, int.MaxValue);
        await H.Kit.Data.ExecAsync($"create function hold_{key}() returns trigger language plpgsql as $$ begin perform pg_advisory_xact_lock({key}); return new; end $$", CancellationToken.None);
        await H.Kit.Data.ExecAsync($"create trigger hold_{key} before insert on {table} for each row when ({when}) execute function hold_{key}()", CancellationToken.None);
        var held = await H.Kit.Data.OpenConnectionAsync();
        await using (var take = new NpgsqlCommand($"select pg_advisory_lock({key})", held)) await take.ExecuteNonQueryAsync();
        return new Gate(this, held, key, table);
    }

    public sealed class Gate(DavKit kit, NpgsqlConnection held, int key, string table) : IAsyncDisposable
    {
        private bool _open;

        /// <summary>True once the request waits at the step; false when it ended without ever getting there.</summary>
        public async Task<bool> ReachedAsync(Task request)
        {
            for (var i = 0; i < 500; i++)
            {
                if (await kit.H.CountAsync($"select count(*) from pg_locks where locktype = 'advisory' and objid = {key} and not granted") > 0) return true;
                if (request.IsCompleted) return false;
                await Task.Delay(20);
            }
            return false;
        }

        public async Task ReleaseAsync()
        {
            if (_open) return;
            _open = true;
            await using (var free = new NpgsqlCommand($"select pg_advisory_unlock({key})", held)) await free.ExecuteNonQueryAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await ReleaseAsync();
            await held.DisposeAsync();
            await kit.H.Kit.Data.ExecAsync($"drop trigger hold_{key} on {table}", CancellationToken.None);
        }
    }

    /// <summary>A body that sends its first piece and then waits until <see cref="Go"/>: a client that is slow, or stalls.</summary>
    public sealed class Paused(byte[] content) : MemoryStream(content)
    {
        private readonly TaskCompletionSource _go = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Go() => _go.TrySetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (Position >= Length) return 0;
            if (Position > 0) { Waiting.TrySetResult(); await _go.Task.WaitAsync(ct); }
            return await base.ReadAsync(buffer[..Math.Min(buffer.Length, Position == 0 ? 1 : buffer.Length)], ct);
        }
    }

    /// <summary>Every file of this name anywhere below the data folder (the places and the bin), with its text.</summary>
    public string[] Everywhere(string name) => [.. Directory.GetFiles(Path.Combine(H.Root, "data"), name, SearchOption.AllDirectories).Select(File.ReadAllText)];
}
