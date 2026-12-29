using Base.Accounts;
using Base.Service;
using Base.Web;

namespace Files.Dav;

/// <summary>The door of the drive (docs/DRIVE.md): WebDAV under <c>/dav</c>, opened only by a key of the scope <c>drive</c> (base decision 1088). Every method is a line of the base's one list of raw doors.</summary>
public static class DavPaths
{
    public const string Scope = "drive";

    public const string Root = "/dav", Rest = "/dav/{**path}";

    /// <summary>"Send to": a file put here lands in the person's inbox folder. No folder of the drive.</summary>
    public const string Inbox = "/dav/inbox/{name}";

    /// <summary>The script that sets a Linux computer up; it holds no secret, only the app's address.</summary>
    public const string LinuxScript = "/clients/linux.sh";

    /// <summary>Connecting with one tap: a computer starts a request, then asks how far it is and fetches its key once (<c>Service/Computers</c>).</summary>
    public const string ConnectStart = "/clients/connect", ConnectAsk = "/clients/connect/ask";

    /// <summary>One key has this many calls a minute at the door (base answers 429 beyond it).</summary>
    public const int CallsPerMinute = 1200;

    public static readonly string[] Methods = ["OPTIONS", "PROPFIND", "PROPPATCH", "GET", "HEAD", "PUT", "MKCOL", "DELETE", "MOVE", "COPY", "LOCK", "UNLOCK"];

    /// <summary>The kind of key. The right it needs is the one that reads the files: a session's, since every signed-in person uses the explorer (decision 14).</summary>
    public static readonly TokenScope Key = new(Scope, "files.drive_key", SelfService: true, Permissions.Session) { CallsPerMinute = CallsPerMinute };

    public static readonly IReadOnlyList<RawDoor> RawDoors =
    [
        .. new[] { Root, Rest }.SelectMany(path => Methods.Select(m => new RawDoor(m, path, DoorProof.ScopedKey, Scope))),
        new RawDoor("PUT", Inbox, DoorProof.ScopedKey, Scope),
        new RawDoor("GET", LinuxScript, DoorProof.None),
        new RawDoor("POST", ConnectStart, DoorProof.None),
        new RawDoor("POST", ConnectAsk, DoorProof.Code),          // the secret the computer got at the start; it gives the key once
    ];
}

/// <summary>What one request of the drive may cost: the largest answer of a listing, how long an XML body may take, how many listings a person has at once.</summary>
public sealed record DavLimits
{
    public long MaxAnswer { get; init; } = 64 * 1024 * 1024;

    public TimeSpan BodyTimeout { get; init; } = TimeSpan.FromSeconds(10);

    public int ListingsAtOnce { get; init; } = 3;
}
