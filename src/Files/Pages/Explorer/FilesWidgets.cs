using Base.Service;
using Base.Ui;

namespace Files.Explorer;

/// <summary>
/// The widget "Recently opened" (decision 122): the files the person opened last, with their picture and the time, from the same service as the start page. 1x1 shows the newest one, 2x1 two, 2x2 five: as many as a tile of a phone holds under its heading. A press on the tile opens Files, as with every widget of the desk.
/// </summary>
[Part(Address, Permissions.Session)]
public sealed class RecentWidget(ReadRecent read) : Widget
{
    public const string Address = "/widgets/recent";

    private IReadOnlyList<RecentView> _recent = [];

    protected override async ValueTask LoadData(PageContext c)
    {
        var r = await c.Run(read, default);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _recent = r.Value;
    }

    protected override IComponent Content(string size)
    {
        if (_recent.Count == 0) return new Muted("files.widget.recent_none");
        var shown = _recent.Take(size == WidgetSize.Small ? 1 : size == WidgetSize.Wide ? 2 : 5);
        return new FileLines([.. shown.Select(static r => new FileLine(LinePicture.File(RemotePath.NameOf(r.Path)), new Text(RemotePath.NameOf(r.Path))) { At = r.At })]) { LabelKey = "files.fx.start_recent" };
    }
}

/// <summary>The widget "Storage" (decision 122): how full the disk of the server is, and how much of it the person's own files and Shared take. The same numbers as on the start page; machines are not asked, a sleeping NAS would keep the desk waiting.</summary>
[Part(Address, Permissions.Session)]
public sealed class StorageWidget(ReadUsage read) : Widget
{
    public const string Address = "/widgets/storage";

    private IReadOnlyList<UsageView> _usage = [];

    protected override IReadOnlyList<string> Sizes => Offered;
    public static readonly string[] Offered = [WidgetSize.Small, WidgetSize.Wide];

    protected override async ValueTask LoadData(PageContext c)
    {
        var r = await c.Run(read, default);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _usage = r.Value;
    }

    protected override IComponent Content(string size) => new Tile(_usage);

    private sealed class Tile(IReadOnlyList<UsageView> usage) : IComponent
    {
        public void Write(ref Html h)
        {
            if (usage.FirstOrDefault(static u => u.TotalBytes > 0 && u.FreeBytes is not null) is { } disk)
            {
                var (total, free) = (disk.TotalBytes!.Value, disk.FreeBytes!.Value);
                h.Open(Tag.P); h.Open(Tag.Strong); h.Bytes(free); h.Close(Tag.Strong); h.Gap(); h.T("files.widget.free_of"); h.Gap(); h.Bytes(total); h.Close(Tag.P);
                new Meter((int)Math.Clamp((total - free) * 100 / total, 0, 100), 100) { LabelKey = "files.widget.storage", Bare = true, Tone = free * 10 < total ? "warn" : "" }.Write(ref h);
            }
            foreach (var u in usage)
            {
                if (u.UsedBytes is not { } used || FilePlaces.NameKey(u.Place) is not { } name) continue;
                new Muted(new Taken(name, used)).Write(ref h);
            }
        }
    }
    private sealed class Taken(string nameKey, long bytes) : IComponent
    {
        public void Write(ref Html h) { h.T(nameKey); h.Text(": "); h.Bytes(bytes); }
    }
}
