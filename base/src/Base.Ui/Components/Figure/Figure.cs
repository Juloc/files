namespace Base.Ui;

/// <summary>A picture of this server as it stands in a card: never wider than the card, centred. By default at most 320 px high (the preview of a chosen entry); <see cref="Whole"/>: at any height with the round corners of a card (a shared picture).</summary>
public sealed class Figure(string src, string alt = "") : IComponent
{
    public bool Whole { get; init; }

    public void Write(ref Html h)
    {
        h.Use("c/Figure.css");
        h.Open(Tag.Img); h.Class(Whole ? "figure-whole"u8 : "figure"u8); h.Set(Attr.Src, src); h.Set(Attr.Alt, alt); h.Close(Tag.Img);
    }
}
