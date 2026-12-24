namespace Files.Explorer;

/// <summary>
/// A place the explorer shows besides the shared folder: the files of a host (SSH user over SFTP) or, where the host's agent allows it, of the same host as root. <see cref="Id"/> is the id the explorer carries in its addresses (for a host
/// place the id of the connection, for its root place the id of the host, as in the old JulOS; the shared folder is <see cref="FilePlaces.SharedId"/>). <see cref="Root"/>: the place works as root through the agent, so every READ of a file needs a
/// confirmation too and the page marks it (decision 3). The list itself is never confirmed. <see cref="Nas"/>: the machine is the family NAS (its address is the one the NAS app reports, decision 71); set by <c>NasPlaces</c>, never by a machine part. <see cref="Asleep"/>: the NAS app last said it sleeps (set with it; the start page says so). <see cref="Access"/>: what the person lets Files do at a machine (decision 139), <see cref="Reads"/> or <see cref="Writes"/>; null where there is nothing to choose (the own places, Drive, a machine nobody signed in to yet).
/// </summary>
public sealed record FilePlace(string Id, string Name, bool Root = false, string? Sub = null, bool Nas = false, bool Asleep = false, string? Access = null)
{
    /// <summary>The words of <see cref="Access"/>.</summary>
    public const string Reads = "read", Writes = "write";
}

/// <summary>
/// What a person typed to log on to a machine for this opening (decision 69): the user name and the password, and whether Files may remember them (<see cref="Remember"/>: the JulOS vault with JulOS, a sealed column without it). Never logged, never shown again;
/// <see cref="ToString"/> hides everything. A null <see cref="Login"/> or <see cref="Password"/> means "not typed": the remembered ones are used.
/// <see cref="Address"/> is the address of a JulOS host whose name is not found (decision 137); it counts only together with a typed password, so a remembered one is never sent to a new address.
/// </summary>
public sealed record PlaceLogon(string? Login, string? Password, bool Remember, string? Address = null, bool? ReadOnly = null)
{
    public override string ToString() => nameof(PlaceLogon) + " { hidden }";
}

/// <summary>
/// Why a place cannot be opened or used, as a short code the page has a text for: <c>login_required</c> (no remembered logon and no login known: the page asks for user name, password and "remember"), <c>password_required</c> (the login is known, the password is missing or no longer works),
/// <c>host_key_changed</c> (a different key than the saved one; a first key is trusted on first use, decision 70, and <c>host_key_new</c> is no longer raised), <c>logon_failed</c>, <c>unreachable</c>, <c>timeout</c>, <c>sftp_unavailable</c>,
/// <c>too_many_sessions</c>, <c>drive_connect</c> (Google Drive is not connected or the grant ended, decision 78), <c>root_off</c>, <c>root_not_permitted</c>, <c>root_offline</c>, <c>root_outdated</c>, <c>root_paused</c>, <c>root_helper</c>, <c>target_not_allowed</c>, <c>connection_not_found</c>. Never a password or a path in the message.
/// </summary>
public sealed class PlaceProblem(string code, string message, IReadOnlyDictionary<string, string>? detail = null) : Exception(message)
{
    public string Code { get; } = code;

    /// <summary>For <c>host_key_changed</c>: <c>key</c> (the id the person confirms, passed back as <c>acceptHostKey</c>), <c>fingerprint</c>, <c>algorithm</c> and, for a changed key, <c>known</c> (the fingerprint known so far). Nothing else; never a secret.</summary>
    public IReadOnlyDictionary<string, string>? Detail { get; } = detail;
}

/// <summary>
/// THE SEAM between the explorer (services, pages, doors, limits, history) and the machines (step 6 and 7: connections, SSH.NET, the agent link). The explorer never opens an SSH session or talks to an agent itself; it asks this, per person.
/// What an implementation takes over from the old JulOS: the SSH logon with the login of the host (or the connection's own), the host key check (trust on first use, a changed key must be confirmed; decision 70), the pool of sessions (60 s idle, at most four per person: a lease that is
/// disposed goes back to the pool), and for the root places the keys of the old FILES.md (agent online and 0.8.0 or later, level "full", pause off, the word <c>files-root</c>), checked again on EVERY <see cref="OpenAsync"/> and in the session's calls. Every method
/// belongs to ONE person: a person sees and opens only the places of their own connections and of the hosts they may use.
/// </summary>
public interface IHostFiles
{
    /// <summary>The places of this person: the hosts with an SSH connection and the root places that exist at this moment. May be slow (it can read the agent's state); the page asks once.</summary>
    Task<IReadOnlyList<FilePlace>> PlacesAsync(Guid userId, CancellationToken ct);

    /// <summary>
    /// Opens (or takes from the pool) a session at the place and says which place it is (its name goes into the history); the caller disposes the session. <paramref name="logon"/> is what the person typed for this opening (null: nothing typed; the remembered logon is used); <paramref name="acceptHostKey"/> is the id of the key the person
    /// confirmed. Throws <see cref="PlaceProblem"/> with a code of the list above.
    /// </summary>
    Task<OpenedPlace> OpenAsync(Guid userId, string placeId, PlaceLogon? logon, string? acceptHostKey, CancellationToken ct);

    /// <summary>
    /// OPTIONAL: what the start page may say about a place as a drive (decision 24): free and total bytes and one free line ("2 drives, RAID 1"). The default knows nothing, so a machine part adds it when it can (a Synology or an agent later); the page shows
    /// only what is given. Must not open a password or host key question: a place that cannot be asked quietly answers null.
    /// </summary>
    Task<PlaceUsage?> UsageAsync(Guid userId, string placeId, CancellationToken ct) => Task.FromResult<PlaceUsage?>(null);
}

/// <summary>What a place can tell about its storage: any part may be missing. <see cref="Line"/> is one short free text (never a secret).</summary>
public sealed record PlaceUsage(long? FreeBytes, long? TotalBytes, string? Line);

/// <summary>A place opened: which one it is and its session.</summary>
public sealed record OpenedPlace(FilePlace Place, IFileSession Session);

/// <summary>The default while no machine part is built: no host place at all, only the shared folder.</summary>
public sealed class NoHostFiles : IHostFiles
{
    public Task<IReadOnlyList<FilePlace>> PlacesAsync(Guid userId, CancellationToken ct) => Task.FromResult<IReadOnlyList<FilePlace>>([]);

    public Task<OpenedPlace> OpenAsync(Guid userId, string placeId, PlaceLogon? logon, string? acceptHostKey, CancellationToken ct) =>
        throw new PlaceProblem("connection_not_found", "No such place.");
}

public static class FilePlaces
{
    /// <summary>The id of the folder every signed-in person shares (the app's own storage, decision 15).</summary>
    public const string SharedId = "shared";

    /// <summary>The id of a person's own folder: whoever asks gets THEIR folder, derived from their id on the server (decision 15).</summary>
    public const string MineId = "mine";

    /// <summary>Google Drive (decision 78): each account a person connected is a place of its own, <c>drive-</c> and the number of the connection (decision 128), read only. The bare word is the account that is there when nobody names one, for opening only: lists, releases and
    /// tickets always carry the full id.</summary>
    public const string DriveId = "drive";

    public static bool IsDrive(string? id) => id is not null && (id == DriveId || id.StartsWith(DriveId + "-", StringComparison.Ordinal));

    public static string DriveOf(Guid account) => DriveId + "-" + account.ToString("N");

    /// <summary>The number of the connection a Drive place names; null for the bare word and for anything else.</summary>
    public static Guid? DriveAccount(string? id) => id is { Length: 38 } && IsDrive(id) && Guid.TryParseExact(id[6..], "N", out var account) ? account : null;

    /// <summary>A place nothing is ever written to, whatever the switch "Write files" says.</summary>
    public static bool IsReadOnly(string? id) => IsDrive(id);

    /// <summary>The app's own places (not a machine): writable without the switch "Write files", searchable, one class behind them (<see cref="LocalFiles"/>).</summary>
    public static bool IsLocal(string? id) => id is MineId or SharedId;

    /// <summary>The key of the text that names a local place (the name of a machine is data and written as it is); null for a machine.</summary>
    /// <summary>
    /// The key of the text around <see cref="FilePlace.Sub"/> (the data: the system of a JulOS host, or the address of an own machine): <c>files.sub_julos</c> ("Rechner aus JulOS · {0}") for a JulOS host (its id starts with <c>h-</c>), <c>files.sub_julos_plain</c> (no data) when
    /// a JulOS host has no <see cref="FilePlace.Sub"/>, <c>files.sub_own</c> ("Rechner · {0}") for an own machine; null for the own places and for a place without a fact.
    /// </summary>
    public static string? SubKey(FilePlace place) => IsLocal(place.Id) ? null
        : place.Id.StartsWith("h-", StringComparison.Ordinal) ? (string.IsNullOrEmpty(place.Sub) ? "files.sub_julos_plain" : "files.sub_julos")
        : string.IsNullOrEmpty(place.Sub) ? null : "files.sub_own";

    public static string? NameKey(string? id) => id switch { MineId => "files.place_mine", SharedId => "files.place_shared", _ => null };
}

/// <summary>
/// The folders of the app's own storage under <c>BASE_DATA</c>: <c>shared</c> for everybody and <c>people/&lt;userId&gt;</c> for one person (made on first use). The person's folder is derived from the id of the CALLER and from nothing else, so no request
/// can name another person's folder (decision 15); the id is a <see cref="Guid"/>, so it can hold no path.
/// </summary>
public sealed class LocalRoots(string dataDirectory)
{
    /// <summary>The data folder: the start page asks the file system that holds it for its free and total space.</summary>
    public string DataDirectory => dataDirectory;

    private readonly string _shared = Path.Combine(dataDirectory, "shared"), _people = Path.Combine(dataDirectory, "people");

    public FileBrowser Shared { get; } = Make(Path.Combine(dataDirectory, "shared"));

    private static FileBrowser Make(string folder) { Directory.CreateDirectory(folder); return new FileBrowser(folder); }

    /// <summary>The folder of an own place on disk WITHOUT making it: <c>shared</c>, or <c>people/&lt;userId&gt;</c> for "mine" (decision 65).</summary>
    public string FolderOf(string place, Guid userId) => place == FilePlaces.SharedId ? _shared : Path.Combine(_people, userId.ToString("N"));

    /// <summary>
    /// Removes the leftover temporary files (<c>.files-*.part</c>) older than a day from Shared and from every person's folder (decision 15: a listing hides them, so nobody else would ever remove them). The number removed.
    /// </summary>
    public int SweepTemp(DateTimeOffset now, CancellationToken ct)
    {
        var cutoff = (now - TempKeep).UtcDateTime;
        var n = Shared.SweepTemp(cutoff);
        if (!Directory.Exists(_people)) return n;
        foreach (var dir in Directory.EnumerateDirectories(_people))
        {
            ct.ThrowIfCancellationRequested();
            n += new FileBrowser(dir).SweepTemp(cutoff);
        }
        return n;
    }

    public static readonly TimeSpan TempKeep = TimeSpan.FromDays(1);

    /// <summary>The folder of this person, made when it is not there yet.</summary>
    public FileBrowser Mine(Guid userId) => Make(Path.Combine(_people, userId.ToString("N")));
}
