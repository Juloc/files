namespace Files.Pick;

/// <summary>The two rights other apps may hold at Files (decision 74): <c>files.pick</c> reads files the person chose, <c>files.save</c> writes one file where the person chose.</summary>
public static class PickScopes
{
    public const string Pick = "files.pick", Save = "files.save";
}

/// <summary>
/// A connected app that holds a right, as the pick and save pages and the doors know it. <see cref="App"/> is the id the app told at connect (<see cref="PickApps.KeyOf"/>), the one value
/// the consumer sends as <c>app=</c>; <see cref="Origin"/> is the origin it came from and the only one that may frame the pages.
/// </summary>
public sealed record PickApp(Guid ConnectionId, string App, string Name, string Origin);

/// <summary>What a ticket is bound to (the row of <c>files_pick_tickets</c> without the hash): who may redeem it for which file as it was.</summary>
public sealed record PickTicket(Guid UserId, string Sub, string App, Guid ConnectionId, string Place, string Path, long Size, DateTimeOffset Modified, string? FileId = null);

/// <summary>What a slot is bound to (the row of <c>files_save_slots</c> without the hash): the person, the app, the folder and the name chosen, and the most bytes it takes.</summary>
public sealed record SaveSlot(Guid UserId, string Sub, string App, Guid ConnectionId, string Place, string Folder, string Name, long MaxBytes);

/// <summary>One file the pick page gives to the consumer: its ticket, name, size and the type the first bytes say.</summary>
public sealed record PickedFile(string Ticket, string Name, long Size, string Type);

/// <summary>How long a redeem may take to open the file (or export a Google document) before it gives up and leaves the ticket unused: shorter than the 30 s the asking app waits (decision 81).</summary>
public sealed class PickLimits
{
    public TimeSpan Open { get; init; } = TimeSpan.FromSeconds(25);
}

