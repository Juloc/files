using System.Globalization;
using Base.Accounts;
using Base.Web.Notifications;
using Files.Explorer;
using Microsoft.Extensions.Logging;

namespace Files.Dav;

/// <summary>How long no further file must arrive until the person is told, and how long they wait at most while something is still on its way.</summary>
public sealed class InboxTimes
{
    public TimeSpan Quiet { get; init; } = TimeSpan.FromSeconds(20);
    public TimeSpan Longest { get; init; } = TimeSpan.FromMinutes(2);
}

/// <summary>
/// Tells a person what arrived through "Send to": ONE notification for the files that come close together. It waits until nothing more is being sent and nothing arrived for <see cref="InboxTimes.Quiet"/>, but at most
/// <see cref="InboxTimes.Longest"/> after the first of them: a slow upload does not hold back what is there. The notification has a key, so a later one takes its place and arrivals never push older notifications out of the list.
/// In memory, only the count and the first names: a restart within that time loses the word, never the file.
/// </summary>
public sealed class InboxNotice(Notifier notifier, PersonTexts texts, InboxTimes times, TimeProvider clock, ILogger<InboxNotice> log)
{
    public const string Kind = "files.inbox";
    private const string Key = "inbox";

    /// <summary>How many names a notification names.</summary>
    private const int Named = 5;

    private sealed class Batch
    {
        public readonly List<string> First = [];
        public string Folder = "/", Last = "";
        public int Count, Told, Sending, Turn;
        public ITimer? Quiet, Longest;
    }

    private readonly Dictionary<Guid, Batch> _batches = [];

    /// <summary>A file is on its way. Every call is followed by one <see cref="End"/>.</summary>
    public void Begin(Guid person)
    {
        lock (_batches)
        {
            if (!_batches.TryGetValue(person, out var batch)) _batches[person] = batch = new Batch();
            batch.Sending++;
            batch.Turn++;
            batch.Quiet?.Dispose();
            batch.Quiet = null;
        }
    }

    /// <summary>The file is there (<paramref name="path"/>) or did not arrive (null).</summary>
    public void End(Guid person, string? path)
    {
        lock (_batches)
        {
            var batch = _batches[person];
            batch.Sending--;
            if (path is not null)
            {
                batch.Folder = RemotePath.Parent(path);
                batch.Last = RemotePath.NameOf(path);
                if (batch.First.Count < Named) batch.First.Add(batch.Last);
                batch.Count++;
                batch.Longest ??= clock.CreateTimer(_ => _ = TellAsync(person, batch, null), null, times.Longest, Timeout.InfiniteTimeSpan);
            }
            if (batch.Sending > 0) return;
            if (batch.Count == 0) { _batches.Remove(person); return; }
            var turn = ++batch.Turn;
            batch.Quiet = clock.CreateTimer(_ => _ = TellAsync(person, batch, turn), null, times.Quiet, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary><paramref name="turn"/>: the quiet time is over (nothing came since that turn), the batch ends. Null: the longest time is over, what is there is told and the batch goes on.</summary>
    private async Task TellAsync(Guid person, Batch batch, int? turn)
    {
        int count;
        string folder, last;
        string[] names;
        lock (_batches)
        {
            if (!_batches.TryGetValue(person, out var current) || current != batch) return;
            if (turn is { } asked && (batch.Turn != asked || batch.Sending > 0)) return;          // more came meanwhile
            var told = batch.Told;
            (count, folder, last, names) = (batch.Count, batch.Folder, batch.Last, [.. batch.First]);
            batch.Told = count;
            batch.Longest?.Dispose();
            batch.Longest = null;
            if (turn is not null) { batch.Quiet?.Dispose(); _batches.Remove(person); }
            if (count == told) return;
        }
        try
        {
            var words = await texts.ForAsync(person, CancellationToken.None);
            var one = count == 1;
            var title = one ? PersonTexts.Plain(words, "files.inbox.one") : PersonTexts.Plain(words, "files.inbox.many", ("n", count.ToString(CultureInfo.InvariantCulture)));
            var body = string.Join("\n", names) + (count > names.Length ? "\n…" : "");
            if (body.Length > NotificationRules.MaxBody) body = body[..(char.IsHighSurrogate(body[NotificationRules.MaxBody - 2]) ? NotificationRules.MaxBody - 2 : NotificationRules.MaxBody - 1)] + "…";
            // one file: its own page, with the download; several: the folder. An address too long for a notification falls back to the folder
            var link = one ? FileLinks.Entry(FilePlaces.MineId, RemotePath.Join(folder, last)) : FileLinks.Folder(FilePlaces.MineId, folder);
            if (!NotificationRules.LinkOk(link)) link = FileLinks.Folder(FilePlaces.MineId, folder);
            await notifier.SendAsync(person, new NotificationDraft(Kind, title, body, NotificationRules.LinkOk(link) ? link : "/files", "info", Key), CancellationToken.None);
        }
        catch (Exception e) { log.LogWarning("An arrived file could not be told ({Type})", e.GetType().Name); }
    }
}
