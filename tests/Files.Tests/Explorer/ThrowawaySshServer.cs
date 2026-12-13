using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Files.Tests.Explorer;

/// <summary>
/// A throwaway SSH server in a Docker container for the integration test of the SFTP engine: OpenSSH on 127.0.0.1 only (a free port), a user with a password made up here and now (never a real one, SEC-06), marked with the label <c>agent.chat=files-sftp</c>
/// (C-08), removed with its volume at the end. <see cref="StartAsync"/> answers null when Docker is not there (the tests then skip).
/// </summary>
internal sealed class ThrowawaySshServer : IAsyncDisposable
{
    // pinned, looked up on Docker Hub on 13 Dec 2026 (the newest OpenSSH build of linuxserver)
    public const string Image = "linuxserver/openssh-server:version-10.3_p1-r2";

    public const string User = "tester";

    private readonly string _name;

    public string Password { get; }
    public int Port { get; }
    public string Home => "/config";

    private ThrowawaySshServer(string name, string password, int port) { _name = name; Password = password; Port = port; }

    private static (int Code, string Output) Docker(string args, int seconds = 120)
    {
        try
        {
            var psi = new ProcessStartInfo("docker", args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEndAsync();
            var error = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(seconds * 1000)) { try { p.Kill(true); } catch { } return (-1, "timeout"); }
            return (p.ExitCode, output.Result + error.Result);
        }
        catch (Exception e) { return (-1, e.Message); }
    }

    /// <param name="publicKey">The public key (one line) that may log on without a password, or null.</param>
    public static async Task<ThrowawaySshServer?> StartAsync(string? publicKey = null)
    {
        if (Docker("version --format {{.Server.Version}}", 20).Code != 0) return null;
        if (Docker($"image inspect {Image}", 20).Code != 0 && Docker($"pull {Image}", 300).Code != 0) return null;

        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        var port = FreePort();
        var name = "probe-files-sftp-" + Guid.NewGuid().ToString("N")[..8];
        var env = $"-e PUID=1000 -e PGID=1000 -e USER_NAME={User} -e USER_PASSWORD={password} -e PASSWORD_ACCESS=true -e SUDO_ACCESS=false" + (publicKey is null ? "" : $" -e \"PUBLIC_KEY={publicKey}\"");
        var run = Docker($"run -d --rm --name {name} --label agent.chat=files-sftp -p 127.0.0.1:{port}:2222 {env} -v /config {Image}");
        if (run.Code != 0) return null;
        var server = new ThrowawaySshServer(name, password, port);
        if (await server.WaitAsync())
        {
            // OpenSSH 9.8 and later refuses a source address for a while after a few failed logons or dropped handshakes (PerSourcePenalties): the tests make both on purpose, many times a minute
            Docker($"exec {name} sh -c \"echo 'PerSourcePenalties no' >> /config/sshd/sshd_config && kill -HUP $(cat /config/sshd.pid)\"", 30);
            await Task.Delay(1500);
            if (await server.WaitAsync()) return server;
        }
        await server.DisposeAsync();
        return null;
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        try { return ((IPEndPoint)l.LocalEndpoint).Port; } finally { l.Stop(); }
    }

    /// <summary>Waits until the server sends its SSH banner.</summary>
    private async Task<bool> WaitAsync()
    {
        var until = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < until)
        {
            try
            {
                using var tcp = new TcpClient();
                using var cts = new CancellationTokenSource(2000);
                await tcp.ConnectAsync(IPAddress.Loopback, Port, cts.Token);
                var buffer = new byte[4];
                var n = await tcp.GetStream().ReadAsync(buffer, cts.Token);
                if (n == 4 && buffer[0] == 'S' && buffer[1] == 'S' && buffer[2] == 'H') return true;
            }
            catch { }
            await Task.Delay(500);
        }
        return false;
    }

    public ValueTask DisposeAsync()
    {
        Docker($"rm -f -v {_name}", 60);
        return ValueTask.CompletedTask;
    }
}
