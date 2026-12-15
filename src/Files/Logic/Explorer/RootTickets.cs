using System.Security.Cryptography;
using System.Text;

namespace Files.Explorer;

/// <summary>
/// The one-time permission to READ a file of a root place (decision 3): the old JulOS asked for a prepared confirmation before every read as root (download, text, preview). Here the press of the question (AUTH-15) and the line "started" of the history are in
/// the service that issues it, and what comes out is this ticket: 60 seconds, ONCE, bound to the person, the place, the action and the exact path; only its SHA-256 stays in memory. A ticket of another person, another path or another action, a second use and an
/// expiry are refused (a refused ticket is used up). At most 20 open per person.
/// </summary>
public sealed class RootTickets(TimeProvider time)
{
    public const int MaxPerUser = 20;
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    private sealed record Pending(Guid UserId, string Canon, DateTimeOffset Expires);

    private readonly Dictionary<string, Pending> _pending = [];
    private readonly Lock _gate = new();

    /// <summary>The exact request as one text; paths and ids never hold a control character, so the separator is safe.</summary>
    public static string Canon(string place, string action, string path) => string.Join('\u001f', place, action, path);

    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>Issues a ticket; null when the person already has too many open.</summary>
    public string? Issue(Guid userId, string canon)
    {
        var now = time.GetUtcNow();
        lock (_gate)
        {
            foreach (var (k, p) in _pending.ToList()) if (p.Expires <= now) _pending.Remove(k);
            if (_pending.Values.Count(p => p.UserId == userId) >= MaxPerUser) return null;
            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
            _pending[Hash(token)] = new Pending(userId, canon, now + Lifetime);
            return token;
        }
    }

    /// <summary>Redeems a ticket: true once for exactly the request it was issued for.</summary>
    public bool Take(Guid userId, string? token, string canon)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 100) return false;
        var key = Hash(token);
        lock (_gate)
        {
            if (!_pending.Remove(key, out var p)) return false;
            return p.Expires > time.GetUtcNow() && p.UserId == userId && p.Canon == canon;
        }
    }
}
