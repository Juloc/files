namespace Base.Ui;

/// <summary>More attributes of the root of a part that a script takes over (<c>data-*</c>: what it needs to know, the words it says).</summary>
public delegate void PartAttributes(ref Html h);

/// <summary>
/// A text editor that fills the window over the page's pill: <paramref name="first"/> is what stands there without script (a text area and a key that posts it), in the room the script's editor takes, so nothing moves when it takes over.
/// The app's script draws into it with the classes of <c>TextEditor.css</c> (<c>ed-view</c>, <c>ed-find</c>, <c>ed-area</c>, <c>ed-note</c>, <c>ed-status</c>) and sets <c>ed-on</c>; <c>--ed-h</c> on the page gives it the room it measured.
/// </summary>
public sealed class TextEditor(PartAttributes attributes, params IComponent[] first) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("c/TextEditor.css");
        h.Open(Tag.Div); h.Class("ed"u8); attributes(ref h);
        foreach (var part in first) part.Write(ref h);
        h.Close(Tag.Div);
    }
}
