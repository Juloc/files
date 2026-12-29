using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Base.Accounts;
using Base.Data;
using Base.Web.Settings;
using Files.Dav;
using Files.Tests.Explorer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Computers;

/// <summary>
/// <c>clients/linux.sh</c> run for real, as the page's command runs it, against the app on a real https port of this machine. It runs with a made-up home of its own and a PATH of its own, where <c>gio</c>, <c>secret-tool</c> and
/// <c>notify-send</c> are stand-ins that write down what they were asked: the real home and the real keyring are never touched.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed partial class LinuxScriptTests
{
    private sealed class Computer : IAsyncDisposable
    {
        public required ExplorerHost H { get; init; }
        public required string Box { get; init; }
        public required string App { get; init; }
        public string Home => Path.Combine(Box, "home with a space");
        public string Bin => Path.Combine(Box, "bin");
        public string Calls => Path.Combine(Box, "calls");
        public string Key { get; private set; } = "";
        public required X509Certificate2 Certificate { get; init; }
        private string Ca => Path.Combine(Box, "ca.pem");

        public static async Task<Computer> StartAsync(bool keyring = false, bool gvfs = true)
        {
            using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=localhost", ec, HashAlgorithmName.SHA256);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName("localhost");
            request.CertificateExtensions.Add(names.Build());
            var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            var h = await ExplorerHost.StartAsync(configure: b => b.WebHost.UseKestrel(o => o.Listen(IPAddress.Loopback, 0, l => l.UseHttps(certificate))));
            var port = new Uri(h.Kit.App.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()).Port;
            var box = Path.Combine(Path.GetTempPath(), "files-scripttest-" + Guid.NewGuid().ToString("N"));
            var computer = new Computer { H = h, Box = box, App = "https://localhost:" + port, Certificate = certificate };
            h.Kit.App.Services.GetRequiredService<PasskeySite>().Apply("\"" + computer.App + "\"");
            await h.Kit.App.Services.GetRequiredService<SettingsStore>().SetAsync(h.MemberId, "lang", "\"de\"");
            Directory.CreateDirectory(computer.Home);
            Directory.CreateDirectory(computer.Bin);
            File.WriteAllText(computer.Ca, certificate.ExportCertificatePem());
            foreach (var tool in new[] { "sh", "curl", "od", "tr", "sed", "awk", "mktemp", "cat", "chmod", "rm", "mkdir", "rmdir", "dirname", "sort", "tail", "wc", "stty", "sleep", "iconv", "mv", "uname" })
                File.CreateSymbolicLink(Path.Combine(computer.Bin, tool), new[] { "/usr/bin/", "/bin/" }.Select(d => d + tool).First(File.Exists));
            computer.Shim("notify-send", "printf '%s\\n' \"notify-send $*\" >>\"$CALLS\"\n");
            // "mounted" while the file $CALLS.mounted is there; $CALLS.busy keeps it from being ejected
            computer.Shim("gio", "printf '%s\\n' \"gio $*\" >>\"$CALLS\"\nif [ \"$1\" = info ]; then [ -f \"$CALLS.mounted\" ]; exit; fi\nif [ \"$1 $2\" = 'mount -u' ]; then [ -f \"$CALLS.busy\" ] && exit 1; rm -f \"${CALLS:?}.mounted\"; else cat >\"$CALLS.gio-input\"; fi\nexit 0\n");
            if (keyring)
                computer.Shim("secret-tool", "printf '%s\\n' \"secret-tool $*\" >>\"$CALLS\"\ncase $1 in store) cat >\"$CALLS.keyring\" ;; lookup) [ -f \"$CALLS.keyring\" ] && cat \"$CALLS.keyring\" ;; clear) rm -f \"$CALLS.keyring\" ;; esac\n");
            Directory.CreateDirectory(Path.Combine(box, "mounts"));
            if (gvfs) File.WriteAllText(Path.Combine(box, "mounts", "dav.mount"), "");
            computer.Key = await computer.NewKeyAsync();
            return computer;
        }

        public void Shim(string name, string body)
        {
            var path = Path.Combine(Bin, name);
            File.WriteAllText(path, "#!/bin/sh\n" + body);
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        public async Task<string> NewKeyAsync()
        {
            var store = H.Kit.App.Services.GetRequiredService<AccessTokenStore>();
            await using var tx = await SqlTx.BeginAsync(H.Kit.Data, CancellationToken.None);
            var made = await store.CreateAsync(tx, H.MemberId, H.MemberId, "test computer", 30, false, DateTimeOffset.UtcNow, CancellationToken.None, "drive");
            await tx.CommitAsync(CancellationToken.None);
            return made!.Token;
        }

        private ProcessStartInfo Info(string file, params string[] arguments)
        {
            var info = new ProcessStartInfo(file, arguments) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Box };
            info.Environment.Clear();
            info.Environment["HOME"] = Home;
            info.Environment["PATH"] = Bin;
            info.Environment["LANG"] = "de_DE.UTF-8";
            info.Environment["CURL_CA_BUNDLE"] = Ca;
            info.Environment["CALLS"] = Calls;
            info.Environment["FILES_GVFS_MOUNTS"] = Path.Combine(Box, "mounts");
            return info;
        }

        public async Task<(int Exit, string Output)> RunAsync(ProcessStartInfo info, string input = "")
        {
            using var process = Process.Start(info)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await process.WaitForExitAsync(limit.Token);
            var all = await output + await error;
            Assert.DoesNotContain(Key, all);
            return (process.ExitCode, all);
        }

        /// <summary>The line of the page without a key: the script waits until the person allowed it.</summary>
        public Task<(int Exit, string Output)> AllowAsync(string address, string argument = "") => RunAsync(Info("/bin/sh", "-c", ClientScripts.LinuxCommand(address) + " " + argument));

        /// <summary>The line of "Connect with a key", with the key typed when it asks.</summary>
        public Task<(int Exit, string Output)> SetUpAsync(string? key = null, string argument = "", string? address = null) =>
            RunAsync(Info("/bin/sh", "-c", ClientScripts.LinuxCommand(address ?? App, withKey: true) + " " + argument), (key ?? Key) + "\n");

        public Task<(int Exit, string Output)> ShellAsync(string line) => RunAsync(Info("/bin/sh", "-c", line));

        public string In(string relative) => Path.Combine(Home, relative);
        public string Send => In(".local/share/files-drive/send");

        public Task<(int Exit, string Output)> SendAsync(params string[] files) => RunAsync(Info(Send, files));

        public ProcessStartInfo NautilusInfo(string chosen)
        {
            var info = Info(In(".local/share/nautilus/scripts/An Dateien senden"));
            info.Environment["NAUTILUS_SCRIPT_SELECTED_FILE_PATHS"] = chosen;
            return info;
        }

        public string File_(string name, string content)
        {
            var path = Path.Combine(Box, "files", name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            return path;
        }

        public string Inbox(string name) => Path.Combine(H.Mine(H.MemberId), "Eingang", name);

        /// <summary>Everything in the made-up home: folders, and files with what they hold.</summary>
        public List<string> Snapshot() => [.. Directory.EnumerateFileSystemEntries(Home, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
            .Select(p => Path.GetRelativePath(Home, p) + (File.Exists(p) ? "=" + File.ReadAllText(p) : "/")).Order(StringComparer.Ordinal)];

        public string Log => File.Exists(Calls) ? File.ReadAllText(Calls) : "";

        public async ValueTask DisposeAsync()
        {
            await H.DisposeAsync();
            if (Directory.Exists(Box)) Directory.Delete(Box, recursive: true);
        }
    }

    private static string Drive(Computer c) => "davs://files@" + c.App["https://".Length..] + "/dav/";

    [Fact]
    public async Task It_sets_up_twice_and_remove_leaves_nothing()
    {
        await using var c = await Computer.StartAsync();
        Directory.CreateDirectory(c.In(".config/gtk-3.0"));
        File.WriteAllText(c.In(".config/gtk-3.0/bookmarks"), "file:///srv/music Musik\n");
        var before = c.Snapshot();

        var first = await c.SetUpAsync();
        Assert.True(first.Exit == 0, first.Output);
        Assert.Equal("file:///srv/music Musik\n" + Drive(c) + " Dateien\n", File.ReadAllText(c.In(".config/gtk-3.0/bookmarks")));
        Assert.Equal(c.Key + "\n", File.ReadAllText(c.In(".config/files-drive/key")));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(c.In(".config/files-drive/key")));
        Assert.Contains("Name=An Dateien senden", File.ReadAllText(c.In(".local/share/Thunar/sendto/files-drive.desktop")));
        Assert.Contains($"Exec=\"{c.Send}\" %F", File.ReadAllText(c.In(".local/share/Thunar/sendto/files-drive.desktop")));
        Assert.True(File.Exists(c.In(".local/share/nemo/scripts/An Dateien senden")));
        Assert.True(File.Exists(c.In(".config/autostart/files-drive.desktop")));
        Assert.Contains("gio mount " + Drive(c), c.Log);
        Assert.Equal(c.Key + "\n", File.ReadAllText(c.Calls + ".gio-input"));

        var set = c.Snapshot();
        var second = await c.SetUpAsync();
        Assert.True(second.Exit == 0, second.Output);
        Assert.Equal(set, c.Snapshot());

        File.WriteAllText(c.Calls + ".mounted", "");
        var removed = await c.SetUpAsync(argument: "--remove");
        Assert.True(removed.Exit == 0, removed.Output);
        Assert.Equal(before, c.Snapshot());
        Assert.Contains("gio mount -u " + Drive(c), c.Log);
        Assert.DoesNotContain(c.Key, c.Log);
    }

    [Fact]
    public async Task On_an_empty_home_remove_leaves_it_empty_and_a_keyring_holds_the_key()
    {
        await using var c = await Computer.StartAsync(keyring: true);
        var set = await c.SetUpAsync();
        Assert.True(set.Exit == 0, set.Output);
        Assert.False(File.Exists(c.In(".config/files-drive/key")));
        Assert.Equal(c.Key, File.ReadAllText(c.Calls + ".keyring"));
        var sent = await c.SendAsync(c.File_("from the keyring.txt", "x"));
        Assert.True(sent.Exit == 0, sent.Output);
        var removed = await c.SetUpAsync(argument: "--remove");
        Assert.True(removed.Exit == 0, removed.Output);
        Assert.Empty(c.Snapshot());
        Assert.False(File.Exists(c.Calls + ".keyring"));
        Assert.DoesNotContain(c.Key, c.Log);
    }

    [Fact]
    public async Task Files_with_any_name_and_a_big_one_arrive_and_the_key_is_in_no_process_list()
    {
        await using var c = await Computer.StartAsync();
        Assert.Equal(0, (await c.SetUpAsync()).Exit);
        string[] names = ["Zwei Wörter über Öl.txt", "er sagte \"ja\" und 'nein'.txt", "[1] {a,b} $HOME `id` %20 #?&.txt", "-n.txt"];
        var files = names.Select(n => c.File_(n, "body of " + n)).ToArray();
        var big = c.File_("groß.bin", "");
        await using (var stream = File.OpenWrite(big)) stream.SetLength(200L * 1024 * 1024);
        Directory.CreateDirectory(Path.Combine(c.Box, "files", "Ein Ordner"));

        var seen = new List<string>();
        var curls = 0;
        using var done = new CancellationTokenSource();
        var watching = Task.Run(() =>
        {
            while (!done.IsCancellationRequested)
            {
                foreach (var process in Directory.EnumerateDirectories("/proc"))
                {
                    if (!int.TryParse(Path.GetFileName(process), out _)) continue;
                    try
                    {
                        var line = File.ReadAllText(process + "/cmdline");
                        if (line.Contains("/dav/inbox/")) curls++;
                        if (line.Contains(c.Key) || (line.Contains("/dav/inbox/") && File.ReadAllText(process + "/environ").Contains(c.Key))) seen.Add(line);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }          // the process is gone, or another's
                }
            }
        });
        var sent = await c.SendAsync([.. files, Path.Combine(c.Box, "files", "Ein Ordner"), big]);
        done.Cancel();
        await watching;

        Assert.Equal(1, sent.Exit);          // the folder was refused, everything else went
        Assert.Contains("„Ein Ordner“ ist ein Ordner.", sent.Output);
        Assert.Contains("Gesendet: 5 Dateien", sent.Output);
        foreach (var name in names) Assert.Equal("body of " + name, File.ReadAllText(c.Inbox(name)));
        Assert.Equal(200L * 1024 * 1024, new FileInfo(c.Inbox("groß.bin")).Length);
        Assert.True(curls > 0, "no upload was seen in the process list");
        Assert.Empty(seen);
        Assert.Contains("int:value:", c.Log);          // the progress of the big one
        Assert.DoesNotContain(c.Key, c.Log);

        // as Nautilus and Nemo call it: the chosen paths, one a line
        var again = await c.RunAsync(c.NautilusInfo(files[0] + "\n" + files[1] + "\n"));
        Assert.True(again.Exit == 0, again.Output);
        Assert.True(File.Exists(c.Inbox("Zwei Wörter über Öl (2).txt")));
        Assert.True(File.Exists(c.Inbox("er sagte \"ja\" und 'nein' (2).txt")));
    }

    [Fact]
    public async Task A_wrong_key_changes_nothing_and_an_ended_one_is_said()
    {
        await using var c = await Computer.StartAsync();
        var wrong = await c.SetUpAsync("made-up-wrong-key");
        Assert.Equal(1, wrong.Exit);
        Assert.Contains("Der Schlüssel stimmt nicht", wrong.Output);
        Assert.Empty(c.Snapshot());
        var odd = await c.SetUpAsync("\"; rm -rf / #");
        Assert.Contains("Das ist kein Schlüssel.", odd.Output);

        Assert.Equal(0, (await c.SetUpAsync()).Exit);
        await c.H.Kit.Data.ExecAsync("update access_tokens set revoked_at = now()", CancellationToken.None);
        var sent = await c.SendAsync(c.File_("a.txt", "x"));
        Assert.Equal(1, sent.Exit);
        Assert.Contains("gilt nicht mehr", sent.Output);
        Assert.False(File.Exists(c.Inbox("a.txt")));
    }

    [Fact]
    public async Task Without_gvfs_it_says_what_is_missing_and_sends_all_the_same()
    {
        await using var c = await Computer.StartAsync(gvfs: false);
        var set = await c.SetUpAsync();
        Assert.True(set.Exit == 0, set.Output);
        Assert.Contains("gvfs-backends", set.Output);
        Assert.False(File.Exists(c.In(".config/gtk-3.0/bookmarks")));
        Assert.False(File.Exists(c.In(".config/autostart/files-drive.desktop")));
        Assert.Equal(0, (await c.SendAsync(c.File_("a.txt", "x"))).Exit);
        Assert.True(File.Exists(c.Inbox("a.txt")));
        Assert.Equal(0, (await c.SetUpAsync(argument: "--remove")).Exit);
        Assert.Empty(c.Snapshot());
    }

    [Fact]
    public async Task The_command_itself_ends_with_a_clear_sentence_and_takes_wget_when_curl_is_missing()
    {
        await using var c = await Computer.StartAsync();
        var away = await c.SetUpAsync(address: "https://localhost:1");
        Assert.Equal(1, away.Exit);
        Assert.Contains("Den Schlüssel hier NICHT einfügen", away.Output);
        Assert.Empty(c.Snapshot());

        // only wget: it brings the script, the script says that curl is needed, and again not to paste the key
        using var http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator });
        File.WriteAllText(c.Calls + ".script", await http.GetStringAsync(c.App + "/clients/linux.sh"));
        File.Delete(Path.Combine(c.Bin, "curl"));
        c.Shim("wget", "cat \"$CALLS.script\"\n");
        var without = await c.SetUpAsync();
        Assert.Equal(1, without.Exit);
        Assert.Contains("curl fehlt", without.Output);
        Assert.Contains("Den Schlüssel hier nicht einfügen", without.Output);
        // half a script does nothing
        var whole = File.ReadAllText(c.Calls + ".script");
        File.WriteAllText(c.Calls + ".script", whole[..(whole.Length / 2)]);
        var half = await c.SetUpAsync();
        Assert.NotEqual(0, half.Exit);
        Assert.Empty(c.Snapshot());
    }

    [Fact]
    public async Task A_former_address_is_cleared_away_and_what_cannot_be_is_said()
    {
        await using var c = await Computer.StartAsync(keyring: true);
        Assert.Equal(0, (await c.SetUpAsync()).Exit);
        // as if this computer had been set up with another address before
        const string Former = "https://old.example.com";
        File.WriteAllText(c.In(".config/files-drive/address"), Former + "\n");
        File.AppendAllText(c.In(".config/gtk-3.0/bookmarks"), "davs://files@old.example.com/dav/ Dateien\n");
        var again = await c.SetUpAsync();
        Assert.True(again.Exit == 0, again.Output);
        Assert.Equal(c.App + "\n", File.ReadAllText(c.In(".config/files-drive/address")));
        Assert.DoesNotContain("old.example.com", File.ReadAllText(c.In(".config/gtk-3.0/bookmarks")));
        Assert.Contains("secret-tool clear files-drive " + Former, c.Log);

        File.WriteAllText(c.Calls + ".mounted", "");
        File.WriteAllText(c.Calls + ".busy", "");
        var removed = await c.SetUpAsync(argument: "--remove");
        Assert.Equal(1, removed.Exit);
        Assert.Contains("ist noch verbunden", removed.Output);
        Assert.DoesNotContain("Alles von Dateien ist von diesem Computer entfernt", removed.Output);
    }

    [Fact]
    public async Task A_script_of_the_persons_own_with_the_same_name_is_never_touched()
    {
        await using var c = await Computer.StartAsync();
        var mine = c.In(".local/share/nautilus/scripts/An Dateien senden");
        Directory.CreateDirectory(Path.GetDirectoryName(mine)!);
        File.WriteAllText(mine, "#!/bin/sh\necho mine\n");
        var set = await c.SetUpAsync();
        Assert.True(set.Exit == 0, set.Output);
        Assert.Contains("eigene Skripte", set.Output);
        Assert.Equal("#!/bin/sh\necho mine\n", File.ReadAllText(mine));
        Assert.Contains("# files-drive-made", File.ReadAllText(c.In(".local/share/nemo/scripts/An Dateien senden")));
        Assert.Equal(0, (await c.SetUpAsync(argument: "--remove")).Exit);
        Assert.Equal("#!/bin/sh\necho mine\n", File.ReadAllText(mine));
        Assert.False(File.Exists(c.In(".local/share/nemo/scripts/An Dateien senden")));
    }

    [Fact]
    public async Task A_refusing_keyring_is_said_and_odd_names_and_unclear_selections_are_refused()
    {
        await using var c = await Computer.StartAsync();
        c.Shim("secret-tool", "exit 1\n");
        var set = await c.SetUpAsync();
        Assert.True(set.Exit == 0, set.Output);
        Assert.Contains("liegt in der geschützten Datei", set.Output);

        // a name in an old character encoding (made by the shell: .NET cannot write such a name), and one that begins like an option
        var folder = Path.Combine(c.Box, "odd");
        Directory.CreateDirectory(folder);
        var odd = await c.ShellAsync($"printf x > \"{folder}/$(printf 'b\\377.txt')\"; printf y > '{folder}/--help'; '{c.Send}' '{folder}'/b* '{folder}/--help'");
        Assert.Equal(1, odd.Exit);
        Assert.Contains("kein gültiges UTF-8", odd.Output);
        Assert.Contains("notify-send -a Files -i document-send -- Gesendet --help", c.Log);

        // a line break in a name would make a second path out of it: nothing of the selection goes
        // the runtime cannot take that name away again, the shell can
        await c.ShellAsync($"cd '{folder}' && for f in b*; do mv \"$f\" plain; done");
        var real = c.File_("real.txt", "private");
        var cut = c.File_("cut", "x");
        var unclear = c.NautilusInfo(cut + "\n" + real + "\n");
        unclear.ArgumentList.Add("cut\n" + real);
        var refused = await c.RunAsync(unclear);
        Assert.Equal(1, refused.Exit);
        Assert.Contains("nicht eindeutig", refused.Output);
        var missing = await c.RunAsync(c.NautilusInfo(real + "\n/no/such/file\n"));
        Assert.Contains("nicht eindeutig", missing.Output);
        Assert.False(File.Exists(c.Inbox("real.txt")));
        Assert.False(File.Exists(c.Inbox("cut")));
    }
}
