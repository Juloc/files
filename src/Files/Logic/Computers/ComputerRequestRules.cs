using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Base.Accounts;
using Base.Ui;
using Base.Web.Net;

namespace Files.Computers;

/// <summary>How far a request is, as it is stored.</summary>
public enum ComputerRequestState { Waiting, Allowed, Denied, Used }

/// <summary>What the computer is told when it asks. <see cref="Key"/> comes once, with the key.</summary>
public enum ComputerAnswer { Waiting, Slower, Denied, Expired, Used, Key }

/// <summary>Where a request comes from, as seen from the person who looks at it.</summary>
public enum CameFrom { YourNetwork, PrivateNetwork, Elsewhere, Unknown }

/// <summary>
/// The rules of connecting a computer with one tap (docs/DRIVE.md), after RFC 8628: what a request holds, how long it lives, who may start how many, what the computer is told. Pure: no database, no clock of its own.
/// The random values and the hash are the base's own (<see cref="SessionTokens"/>) and .NET's.
/// </summary>
public static class ComputerRequestRules
{
    /// <summary>A request ends after this long, allowed or not.</summary>
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(10);

    /// <summary>A row is deleted when it is this old (it is also what the limit per address is counted from).</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromHours(1);

    /// <summary>One address starts at most this many requests within <see cref="Life"/>.</summary>
    public const int PerAddress = 5;

    /// <summary>At most this many requests are open at once, of all addresses together.</summary>
    public const int OpenAtMost = 50;

    /// <summary>The computer waits this many seconds between two questions; one that comes sooner than <see cref="TooSoon"/> after the last is told "slower" and nothing else.</summary>
    public const int WaitSeconds = 3;

    public static readonly TimeSpan TooSoon = TimeSpan.FromSeconds(2);

    public const int NameLength = 40;

    /// <summary>What a computer without a usable name is called.</summary>
    public const string NoName = "Computer";

    /// <summary>The secret of the computer: 256 random bits. Only the computer has it; stored is its hash.</summary>
    public static string NewDevice() => SessionTokens.New();

    /// <summary>What finds the request in a link: 64 random bits in small hex digits, so it can also be typed. It opens the card, never the key; stored is its hash.</summary>
    public static string NewCode() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    /// <summary>The number on both screens: only for comparing, no secret.</summary>
    public static string NewNumber() => RandomNumberGenerator.GetInt32(10_000).ToString("D4", CultureInfo.InvariantCulture);

    public static string Hash(string secret) => SessionTokens.Hash(secret);

    /// <summary>Whether a text of an address can be a code at all.</summary>
    public static bool IsCode(string? text) => text is { Length: 16 } && text.All(char.IsAsciiHexDigitLower);

    /// <summary>What the computer is told. A used request says so for as long as its row is there: whoever holds the computer's secret and did not get the key must hear that somebody did.</summary>
    public static ComputerAnswer Answer(ComputerRequestState state, DateTimeOffset now, DateTimeOffset ends, DateTimeOffset? asked) =>
        state == ComputerRequestState.Used ? ComputerAnswer.Used
        : now >= ends ? ComputerAnswer.Expired
        : state == ComputerRequestState.Denied ? ComputerAnswer.Denied
        : asked is { } last && now - last < TooSoon ? ComputerAnswer.Slower
        : state == ComputerRequestState.Allowed ? ComputerAnswer.Key
        : ComputerAnswer.Waiting;

    /// <summary>
    /// The name a computer gives itself, as it may stand on the card: letters and digits of any script, space, dash, underscore, dot and apostrophe, at most <see cref="NameLength"/>. Everything else (quotes, control characters, marks that turn the
    /// writing direction) becomes one space, so a name can neither leave its quotes nor pass for a sentence of the page.
    /// </summary>
    public static string CleanName(string? raw)
    {
        var clean = new StringBuilder();
        var (length, letter, gap) = (0, false, false);
        foreach (var rune in (raw ?? "").EnumerateRunes())
        {
            // a mark (the dots of a decomposed "ü") belongs to the letter before it, one of them
            var mark = letter && Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
            letter = Rune.IsLetter(rune);
            if (!mark && !letter && !Rune.IsDigit(rune) && rune.Value is not ('-' or '_' or '.' or '\'' or '’')) { gap = length > 0; continue; }
            if (length + (gap ? 2 : 1) > NameLength) break;
            if (gap) { clean.Append(' '); length++; }
            clean.Append(rune.ToString());
            length++;
            gap = false;
        }
        return length == 0 ? NoName : clean.ToString();
    }

    /// <summary>A text as one line of an answer: no line break and nothing a terminal would obey.</summary>
    public static string OneLine(string text) =>
        string.Concat(text.EnumerateRunes().Select(static r => Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ? " " : r.ToString())).Trim();

    /// <summary>
    /// The address of a request when it is surely the caller's own, else null: not this machine (a proxy beside the app), not the gateway of this machine and not Docker's own range (both stand for everybody who comes from outside when an address was
    /// rewritten on the way), and not when forwarded headers were left unread (<paramref name="unread"/>: a proxy nobody told the app about). A null is shown as "unknown" and never counts as the person's own network.
    /// </summary>
    public static string? OwnAddress(string? ip, bool unread, IReadOnlyCollection<IPAddress> gateways)
    {
        if (unread || !IPAddress.TryParse(ip, out var a) || IPAddress.IsLoopback(a) || a.IsIPv6LinkLocal || gateways.Contains(a)) return null;
        var b = a.GetAddressBytes();
        if (b.Length == 4 && b[0] == 172 && b[1] is >= 16 and <= 31) return null;
        return a.ToString();
    }

    /// <summary>
    /// Where a request comes from, for a person at <paramref name="yours"/> (both as <see cref="OwnAddress"/> gives them). The same network: the same public address or IPv6 /64 (a line at home has one), or two private IPv4 addresses that share the first three numbers.
    /// </summary>
    public static CameFrom From(string? theirs, string? yours)
    {
        if (!IPAddress.TryParse(theirs, out var a)) return CameFrom.Unknown;
        if (IPAddress.TryParse(yours, out var b) && SameNetwork(a, b)) return CameFrom.YourNetwork;
        return Outbound.IsPrivate(a) ? CameFrom.PrivateNetwork : CameFrom.Elsewhere;
    }

    /// <summary>
    /// Whether "Allow" needs the number typed: for every request that is not surely from the person's own network. A link alone, sent by a stranger, then opens nothing: the person has to read the number on the computer in front of them.
    /// </summary>
    public static bool NeedsNumber(CameFrom from) => from != CameFrom.YourNetwork;

    /// <summary>Whether what was typed is the number (blanks are let through).</summary>
    public static bool IsNumber(string? typed, string number) => string.Concat((typed ?? "").Where(static c => !char.IsWhiteSpace(c))) == number;

    private static bool SameNetwork(IPAddress a, IPAddress b)
    {
        if (ClientAddress.Key(a) == ClientAddress.Key(b)) return true;
        return a.AddressFamily == AddressFamily.InterNetwork && b.AddressFamily == AddressFamily.InterNetwork && Outbound.IsPrivate(a) && a.GetAddressBytes().AsSpan(0, 3).SequenceEqual(b.GetAddressBytes().AsSpan(0, 3));
    }

    /// <summary>
    /// The link as a QR code for a terminal, two rows of modules in one line: each digit is a pair, 1 the upper one is dark, 2 the lower one, 3 both, 0 none. The script draws them. Empty when the link is too long for a small code.
    /// </summary>
    public static IReadOnlyList<string> QrLines(string link)
    {
        if (link.Length > 150) return [];
        var m = Qr.Matrix(link);
        const int Border = 2;
        var size = m.Length + 2 * Border;
        bool Dark(int y, int x) => y >= Border && x >= Border && y < size - Border && x < size - Border && m[y - Border][x - Border];
        return [.. Enumerable.Range(0, (size + 1) / 2).Select(line => string.Concat(Enumerable.Range(0, size).Select(x => (char)('0' + (Dark(2 * line, x) ? 1 : 0) + (Dark(2 * line + 1, x) ? 2 : 0)))))];
    }
}
