namespace Base.Ui;

/// <summary>
/// The stage a viewer draws one file on, filling the window over the page's pill: a picture, a PDF, a document, a sheet, a video, on a black ground where the app says so. <paramref name="first"/> is what stands there without script, in the room
/// the script takes. The app's script draws with the classes of <c>FileStage.css</c> (<c>vw-view</c>, <c>vw-stage</c>, <c>vw-img</c>, <c>vw-media</c>, <c>vw-pages</c>, <c>vw-table</c>, <c>vw-note</c>, <c>vw-head</c>) and sets <c>vw-on</c>;
/// <c>--vw-h</c> on the page gives it the room it measured.
/// </summary>
public sealed class FileStage(PartAttributes attributes, params IComponent[] first) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("c/FileStage.css");
        h.Open(Tag.Div); h.Class("vw"u8); attributes(ref h);
        foreach (var part in first) part.Write(ref h);
        h.Close(Tag.Div);
    }
}
