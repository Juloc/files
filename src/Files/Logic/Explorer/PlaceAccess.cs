using System.Collections.Concurrent;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Files.Explorer;

/// <summary>
/// What every service of the explorer shares: the places of a person ("My files", the shared folder and what <see cref="IHostFiles"/> offers), opening one, the rate limits per person and minute, the streams that may be open at once, and the history in its two forms
/// (the line "started" before a change, fail-closed; the result after). The services decide WHAT may happen; this only gives them the places and writes the lines.
/// </summary>
public sealed class PlaceAccess(IHostFiles hosts, LocalRoots roots, FilesSettings settings, FileAudit audit, RateLimit limits, Links.LinkEnder links, Files.Drive.DrivePlace drive, Files.Nas.NasPlaces nas, AiReleases releases, DiskReserve reserve, ILogger<PlaceAccess> log)
{
    public const string MineName = "My files", SharedName = "Shared";
    public const int MaxStreams = 3;

    private static readonly FilePlace MinePlace = new(FilePlaces.MineId, MineName), SharedPlace = new(FilePlaces.SharedId, SharedName);
    private readonly Dictionary<(Guid User, string Kind), int> _streams = [];

    public FilesSettings Settings => settings;

    /// <summary>The own places only (My files, Shared): no machine is asked.</summary>
    public static IReadOnlyList<FilePlace> OwnPlaces { get; } = [MinePlace, SharedPlace];

    /// <summary>The places of this person: their own files, the shared folder, their Google Drive once connected (decision 78), then the machines.</summary>
    public async Task<IReadOnlyList<FilePlace>> PlacesAsync(Guid userId, CancellationToken ct)
    {
        var list = new List<FilePlace> { MinePlace, SharedPlace };
        list.AddRange(await drive.PlacesAsync(userId, ct));
        list.AddRange(await hosts.PlacesAsync(userId, ct));
        return list;
    }

    /// <summary>
    /// Opens a place for who asks: the person's own, the shared folder, their Google Drive, a machine. EVERY opening with a caller comes through here, so a drive key reaches My files and Shared and nothing else, whatever service a door calls with it.
    /// </summary>
    public async Task<OpenedPlace> OpenAsync(Caller caller, string? placeId, PlaceLogon? logon, string? acceptHostKey, CancellationToken ct, bool carry = true)
    {
        // no machine, no NAS, no Google Drive for a drive key
        if (ByDriveKey(caller) && (!FilePlaces.IsLocal(placeId) || logon is not null || !string.IsNullOrEmpty(acceptHostKey))) throw new PlaceProblem("connection_not_found", "No such place.");
        return await OpenOnBehalfAsync(caller.UserId, placeId, logon, acceptHostKey, ct, carry);
    }

    /// <summary>
    /// The same for a door that has NO caller: a stranger with a share link (opened as its maker), a connected app with its ticket or slot. A service with a caller uses <see cref="OpenAsync"/> (a test keeps the list of who uses this).
    /// Throws <see cref="PlaceProblem"/> (a code the page has a text for); an id nobody has is <c>connection_not_found</c>.
    /// </summary>
    public async Task<OpenedPlace> OpenOnBehalfAsync(Guid userId, string? placeId, PlaceLogon? logon, string? acceptHostKey, CancellationToken ct, bool carry = true)
    {
        if (string.IsNullOrEmpty(placeId) || placeId.Length > 64) throw new PlaceProblem("connection_not_found", "No such place.");
        // the folder of "mine" comes from the caller's id and nothing else (decision 15)
        if (placeId == FilePlaces.MineId) return new OpenedPlace(MinePlace, new LocalFiles(roots.Mine(userId), links, FilePlaces.MineId, userId, releases, carry, userId, reserve));
        if (placeId == FilePlaces.SharedId) return new OpenedPlace(SharedPlace, new LocalFiles(roots.Shared, links, FilePlaces.SharedId, releases: releases, carry: carry, person: userId, reserve: reserve));
        if (FilePlaces.IsDrive(placeId)) return await drive.OpenAsync(userId, placeId, ct);          // a connection of the caller and of nobody else
        if (logon is { Password.Length: > 256 } or { Login.Length: > 64 }) throw new PlaceProblem("invalid_request", "The logon is too long.");
        var opened = await hosts.OpenAsync(userId, placeId, logon, acceptHostKey, ct);
        return opened with { Session = new FollowingSession(opened.Session, opened.Place.Id, releases, userId, carry) };
    }

    /// <summary>
    /// Whether the call did not come from the person in the browser (an access token, the hub's statement, a rule, the platform): it is held to everything the AI is held to, which acts as the person but never as root and never types a logon
    /// (decisions 73 and 103, TOOL-02).
    /// </summary>
    public static bool IsAi(Caller caller) => caller.Via != Via.Browser && !ByDriveKey(caller);

    /// <summary>
    /// Whether the call came with a key of the drive (docs/DRIVE.md): the person's own computer, so it is held to what the person may do and not to what is released for the AI. It reaches My files and Shared only (<see cref="OpenForAsync"/>).
    /// Only the reader of the door of <c>/dav</c> sets this scope, from the hash of a key that was made for it.
    /// </summary>
    public static bool ByDriveKey(Caller caller) => caller.Via == Via.Token && caller.TokenScope == Files.Dav.DavPaths.Scope;

    /// <summary>What a drive key may do of one kind in a minute, per person: high enough that the door's own count (<see cref="Files.Dav.DavPaths.CallsPerMinute"/>, a few steps each) is the limit that holds.</summary>
    private const int DrivePerMinute = 6 * Files.Dav.DavPaths.CallsPerMinute;

    /// <summary><see cref="Within(Guid, string, int)"/> for who asks: a drive has counts of its own, so copying a folder onto it does not stop at the browser's and never uses them up.</summary>
    public bool Within(Caller caller, string bucket, int perMinute) =>
        ByDriveKey(caller) ? Within(caller.UserId, "drive-" + bucket, DrivePerMinute) : Within(caller.UserId, bucket, perMinute);

    /// <summary>The kind of the streams of who asks: a drive's are counted apart from the browser's, at the same number.</summary>
    public static string Streams(Caller caller, string kind) => ByDriveKey(caller) ? "drive-" + kind : kind;

    /// <summary>
    /// For a service marked <c>ReadsOnly</c> (the AI's reads) that the browser uses too: a person in the browser may write on the way (their logon and a remembered password, the key of a machine seen for the first time, the renewal of Google's token),
    /// so their writes are let through; a call through the tool door is held to reading and writes only its history line. Null for the AI.
    /// </summary>
    public static IDisposable? PersonWrites(Caller caller) => IsAi(caller) ? null : RequestDb.Audit();

    /// <summary>
    /// THE ONE PLACE of "never as root" (decision 73): a call through the tool door never reaches a root place. Throws <see cref="PlaceProblem"/> <c>root_never_ai</c> BEFORE the place is touched; a browser caller is never refused here.
    /// A service that does not open a session (the usage of a place, the NAS wake) calls this itself; the ones that open call <see cref="OpenForAsync"/>.
    /// </summary>
    public async Task EnsureNotRootForAiAsync(Caller caller, string? placeId, CancellationToken ct)
    {
        if (!IsAi(caller) || string.IsNullOrEmpty(placeId) || FilePlaces.IsLocal(placeId)) return;
        if ((await hosts.PlacesAsync(caller.UserId, ct)).Any(p => p.Root && p.Id == placeId)) throw new PlaceProblem("root_never_ai", "Reading as root is only for the person in the browser.");
    }

    /// <summary>
    /// A sleeping NAS is not touched by the AI (decision 92): connecting to it could wake it, and waking is the NAS app's own tool with its own limit. Asked fresh, so a NAS woken a moment ago is not held asleep by the cache; without the NAS app nothing is known and nothing is refused.
    /// Throws <see cref="PlaceProblem"/> <c>nas_asleep</c>.
    /// </summary>
    public async Task EnsureAwakeForAiAsync(Caller caller, string? placeId, CancellationToken ct)
    {
        if (!IsAi(caller) || string.IsNullOrEmpty(placeId) || FilePlaces.IsLocal(placeId) || FilePlaces.IsDrive(placeId)) return;
        var marked = await nas.MarkAsync(caller.UserId, await hosts.PlacesAsync(caller.UserId, ct), ct);
        if (marked.FirstOrDefault(p => p.Id == placeId) is not { Nas: true } place) return;
        var now = await nas.FreshAsync(caller.UserId, place, ct);
        if (now.Ok && now.Value.Status.State == Files.Nas.NasState.Asleep)
            throw new PlaceProblem("nas_asleep", "The NAS is asleep.", new Dictionary<string, string> { ["state"] = "asleep" });
    }

    /// <summary>
    /// What a call through the tool door may reach (decision 93): the person's releases. Null for a person in the browser, who reaches everything of theirs. THE ONE PLACE that reads them for the guard: a release of a root place counts for nothing (never as root),
    /// and one of Google Drive only while the same account is connected.
    /// </summary>
    public async Task<ReleaseSet?> ReleasedAsync(Caller caller, CancellationToken ct)
    {
        if (!IsAi(caller)) return null;
        var rows = await releases.ListAsync(caller.UserId, ct);
        DropReplaced(caller.UserId, rows);
        await drive.DropGoneAsync(caller.UserId, rows, ct);
        if (rows.Any(r => !FilePlaces.IsLocal(r.Place) && !FilePlaces.IsDrive(r.Place)))
        {
            var root = (await hosts.PlacesAsync(caller.UserId, ct)).Where(p => p.Root).Select(p => p.Id).ToHashSet();
            rows.RemoveAll(r => root.Contains(r.Place));
        }
        return new ReleaseSet(rows);
    }

    /// <summary>A machine or the NAS: a place whose releases carry "without asking" (decision 105). My files and Shared keep the former state, Drive is read only.</summary>
    public static bool IsMachine(string? placeId) => !string.IsNullOrEmpty(placeId) && !FilePlaces.IsLocal(placeId) && !FilePlaces.IsDrive(placeId);

    /// <summary>
    /// The gate of the AI's routine changes on a machine (decision 105): <c>asks_there</c> unless every changed end that lies there is in a release with "without asking". <paramref name="asked"/>: the person approved exactly this call (a dangerous tool).
    /// An end that is not released at all is left to the guard, which says <c>not_released</c>.
    /// </summary>
    public async Task<Error?> AsksThereAsync(Caller caller, bool asked, CancellationToken ct, params (string? Place, string? Path)[] ends) =>
        !asked && ends.Any(e => IsMachine(e.Place)) && await ReleasedAsync(caller, ct) is { } set && ends.Any(e => IsMachine(e.Place) && set.Covers(e.Place, e.Path) && !set.Unasked(e.Place, e.Path))
            ? FileErrors.Of("asks_there") : null;

    /// <summary>
    /// Which folder on disk stands at a path of an own place (<see cref="FileBrowser.Identity"/>); null for a whole place, a machine or Drive, where a release is bound to the path alone, and when nothing is there.
    /// </summary>
    public string? FolderOf(Guid person, string placeId, string path) =>
        FilePlaces.IsLocal(placeId) && path != "/" ? (placeId == FilePlaces.MineId ? roots.Mine(person) : roots.Shared).Identity(path.TrimStart('/'), follow: true) : null;

    /// <summary>A release in an own place counts only while the folder it was given for stands at its path (decision 104): deleted and made again outside Files, it does not come back.</summary>
    public void DropReplaced(Guid person, List<AiRelease> rows) =>
        rows.RemoveAll(r => FilePlaces.IsLocal(r.Place) && r.Path != "/" && (r.Folder is null || r.Folder != FolderOf(person, r.Place, r.Path)));

    /// <summary>For a step that does not go through a session: null when the person is asking or every path is released, else <c>not_released</c>.</summary>
    public async Task<Error?> ReleaseRefusalAsync(Caller caller, CancellationToken ct, params (string? Place, string? Path)[] paths) =>
        await ReleasedAsync(caller, ct) is { } set && !paths.All(p => set.Covers(p.Place, p.Path)) ? FileErrors.Of("not_released") : null;

    /// <summary>
    /// <see cref="OpenAsync"/> for a service the AI may call: the AI never reaches a root place (<see cref="EnsureNotRootForAiAsync"/>, decision 73, and again on the place that was opened, in case it became one meanwhile: that session is closed unread), nothing
    /// of which nothing is released (decision 93), never a sleeping NAS, and never types a logon or confirms a host key, which is the person's own step in the browser. What it gets is the guarded session (<see cref="ReleasedSession"/>).
    /// For a person in the browser it is exactly <see cref="OpenAsync"/>. <paramref name="job"/>: the session is for a job, which outlives the call; what the AI's job renames or moves carries no release with it (decision 97).
    /// <paramref name="asked"/>: the person approved exactly this call, so the session may change a machine whatever its releases say about asking (decision 105).
    /// </summary>
    public async Task<OpenedPlace> OpenForAsync(Caller caller, string? placeId, PlaceLogon? logon, string? acceptHostKey, CancellationToken ct, bool job = false, bool asked = false)
    {
        if (!IsAi(caller)) return await OpenAsync(caller, placeId, logon, acceptHostKey, ct);
        if (logon is not null || !string.IsNullOrEmpty(acceptHostKey)) throw new PlaceProblem("invalid_request", "A logon or a host key is only for the person in the browser.");
        await EnsureNotRootForAiAsync(caller, placeId, ct);
        var released = (await ReleasedAsync(caller, ct))!;
        if (!released.On(placeId)) throw new PlaceProblem("not_released", "Not released for the AI.");
        await EnsureAwakeForAiAsync(caller, placeId, ct);
        var opened = await OpenAsync(caller, placeId, logon, acceptHostKey, ct, carry: !job);
        if (opened.Place.Root)
        {
            await opened.Session.DisposeAsync();
            throw new PlaceProblem("root_never_ai", "Reading as root is only for the person in the browser.");
        }
        var again = Again(caller.UserId, released);
        return opened with
        {
            Session = opened.Session is ILocalFiles local ? new ReleasedLocalSession(local, opened.Place.Id, released, again) : new ReleasedSession(opened.Session, opened.Place.Id, released, again, asked),
        };
    }

    /// <summary>
    /// The releases of the next step of an opened session: what still stands of those it was opened with. So ending a release, or blocking the person, ends a running job at its next step; a release made meanwhile widens nothing (decision 97).
    /// One indexed query.
    /// </summary>
    private Func<CancellationToken, ValueTask<ReleaseSet>> Again(Guid person, ReleaseSet opened) => async ct =>
        new ReleaseSet((await releases.ListAsync(person, ct)).Where(r => opened.Holds(r)).ToList());

    /// <summary>The person is within <paramref name="perMinute"/> requests of this kind in this minute (counted).</summary>
    public bool Within(Guid userId, string bucket, int perMinute) => limits.Allow("files-" + bucket, userId.ToString("N"), perMinute, out _);

    /// <summary>Takes one of the streams a person may have open at once (<paramref name="kind"/> "transfer" or "preview"); false when they have that many. <see cref="Leave"/> gives it back.</summary>
    public bool Enter(Guid userId, string kind, int max)
    {
        // checked and counted under one lock: AddOrUpdate may run its functions again, so no side effect belongs in them (A4-3)
        lock (_streams)
        {
            _streams.TryGetValue((userId, kind), out var n);
            if (n >= max) return false;
            _streams[(userId, kind)] = n + 1;
            return true;
        }
    }

    public void Leave(Guid userId, string kind)
    {
        lock (_streams) { if (_streams.TryGetValue((userId, kind), out var n)) _streams[(userId, kind)] = Math.Max(0, n - 1); }
    }

    /// <summary>A line of the history; a failure to write it is logged and never stops what was already done.</summary>
    public async Task AuditAsync(Guid userId, FilePlace place, string action, string? path, string result, string? detail = null, int? items = null, string? placeName = null)
    {
        try
        {
            using var own = RequestDb.Audit();          // the history line of a ReadsOnly service is the one thing it writes
            await audit.AddAsync(userId, place.Id, placeName ?? place.Name, action, path, result, detail, items, CancellationToken.None);
        }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { log.LogError("The history of the files could not be written ({Type}), action {Action}", e.GetType().Name, action); }
    }

    /// <summary>
    /// The line "started" BEFORE the first changing step (and before a read of a root file): null when it is written, else <c>audit_failed</c> and nothing may be done (fail-closed, as the host actions). <paramref name="level"/> is the short word that
    /// goes with it ("root" for a root place).
    /// </summary>
    public async Task<Error?> StartedAsync(Guid userId, FilePlace place, string action, string? path, int? items = null, string? level = null, string? placeName = null)
    {
        try
        {
            using var own = RequestDb.Audit();
            await audit.AddAsync(userId, place.Id, placeName ?? place.Name, action, path, "started", level, items, CancellationToken.None);
            return null;
        }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException)
        {
            log.LogError("The history of the files was not written ({Type}): action {Action} was not done", e.GetType().Name, action);
            return FileErrors.Of("audit_failed");
        }
    }

    /// <summary>
    /// Why nothing may be changed at a place, or null: Google Drive is read only (<c>read_only</c>, decision 78), and so is a machine whose person chose "read only" for it (<c>machine_read_only</c>, decision 139). The app's own places are always open.
    /// </summary>
    public static string? Refusal(FilePlace place) =>
        FilePlaces.IsReadOnly(place.Id) ? "read_only" : place.Access == FilePlace.Reads ? "machine_read_only" : null;

    /// <summary>The gate of every change (<see cref="Refusal"/>); a refusal is written to the history. Returns the error or null.</summary>
    public async Task<Error?> WriteGateAsync(Guid userId, FilePlace place, string action, string? path)
    {
        if (Refusal(place) is not { } code) return null;
        await AuditAsync(userId, place, action, path, "denied", code);
        return FileErrors.Of(code);
    }

    public static string Describe(string[]? paths) => paths is { Length: > 0 } ? (paths.Length == 1 ? paths[0] : $"{paths[0]} (+{paths.Length - 1})") : "";

    /// <summary>Normalises every path (absolute only); null when one is refused. Duplicates go.</summary>
    public static string[]? NormalizeAll(string[] paths)
    {
        var list = new List<string>();
        foreach (var p in paths)
        {
            var n = RemotePath.Normalize(p, null);
            if (n is null) return null;
            list.Add(n);
        }
        return [.. list.Distinct()];
    }
}
