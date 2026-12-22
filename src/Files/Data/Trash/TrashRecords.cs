namespace Files.Trash;

/// <summary>An item of the recycle bin as the database holds it.</summary>
public sealed record TrashRow(Guid Id, Guid UserId, string PlaceId, string Path, string Name, bool IsDir, long Size, DateTimeOffset DeletedAt);

/// <summary>The recycle bin of one local place ("mine" or "shared").</summary>
public sealed record TrashQuery(string? Place, int From = 0);

/// <summary>Items to bring back.</summary>
public sealed record TrashIds(Guid[]? Ids);

/// <summary>Items to remove for good: the ones named, or everything of one place with <see cref="All"/>.</summary>
public sealed record TrashPurge(string? Place, Guid[]? Ids, bool All);

/// <summary>An item as the list shows it: <see cref="Purge"/> is the day the sweep removes it.</summary>
public sealed record TrashView(Guid Id, string Name, string Path, bool IsDir, long Size, DateTimeOffset Deleted, DateTimeOffset Purge);

/// <summary>What a restore did: where each item went (a taken name got " (2)") and how many ids were not in the person's bin or could not come back, and the code of the first failure when one item failed after others came back.</summary>
public sealed record RestoreResult(IReadOnlyList<RestoredItem> Restored, int Missing, string? Error = null);

public sealed record RestoredItem(Guid Id, string Place, string Path);

/// <summary>What the delete door answers for a local place: the ids the items have in the bin (the client's "Undo" restores them).</summary>
public sealed record DeleteStarted(Guid Job, IReadOnlyList<Guid> Trash);
