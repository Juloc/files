using Base.Accounts;
using Base.Ui;

namespace Files.Computers;

/// <summary>
/// The card of a computer that waits to be connected: who asks, the number to compare, where it comes from, what it may do then, and the two keys. "Allow" is the press the step needs (AUTH-15), as "Connect" is for a key made by hand.
/// The name is the computer's own word for itself, so it stands in quotes and is cleaned (<see cref="ComputerRequestRules.CleanName"/>).
/// </summary>
internal sealed class ComputerCard(ComputerCardView view, string action, FormState state) : IComponent
{
    public void Write(ref Html h) =>
        new Card(null, new El(Tag.Div, new El(Tag.Div,
            new El(Tag.P, new Say("files.computers.ask", ("name", view.Name))).Class("computer-asks"),
            new El(Tag.Div, Compare()).Class("computer-compare"),
            new El(Tag.Div,
                Origin(),
                new Muted("files.computers.may"),
                new Form(action,
                    [.. Asked(),
                    new Button("files.computers.allow", ButtonKind.Primary) { Name = "do", Value = "allow", IconName = Ic.Check, Wide = true },
                    new Button("files.computers.deny", ButtonKind.Neutral) { Name = "do", Value = "deny", IconName = Ic.X, Wide = true }])
                { Id = "computer-" + view.Id.ToString("N"), Confirms = CreateOwnKey.Purpose, Layout = "computer-keys" }).Class("stack")).Class("computer-card")).Class("computer-room"))
        .Write(ref h);

    /// <summary>The number to compare; for a request from elsewhere only the word where to read it, because it is typed then.</summary>
    private IComponent[] Compare() => view.Number is { } number
        ? [new El(Tag.P, new Text(number)).Class("computer-number"), new Muted("files.computers.compare")]
        : [new El(Tag.P, new T("files.computers.type_number"))];

    /// <summary>What the person fills in before "Allow": the number for a request that is not surely from their own network, and whether a computer of the same name gives way.</summary>
    private IEnumerable<IComponent> Asked()
    {
        if (view.Number is null) yield return new El(Tag.Div, new FormControl("number", "files.computers.number", state, maxLength: 8).Hints("off", "numeric").Required()).Class("computer-wide");
        if (view.Again) yield return new El(Tag.Div, new FormCheck("replace", "files.computers.replace", state, start: true)).Class("computer-wide");
    }

    /// <summary>Where the request comes from: a quiet line for the person's own network, a warning for everything else.</summary>
    private IComponent Origin() => view.From switch
    {
        CameFrom.YourNetwork => new Muted(new Say("files.computers.from_yours", ("address", view.Address!))),
        CameFrom.PrivateNetwork => new Muted(new Say("files.computers.from_private", ("address", view.Address!))),
        CameFrom.Elsewhere => Notice.Warn(new Say("files.computers.from_elsewhere", ("address", view.Address!))),
        _ => Notice.Warn("files.computers.from_unknown"),
    };
}
