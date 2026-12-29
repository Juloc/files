using Base.Accounts;
using Base.Ui;

namespace Files.Computers;

/// <summary>
/// The card of a computer that waits to be connected: who asks, the number to compare, where it comes from, what it may do then, and the two keys. "Allow" is the press the step needs (AUTH-15), as "Connect" is for a key made by hand.
/// The name is the computer's own word for itself, so it stands in quotes and is cleaned (<see cref="ComputerRequestRules.CleanName"/>).
/// </summary>
internal sealed class ComputerCard(ComputerCardView view, string action) : IComponent
{
    public void Write(ref Html h) =>
        new Card(null, new El(Tag.Div, new El(Tag.Div,
            new El(Tag.P, new Say("files.computers.ask", ("name", view.Name))).Class("computer-asks"),
            new El(Tag.Div, new El(Tag.P, new Text(view.Number)).Class("computer-number"), new Muted("files.computers.compare")).Class("computer-compare"),
            new El(Tag.Div,
                Origin(),
                new Muted("files.computers.may"),
                new Form(action,
                    new Button("files.computers.allow", ButtonKind.Primary) { Name = "do", Value = "allow", IconName = Ic.Check, Wide = true },
                    new Button("files.computers.deny", ButtonKind.Neutral) { Name = "do", Value = "deny", IconName = Ic.X, Wide = true })
                { Id = "computer-" + view.Id.ToString("N"), Confirms = CreateOwnKey.Purpose, Layout = "computer-keys" }).Class("stack")).Class("computer-card")).Class("computer-room"))
        .Write(ref h);

    /// <summary>Where the request comes from: a quiet line for the person's own network, a warning for everything else.</summary>
    private IComponent Origin() => view.From switch
    {
        CameFrom.YourNetwork => new Muted(new Say("files.computers.from_yours", ("address", view.Address!))),
        CameFrom.PrivateNetwork => new Muted(new Say("files.computers.from_private", ("address", view.Address!))),
        CameFrom.Elsewhere => Notice.Warn(new Say("files.computers.from_elsewhere", ("address", view.Address!))),
        _ => Notice.Warn("files.computers.from_unknown"),
    };
}
