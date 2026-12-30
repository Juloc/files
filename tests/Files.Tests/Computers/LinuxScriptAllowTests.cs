using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using Files.Computers;
using Files.Dav;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Files.Tests.Computers;

/// <summary>The way without a key (<c>linux.sh</c> with no word behind it): once against the app, and against a stand-in for the server that answers what a test needs. The secrets are made up and looked for everywhere they must not be.</summary>
public sealed partial class LinuxScriptTests
{
    private const string Device = "made-up-device-secret-0123456789-0123456789", Fetched = "bat_made-up-key-0123456789-0123456789-0123456789";

    /// <summary>A server that hands out the script and then the answers of the test, one after the other (the last one stays).</summary>
    private sealed class StandIn : IAsyncDisposable
    {
        private readonly WebApplication _app;
        public string Address { get; }
        public ConcurrentQueue<string> Asked { get; } = new();
        public string Start { get; set; }
        public ConcurrentQueue<(int Status, string Body)> Answers { get; } = new();

        private StandIn(WebApplication app, string address) => (_app, Address, Start) = (app, address, $"device {Device}\nnumber 4821\nlink {address}/files/computers/allow?c=0123456789abcdef\nwait 1\nends 600\n");

        public static async Task<StandIn> StartAsync(System.Security.Cryptography.X509Certificates.X509Certificate2 certificate, params (int, string)[] answers)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrelHttpsConfiguration().UseKestrel(o => o.Listen(IPAddress.Loopback, 0, l => l.UseHttps(certificate)));
            var app = builder.Build();
            StandIn? server = null;
            app.Run(ctx => server!.AnswerAsync(ctx));
            await app.StartAsync();
            server = new StandIn(app, "https://localhost:" + new Uri(app.Urls.Single()).Port);
            foreach (var a in answers) server.Answers.Enqueue(a);
            return server;
        }

        private async Task AnswerAsync(HttpContext ctx)
        {
            var body = await new StreamReader(ctx.Request.Body).ReadToEndAsync();
            Asked.Enqueue($"{ctx.Request.Method} {ctx.Request.Path}{ctx.Request.QueryString} {body}");
            switch (ctx.Request.Path.Value)
            {
                case DavPaths.LinuxScript:
                    using (var script = new StreamReader(typeof(ClientScripts).Assembly.GetManifestResourceStream("clients/linux.sh")!))
                        await ctx.Response.WriteAsync((await script.ReadToEndAsync()).ReplaceLineEndings("\n").Replace("@APP_ADDRESS@", Address));
                    break;
                case DavPaths.ConnectStart:
                    if (Start.StartsWith("to ", StringComparison.Ordinal)) ctx.Response.Redirect(Start[3..], permanent: false, preserveMethod: true); else await ctx.Response.WriteAsync(Start);
                    break;
                case DavPaths.ConnectAsk:
                    var (status, text) = Answers.Count > 1 && Answers.TryDequeue(out var next) ? next : Answers.TryPeek(out var last) ? last : (200, "state waiting\n");
                    ctx.Response.StatusCode = status;
                    if (status is 302 or 307) ctx.Response.Headers.Location = text; else await ctx.Response.WriteAsync(text);
                    break;
                case "/dav": ctx.Response.StatusCode = 207; break;
                default: ctx.Response.StatusCode = 404; break;
            }
        }

        public ValueTask DisposeAsync() => _app.DisposeAsync();
    }

    /// <summary>Every command line and environment of the computer's processes while the work runs.</summary>
    private static async Task<List<string>> WatchAsync(Computer c, Func<Task> work)
    {
        var seen = new HashSet<string>();
        using var done = new CancellationTokenSource();
        var watching = Task.Run(() =>
        {
            while (!done.IsCancellationRequested)
                foreach (var process in Directory.EnumerateDirectories("/proc").Where(p => int.TryParse(Path.GetFileName(p), out _)))
                    try
                    {
                        var environment = File.ReadAllText(process + "/environ");
                        if (environment.Contains(c.Box)) seen.Add(File.ReadAllText(process + "/cmdline") + "\n" + environment);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }          // the process is gone, or another's
        });
        await work();
        done.Cancel();
        await watching;
        return [.. seen];
    }

    private static void Clean(Computer c, string? text)
    {
        Assert.NotNull(text);
        Assert.DoesNotContain(Device, text);
        Assert.DoesNotContain(Fetched, text);
        Assert.DoesNotContain(c.Key, text);
    }

    [Fact]
    public async Task Allowed_it_sets_everything_up_and_the_key_is_seen_nowhere()
    {
        await using var c = await Computer.StartAsync(keyring: true);
        await using var server = await StandIn.StartAsync(c.Certificate, (200, "state waiting\n"), (503, ""), (200, "state slower\n"), (429, ""), (200, $"state key\nkey {Fetched}\nname Arbeitslaptop\nperson Pia\u001b[31m Beispiel\n"));
        (int Exit, string Output) run = default;
        var seen = await WatchAsync(c, async () => run = await c.AllowAsync(server.Address, "--name 'Pias \"Arbeits\\Laptop\" & Co'"));

        Assert.True(run.Exit == 0, run.Output);
        Assert.Contains($"  {server.Address}/files/computers/allow?c=0123456789abcdef\n", run.Output);
        Assert.Contains("Gib dort diese Nummer ein: 4821", run.Output);
        Assert.Contains("mit den Dateien von „Pia[31m Beispiel“ verbunden", run.Output);          // nothing a terminal would obey
        Assert.DoesNotContain("Schlüssel", run.Output);
        Assert.Equal(Fetched, File.ReadAllText(c.Calls + ".keyring"));
        Assert.True(File.Exists(c.In(".local/share/nautilus/scripts/An Dateien senden")));
        Assert.True(File.Exists(c.In(".config/autostart/files-drive.desktop")));
        Assert.Contains("POST /clients/connect name=Pias+ArbeitsLaptop+%26+Co", server.Asked.Select(a => a.Replace("%20", "+")));          // curl writes a space one way or the other
        Assert.Equal(5, server.Asked.Count(a => a == "POST /clients/connect/ask device=" + Device));

        Assert.Contains(seen, s => s.Contains("/clients/connect/ask"));
        Assert.All(seen, s => Clean(c, s));
        Clean(c, run.Output);
        Clean(c, c.Log);
        Assert.All(c.Snapshot(), s => Clean(c, s));
    }

    [Theory]
    [InlineData("state denied\n", "Nicht erlaubt.")]
    [InlineData("state expired\n", "Die zehn Minuten sind um")]
    [InlineData("state used\n", "wurde schon einmal abgeholt")]
    [InlineData("state nonsense\n", "unerwartet geantwortet")]
    [InlineData("state key\nkey $(touch evil)\nperson Pia\n", "unerwartet geantwortet")]
    [InlineData("state key\nperson Pia\n", "unerwartet geantwortet")]
    [InlineData("", "unerwartet geantwortet")]
    public async Task Without_a_key_it_says_why_and_leaves_nothing(string answer, string sentence)
    {
        await using var c = await Computer.StartAsync(keyring: true);
        await using var server = await StandIn.StartAsync(c.Certificate, (200, answer));
        var run = await c.AllowAsync(server.Address);
        Assert.Equal(1, run.Exit);
        Assert.Contains(sentence, run.Output);
        Assert.Empty(c.Snapshot());
        Assert.False(File.Exists(c.Calls + ".keyring"));
        Assert.False(File.Exists(Path.Combine(c.Box, "evil")));
        Clean(c, run.Output);
    }

    [Fact]
    public async Task It_follows_no_redirect_and_shows_no_link_to_another_server()
    {
        await using var c = await Computer.StartAsync();
        await using var other = await StandIn.StartAsync(c.Certificate);
        await using var server = await StandIn.StartAsync(c.Certificate, (307, other.Address + DavPaths.ConnectAsk));
        var asked = await c.AllowAsync(server.Address);
        Assert.Equal(1, asked.Exit);
        Assert.Contains("unerwartet geantwortet", asked.Output);

        server.Start = "to " + other.Address + DavPaths.ConnectStart;
        var started = await c.AllowAsync(server.Address);
        Assert.Contains("mit Fehler 307 geantwortet", started.Output);
        Assert.Empty(other.Asked);

        foreach (var link in new[] { other.Address + "/files/computers/allow?c=0123456789abcdef", server.Address + ".evil.example.net/x", server.Address + "/x\u001b]0;title\u0007$(id)" })
        {
            server.Start = $"device {Device}\nnumber 4821\nlink {link}\nwait 1\n";
            var run = await c.AllowAsync(server.Address);
            Assert.Equal(1, run.Exit);
            Assert.Contains("unerwartet geantwortet", run.Output);
            Assert.DoesNotContain("allow?c=", run.Output);
        }
        Assert.Empty(c.Snapshot());
    }

    [Fact]
    public async Task Interrupted_it_says_so_and_leaves_nothing()
    {
        await using var c = await Computer.StartAsync();
        await using var server = await StandIn.StartAsync(c.Certificate);
        var running = c.AllowAsync(server.Address);
        while (!server.Asked.Any(a => a.StartsWith("POST /clients/connect/ask", StringComparison.Ordinal))) { Assert.False(running.IsCompleted); await Task.Delay(50); }
        foreach (var process in Directory.EnumerateDirectories("/proc").Where(p => int.TryParse(Path.GetFileName(p), out _)))
            try { if (File.ReadAllText(process + "/environ").Contains(c.Box)) Process.Start("/bin/kill", ["-TERM", Path.GetFileName(process)]).WaitForExit(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var run = await running;
        Assert.NotEqual(0, run.Exit);          // the shell around it is stopped too
        Assert.Contains("Abgebrochen. Dieser Computer ist nicht verbunden.", run.Output);
        Assert.Empty(c.Snapshot());
        Clean(c, run.Output);
    }

    [Fact]
    public async Task A_folder_that_may_not_be_written_after_the_key_came_says_what_to_do()
    {
        await using var c = await Computer.StartAsync();
        await using var server = await StandIn.StartAsync(c.Certificate, (200, $"state key\nkey {Fetched}\nname x\nperson Pia\n"));
        Directory.CreateDirectory(c.In(".config"));
        File.WriteAllText(c.In(".config/files-drive"), "");          // where the folder should be
        var run = await c.AllowAsync(server.Address, "");
        Assert.NotEqual(0, run.Exit);
        Assert.Contains("ließ sich nichts speichern", run.Output);
        Assert.Contains("Trenne den neuen Computer in Dateien", run.Output);
        Clean(c, run.Output);
    }

    [Fact]
    public async Task A_word_it_does_not_know_is_not_repeated_and_nothing_is_asked()
    {
        await using var c = await Computer.StartAsync();
        await using var server = await StandIn.StartAsync(c.Certificate);
        var run = await c.AllowAsync(server.Address, "--key " + Fetched);
        Assert.Equal(1, run.Exit);
        Assert.Contains("Einen Schlüssel dort nie einfügen", run.Output);
        Clean(c, run.Output);
        Assert.DoesNotContain(server.Asked, a => a.StartsWith("POST", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Against_the_app_one_press_connects_the_computer()
    {
        await using var c = await Computer.StartAsync();
        var running = c.AllowAsync(c.App, "--name=Werkbank");
        List<string> waiting;
        while ((waiting = await c.H.Kit.Data.QueryAsync("select number from files_computer_requests where name = 'Werkbank'", static r => r.GetString(0), CancellationToken.None)).Count == 0) { Assert.False(running.IsCompleted); await Task.Delay(50); }
        await c.H.Kit.Data.ExecAsync("update files_computer_requests set state = 'allowed', user_id = $1, session_id = (select id from sessions where user_id = $1)", CancellationToken.None, c.H.MemberId);
        var run = await running;
        Assert.True(run.Exit == 0, run.Output);
        Assert.Contains("Gib dort diese Nummer ein: " + waiting.Single(), run.Output);
        Assert.Matches(Regex.Escape(c.App + AllowComputerPage.Route) + "\\?c=[0-9a-f]{16}\n", run.Output);
        Assert.Contains("mit den Dateien von „Files Member“ verbunden", run.Output);
        var key = File.ReadAllText(c.In(".config/files-drive/key")).Trim();
        Assert.StartsWith("bat_", key);
        Assert.DoesNotContain(key, run.Output);
        Assert.DoesNotContain(key, c.Log);

        var sent = await c.SendAsync(c.File_("a.txt", "from the bench"));
        Assert.True(sent.Exit == 0, sent.Output);
        Assert.Equal("from the bench", File.ReadAllText(c.Inbox("a.txt")));
    }
}
