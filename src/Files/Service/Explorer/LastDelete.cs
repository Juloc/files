using System.Collections.Concurrent;

namespace Files.Explorer;

/// <summary>What a person's last delete put into the bin and the folder it came from, kept a short while for the "Undo" of the next page: the page's hint can carry only a short address, so it names the batch. In memory only; after it, the bin itself has everything.</summary>
public sealed class LastDelete(TimeProvider clock)
{
    public static readonly TimeSpan Kept = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<Guid, (Guid Person, DateTimeOffset At, Guid[] Ids, string Back)> _batches = new();

    public Guid Keep(Guid person, IReadOnlyList<Guid> ids, string back)
    {
        var now = clock.GetUtcNow();
        foreach (var (batch, old) in _batches) if (now - old.At >= Kept || old.Person == person) _batches.TryRemove(batch, out _);
        var id = Guid.CreateVersion7();
        _batches[id] = (person, now, [.. ids], back);
        return id;
    }

    /// <summary>The batch of this person, once; null for one that is another person's, used or too old.</summary>
    public (Guid[] Ids, string Back)? Take(Guid person, Guid batch) =>
        _batches.TryGetValue(batch, out var kept) && kept.Person == person && _batches.TryRemove(batch, out kept) && clock.GetUtcNow() - kept.At < Kept ? (kept.Ids, kept.Back) : null;
}
