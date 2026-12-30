namespace Base.Ui;

/// <summary>
/// The room of a card that asks a person to let something in (a computer, a device): its width decides how the keys stand. The question is <see cref="AskQuestion"/>; a form or box with the class <c>ask-keys</c> (<c>Layout = "ask-keys"</c>)
/// lays its fields and keys out in columns, a part with <c>ask-wide</c> takes the whole line.
/// </summary>
public sealed class AskBox(params IComponent[] parts) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("c/AskBox.css");
        h.Open(Tag.Div); h.Class("ask-room"u8);
        foreach (var p in parts) p.Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>The large line of an <see cref="AskBox"/> (who asks, or what was done); a long name of data breaks.</summary>
public sealed class AskQuestion(IComponent words) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("c/AskBox.css");
        h.Open(Tag.P); h.Class("ask-q"u8); words.Write(ref h); h.Close(Tag.P);
    }
}
