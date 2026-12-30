namespace Base.Ui;

/// <summary>
/// One place of <see cref="PlaceTiles"/> (a drive, a machine, a way to add one): where it leads, its sign and name, and what is known of it: the space (<see cref="Free"/> of <see cref="Total"/> bytes, as a meter), else the bytes used, else a line of
/// data (<see cref="Line"/>) or a text key (<see cref="LineKey"/>).
/// </summary>
public sealed record PlaceTile(string Href, string Icon, IComponent Name)
{
    public long? Free { get; init; }
    public long? Total { get; init; }
    public long? Used { get; init; }
    public string? Line { get; init; }
    public string? LineKey { get; init; }

    /// <summary>Opens in a window of its own.</summary>
    public bool OwnWindow { get; init; }
}

/// <summary>The places one can go to, as tiles with their free space, as many columns as the width allows.</summary>
public sealed class PlaceTiles(string labelKey, IReadOnlyList<PlaceTile> tiles) : IComponent
{
    /// <summary>The text key of the word after the free bytes ("free").</summary>
    public string FreeKey { get; init; } = "place.free";

    /// <summary>The text key that names the meter.</summary>
    public string MeterKey { get; init; } = "place.free_label";

    public void Write(ref Html h)
    {
        h.Use("c/PlaceTiles.css");
        h.Use("c/Meter.css");
        h.Open(Tag.Ul); h.Class("ptiles"u8); h.AttrT(Attr.AriaLabel, labelKey);
        foreach (var t in tiles)
        {
            h.Open(Tag.Li); h.Open(Tag.A); h.Class("ptile"u8); h.Set(Attr.Href, t.Href); if (t.OwnWindow) h.NewTab();
            h.Open(Tag.Span); h.Class("ptile-head"u8); Icon.Write(ref h, t.Icon); h.Open(Tag.B); t.Name.Write(ref h); h.Close(Tag.B); h.Close(Tag.Span);
            if (t is { Free: { } free, Total: { } total and > 0 })
            {
                new Meter((int)Math.Clamp((total - free) * 100 / total, 0, 100), 100) { LabelKey = MeterKey }.Write(ref h);
                h.Open(Tag.Span); h.Class("rm"u8); h.Bytes(free); h.Text(" "); h.T(FreeKey); h.Text(" / "); h.Bytes(total); h.Close(Tag.Span);
            }
            else if (t.Used is { } used) { h.Open(Tag.Span); h.Class("rm"u8); h.Bytes(used); h.Close(Tag.Span); }
            else if (t.Line is { Length: > 0 } line) { h.Open(Tag.Span); h.Class("rm"u8); h.Text(line); h.Close(Tag.Span); }
            else if (t.LineKey is not null) { h.Open(Tag.Span); h.Class("rm"u8); h.T(t.LineKey); h.Close(Tag.Span); }
            h.Close(Tag.A); h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }
}
