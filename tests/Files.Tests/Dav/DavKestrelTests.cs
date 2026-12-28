using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting;

namespace Files.Tests.Dav;

/// <summary>
/// The same door on the real server, spoken to over a socket: what the test server cannot show (the size limit of the server, chunked bodies, a connection that breaks off, addresses exactly as sent). HTTPS is said by the header of a proxy on this
/// machine, as behind the app's real one.
/// </summary>
public sealed class DavKestrelTests
{
    private static Task<DavKit> StartAsync() => DavKit.StartAsync(configure: b => { b.WebHost.UseKestrel(); b.WebHost.UseUrls("http://127.0.0.1:0"); });

    private sealed class Wire : IAsyncDisposable
    {
        private readonly TcpClient _tcp = new();
        public NetworkStream Stream { get; private set; } = null!;

        public static async Task<Wire> OpenAsync(DavKit k, string method, string target, string key, params string[] headers)
        {
            var wire = new Wire();
            var at = k.H.Kit.Client.BaseAddress!;
            await wire._tcp.ConnectAsync(at.Host, at.Port);
            wire.Stream = wire._tcp.GetStream();
            var head = new StringBuilder($"{method} {target} HTTP/1.1\r\nHost: {at.Authority}\r\nX-Forwarded-Proto: https\r\nConnection: close\r\nAuthorization: {DavKit.Basic(key)}\r\n");
            foreach (var h in headers) head.Append(h).Append("\r\n");
            await wire.Stream.WriteAsync(Encoding.UTF8.GetBytes(head.Append("\r\n").ToString()));
            return wire;
        }

        public Task SendAsync(string text) => Stream.WriteAsync(Encoding.ASCII.GetBytes(text)).AsTask();

        public async Task<(int Status, string Text)> AnswerAsync()
        {
            var all = new MemoryStream();
            try { await Stream.CopyToAsync(all).WaitAsync(TimeSpan.FromSeconds(30)); }
            catch (IOException) { /* the server closed on a body it refused */ }
            var text = Encoding.UTF8.GetString(all.ToArray());
            return (text.Length > 12 ? int.Parse(text.AsSpan(9, 3)) : 0, text);
        }

        public ValueTask DisposeAsync() { _tcp.Dispose(); return ValueTask.CompletedTask; }
    }

    private const string Mine = "/dav/My%20files/";

    [Fact]
    public async Task A_body_far_above_the_servers_default_arrives_whole()
    {
        await using var k = await StartAsync();
        var bytes = RandomNumberGenerator.GetBytes(64 * 1024 * 1024);
        await using var wire = await Wire.OpenAsync(k, "PUT", Mine + "big.bin", k.A, "Content-Length: " + bytes.Length);
        await wire.Stream.WriteAsync(bytes);
        Assert.Equal(201, (await wire.AnswerAsync()).Status);
        Assert.Equal(SHA256.HashData(bytes), SHA256.HashData(File.ReadAllBytes(k.MineA("big.bin"))));
    }

    [Fact]
    public async Task A_chunked_body_arrives_and_one_over_the_limit_leaves_nothing()
    {
        await using var k = await StartAsync();
        await using (var wire = await Wire.OpenAsync(k, "PUT", Mine + "c.txt", k.A, "Transfer-Encoding: chunked"))
        {
            await wire.SendAsync("6\r\nchunk \r\n3\r\none\r\n0\r\n\r\n");
            Assert.Equal(201, (await wire.AnswerAsync()).Status);
        }
        Assert.Equal("chunk one", File.ReadAllText(k.MineA("c.txt")));
        await k.H.LargestAsync(1);
        await using (var wire = await Wire.OpenAsync(k, "PUT", Mine + "c.txt", k.A, "Transfer-Encoding: chunked"))
        {
            var piece = new string('x', 0x40000);
            try { for (var i = 0; i < 8; i++) await wire.SendAsync("40000\r\n" + piece + "\r\n"); await wire.SendAsync("0\r\n\r\n"); }
            catch (IOException) { /* refused while it was sent */ }
            Assert.Contains((await wire.AnswerAsync()).Status, new[] { 413, 0 });
        }
        await Task.Delay(500);
        Assert.Equal("chunk one", File.ReadAllText(k.MineA("c.txt")));
        Assert.Empty(k.TempFiles());
    }

    [Theory]
    [InlineData("Content-Length: 1000000", "half of it")]
    [InlineData("Transfer-Encoding: chunked", "a\r\nhalf of it\r\n")]
    public async Task A_connection_that_breaks_off_leaves_nothing_and_replaces_nothing(string header, string sent)
    {
        await using var k = await StartAsync();
        k.H.MineFile(k.PersonA, "a.txt", "old");
        foreach (var name in new[] { "a.txt", "new.txt" })
        {
            await using var wire = await Wire.OpenAsync(k, "PUT", Mine + name, k.A, header);
            await wire.SendAsync(sent);
            // until the server is writing
            for (var i = 0; i < 200 && k.TempFiles().Length == 0; i++) await Task.Delay(25);
            Assert.NotEmpty(k.TempFiles());
            await wire.DisposeAsync();
            for (var i = 0; i < 400 && k.TempFiles().Length > 0; i++) await Task.Delay(25);
            Assert.Empty(k.TempFiles());
        }
        Assert.Equal("old", File.ReadAllText(k.MineA("a.txt")));
        Assert.False(File.Exists(k.MineA("new.txt")));
        Assert.Equal(0, await k.InBin(k.PersonA, "a.txt"));
    }

    [Fact]
    public async Task Addresses_as_they_are_sent_lead_nowhere_else_and_find_either_form()
    {
        await using var k = await StartAsync();
        k.H.MineFile(k.PersonA, "a.txt", "mine");
        k.H.MineFile(k.PersonA, "Gr\u00fc\u00dfe.txt", "gruss");
        foreach (var target in new[] { Mine + "../a.txt", Mine + "%2e%2e/a.txt", Mine + ".%2E/x", "/dav/../api/files/places", "/dav/My%20files%2Fa.txt", Mine + "x%2f..%2fa.txt", Mine + "a%00", Mine + "%ff", "/dav/%2e%2e/%2e%2e/etc/passwd" })
        {
            await using var wire = await Wire.OpenAsync(k, "GET", target, k.A);
            var (status, text) = await wire.AnswerAsync();
            Assert.True(status is 400 or 401 or 403 or 404, $"{target}: {status}");
            Assert.DoesNotContain("mine", text);
        }
        await using var decomposed = await Wire.OpenAsync(k, "GET", Mine + "Gru%CC%88%C3%9Fe.txt", k.A);
        var found = await decomposed.AnswerAsync();
        Assert.Equal(200, found.Status);
        Assert.EndsWith("gruss", found.Text);
    }
}
