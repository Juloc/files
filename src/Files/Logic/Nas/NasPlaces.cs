using Base.Core;
using Files.Explorer;

namespace Files.Nas;

/// <summary>
/// Which machines of a person are the family NAS (decision 71): the machine whose address equals the <c>address</c> the NAS app reports in its status. The status for this flag is asked at most once in 60 seconds for the whole app (the answer, or that the NAS app is
/// not connected or cannot be reached, is kept for that time), and only when a machine place exists; a list of places never makes a call per row. Without a connection to the NAS app nothing is marked and nothing else changes.
/// <see cref="FreshAsync"/> is the one other way to ask: while a question about waking is open (never in the background).
/// </summary>
public sealed class NasPlaces(INasLink link, INasDoors doors, IFileConnections connections, TimeProvider? time = null)
{
    public static readonly TimeSpan Cache = TimeSpan.FromSeconds(60);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private (DateTimeOffset At, NasStatus? Status)? _kept;

    /// <summary>Marks the places of the NAS. Nothing is asked when there is no machine place.</summary>
    public async Task<IReadOnlyList<FilePlace>> MarkAsync(Guid userId, IReadOnlyList<FilePlace> places, CancellationToken ct)
    {
        if (places.Count == 0 || places.All(p => FilePlaces.IsLocal(p.Id) || p.Id == FilePlaces.DriveId)) return places;
        if (await CachedStatusAsync(ct) is not { Address: { } address } status) return places;
        var ids = await NasPlaceIdsAsync(userId, address, ct);
        return ids.Count == 0 ? places : [.. places.Select(p => ids.Contains(p.Id) ? p with { Nas = true, Asleep = status.State == NasState.Asleep } : p)];
    }

    /// <summary>The place of this person if it is the NAS (and its status just asked, not from the cache), else the code of why not.</summary>
    public async Task<Result<(FilePlace Place, NasStatus Status)>> FreshAsync(Guid userId, FilePlace place, CancellationToken ct)
    {
        var access = await link.OpenAsync(null, NasScopes.Status, ct);
        if (!access.Ok) return access.Error!;
        var status = await doors.StatusAsync(access.Value, ct);
        if (!status.Ok) return FileErrors.Of(status.Code!);
        if (status.Value!.Address is not { } address || !(await NasPlaceIdsAsync(userId, address, ct)).Contains(place.Id)) return FileErrors.Of(NasCodes.NotPlace);
        return (place with { Nas = true }, status.Value);
    }

    private async Task<NasStatus?> CachedStatusAsync(CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        if (_kept is { } k && now - k.At < Cache) return k.Status;
        await _gate.WaitAsync(ct);
        try
        {
            if (_kept is { } again && _time.GetUtcNow() - again.At < Cache) return again.Status;
            NasStatus? status = null;
            var access = await link.OpenAsync(null, NasScopes.Status, ct);
            if (access.Ok && await doors.StatusAsync(access.Value, ct) is { Ok: true } answer) status = answer.Value;
            _kept = (_time.GetUtcNow(), status);
            return status;
        }
        finally { _gate.Release(); }
    }

    private async Task<HashSet<string>> NasPlaceIdsAsync(Guid userId, string address, CancellationToken ct) =>
        [.. (await connections.ListAsync(userId, ct)).Where(m => string.Equals(m.Address.Trim(), address, StringComparison.OrdinalIgnoreCase)).Select(m => m.PlaceId)];
}
