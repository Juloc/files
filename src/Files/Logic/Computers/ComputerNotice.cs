using Base.Accounts;
using Base.Web.Notifications;

namespace Files.Computers;

/// <summary>"A new computer is connected", on every device of the person, whichever way the key was made: so a person hears of one that is not theirs. The key is made whether this arrives or not.</summary>
public sealed class ComputerNotice(Notifier notifier, PersonTexts texts)
{
    public async Task TellAsync(Guid person, AccessTokenCreated made, CancellationToken ct)
    {
        var words = await texts.ForAsync(person, ct);
        await notifier.SendAsync(person, new NotificationDraft("files.computer", PersonTexts.Plain(words, "files.computers.told", ("name", made.Name)), PersonTexts.Plain(words, "files.computers.told_text"), ComputersPage.Route, "info", made.Id.ToString("N")), ct);
    }
}
