namespace Files.Drive;

/// <summary>A folder of Drive as it was listed: its entries under their names, whether that was all of them, and how many are not shown.</summary>
public sealed record DriveFolderList(IReadOnlyList<DriveNode> Nodes, bool Complete, int Hidden);

/// <summary>
/// The folders listed lately (decision 78): in memory only, per person AND account, for 60 seconds, so a path is found without asking Drive for every part of it. Bounded over everything (the oldest goes first). A person's folders
/// are never answered to another person, and after a new connect the old account's are not used (the account is part of the key).
/// </summary>
public sealed class DriveCache(TimeProvider? clock = null)
{
    public static readonly TimeSpan Kept = TimeSpan.FromSeconds(60);
    public const int MaxFolders = 500, MaxEntries = 50_000;

    private readonly Lock _gate = new();
    private readonly Dictionary<(Guid Person, string Account, string Folder), (DateTimeOffset At, DriveFolderList List, LinkedListNode<(Guid, string, string)> Order)> _items = [];
    private readonly LinkedList<(Guid Person, string Account, string Folder)> _order = new();
    private int _entries;

    private DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();

    public DriveFolderList? Find(Guid person, string account, string folder)
    {
        lock (_gate)
        {
            if (!_items.TryGetValue((person, account, folder), out var item)) return null;
            if (Now - item.At < Kept) return item.List;
            Remove((person, account, folder));
            return null;
        }
    }

    public void Keep(Guid person, string account, string folder, DriveFolderList list)
    {
        var key = (person, account, folder);
        lock (_gate)
        {
            Remove(key);
            if (list.Nodes.Count > MaxEntries) return;
            while (_order.First is { } oldest && (_items.Count >= MaxFolders || _entries + list.Nodes.Count > MaxEntries)) Remove(oldest.Value);
            _items[key] = (Now, list, _order.AddLast(key));
            _entries += list.Nodes.Count;
        }
    }

    /// <summary>Everything kept of one person goes (a disconnect).</summary>
    public void Forget(Guid person)
    {
        lock (_gate)
            foreach (var key in _items.Keys.Where(k => k.Person == person).ToList()) Remove(key);
    }

    private void Remove((Guid, string, string) key)
    {
        if (!_items.Remove(key, out var item)) return;
        _order.Remove(item.Order);
        _entries -= item.List.Nodes.Count;
    }
}
