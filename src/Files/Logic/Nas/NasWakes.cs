using System.Collections.Concurrent;

namespace Files.Nas;

/// <summary>What Files remembers of the wake a person asked for: the lease id (to renew it), the place and when it began. In memory only (decision 71); a restart forgets it, and a lease that is not renewed ends by itself at the NAS app.</summary>
public sealed record WakeNote(string LeaseId, string Place, DateTimeOffset Since);

/// <summary>The wakes of the people, one per person, in memory. A person has one NAS, so one lease; a new wake replaces the old note.</summary>
public sealed class NasWakes(TimeProvider? time = null)
{
    /// <summary>The lease is asked for this long and renewed every <see cref="RenewEvery"/>.</summary>
    public const int Minutes = 30;

    public static readonly TimeSpan RenewEvery = TimeSpan.FromMinutes(5);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<Guid, WakeNote> _notes = new();

    public WakeNote? Of(Guid person) => _notes.TryGetValue(person, out var n) ? n : null;

    public WakeNote Start(Guid person, string leaseId, string place) => _notes[person] = new WakeNote(leaseId, place, _time.GetUtcNow());

    public void End(Guid person) => _notes.TryRemove(person, out _);

    public int SecondsSince(WakeNote note) => (int)Math.Max(0, (_time.GetUtcNow() - note.Since).TotalSeconds);
}
