namespace Base.Ui;

/// <summary>A short list of choices one below the other that scrolls in itself from 40 % of the window's height (the folders a thing can be copied to).</summary>
public sealed class ScrollList(params IComponent[] parts) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("c/ScrollList.css");
        h.Open(Tag.Div); h.Class("scroll-list"u8);
        foreach (var p in parts) p.Write(ref h);
        h.Close(Tag.Div);
    }
}
