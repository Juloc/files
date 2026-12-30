namespace Base.Ui;

/// <summary>
/// What a script shows while files are taken or dragged: the two keys <c>#paste</c> and <c>#paste-clear</c> of the page stand only while <c>html.has-taken</c> is set (the number on the top bar's key from <c>data-n</c>), a cut row or tile
/// (<c>is-cut</c>) is pale, and a thing that would take a drop (<c>drop-target</c>) is framed. It writes nothing but its stylesheet.
/// </summary>
public sealed class FileMoves : IComponent
{
    public void Write(ref Html h) => h.Use("c/FileMoves.css");
}
