using System.Globalization;
using Base.Accounts;
using Base.Web.Notifications;
using Files.Explorer;
using Microsoft.Extensions.Logging;

namespace Files.Dav;

/// <summary>How long no further file must arrive until the person is told.</summary>
public sealed class InboxTimes
{
    public TimeSpan Quiet { get; init; } = TimeSpan.FromSeconds(20);
}

/// <summary>
/// Tells a person what arrived through "Send to": ONE notification for the files that come close together. It waits until nothing more is being sent and nothing arrived for <see cref="InboxTimes.Quiet"/>.
/// In memory: a restart within that time loses the word, never the file.
/// </summary>
public sealed class InboxNotice(Notifier notifier, PersonTexts texts, InboxTimes times, TimeProvider clock, ILogger<InboxNotice> log)
{
    public const string Kind = "files.inbox";

    /// <summary>A file that arrived: its folder ("/Inbox") and its own name.</summary>
    private sealed record Arrived(string Folder, string Name);

    private sealed class Batch
    {
        public readonly List<Arrived> Files = [];
        public int Sending;
        public int Turn;
        public ITimer? Timer;
    }

    private readonly Dictionary<Guid, Batch> _batches = [];

    /// <summary>A file is on its way: nobody is told while one is. Every call is followed by one <see cref="End"/>.</summary>
    public void Begin(Guid person)
    {
        lock (_batches)
        {
            if (!_batches.TryGetValue(person, out var batch)) _batches[person] = batch = new Batch();
            batch.Sending++;
            batch.Turn++;
            batch.Timer?.Dispose();
            batch.Timer = null;
        }
    }

    /// <summary>The file is there (<paramref name="path"/>) or did not arrive (null).</summary>
    public void End(Guid person, string? path)
    {
        lock (_batches)
        {
            var batch = _batches[person];
            batch.Sending--;
            if (path is not null) batch.Files.Add(new Arrived(RemotePath.Parent(path), RemotePath.NameOf(path)));
            if (batch.Sending > 0) return;
            if (batch.Files.Count == 0) { _batches.Remove(person); return; }
            var turn = ++batch.Turn;
            batch.Timer = clock.CreateTimer(_ => _ = TellAsync(person, batch, turn), null, times.Quiet, Timeout.InfiniteTimeSpan);
        }
    }

    private async Task TellAsync(Guid person, Batch batch, int turn)
    {
        lock (_batches)
        {
            if (batch.Turn != turn || batch.Sending > 0) return;          // more came meanwhile
            batch.Timer?.Dispose();
            _batches.Remove(person);
        }
        try
        {
            var words = await texts.ForAsync(person, CancellationToken.None);
            var files = batch.Files;
            var one = files.Count == 1;
            var folder = files[^1].Folder;
            var title = one ? PersonTexts.Plain(words, "files.inbox.one") : PersonTexts.Plain(words, "files.inbox.many", ("n", files.Count.ToString(CultureInfo.InvariantCulture)));
            var body = string.Join("\n", files.Select(f => f.Name));
            if (body.Length > NotificationRules.MaxBody) body = body[..(char.IsHighSurrogate(body[NotificationRules.MaxBody - 2]) ? NotificationRules.MaxBody - 2 : NotificationRules.MaxBody - 1)] + "…";
            // one file: its own page, with the download; several: the folder. An address too long for a notification falls back to the folder
            var link = one ? FileLinks.Entry(FilePlaces.MineId, RemotePath.Join(folder, files[0].Name)) : FileLinks.Folder(FilePlaces.MineId, folder);
            if (!NotificationRules.LinkOk(link)) link = FileLinks.Folder(FilePlaces.MineId, folder);
            await notifier.SendAsync(person, new NotificationDraft(Kind, title, body, NotificationRules.LinkOk(link) ? link : "/files", "info"), CancellationToken.None);
        }
        catch (Exception e) { log.LogWarning("An arrived file could not be told ({Type})", e.GetType().Name); }
    }
}
