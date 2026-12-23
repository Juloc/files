using System.Text.Json.Nodes;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Files.Explorer;

namespace Files.Tools;

/// <summary>The settings of Files as they are stored (a number that is not set stays not set).</summary>
internal static class StoredSettings
{
    public static FilesSettingsInput Parse(IReadOnlyList<(string Key, string? Value)> rows)
    {
        int? Number(string key) => int.TryParse(rows.FirstOrDefault(r => r.Key == key).Value, out var n) ? n : null;
        return new FilesSettingsInput(rows.FirstOrDefault(r => r.Key == FilesSettings.WriteKey).Value == "true", Number(FilesSettings.MaxKey), Number(FilesSettings.PreviewKey));
    }

    public static JsonObject Shown(FilesSettingsInput s) => new() { ["write"] = s.Write, ["maxMb"] = s.MaxMb, ["previewMb"] = s.PreviewMb };

    public static Error? Check(SettingsArgs i)
    {
        var v = new Validator();
        if (i.MaxMb is { } m && (m < 1 || m > FilesSettings.MaxMbLimit)) v.Fail("maxMb", Validator.OutOfRange);
        if (i.PreviewMb is { } p && (p < 1 || p > FilesSettings.PreviewMbLimit)) v.Fail("previewMb", Validator.OutOfRange);
        return v.Error;
    }
}

/// <summary>Changes the settings of Files (administrators). They count for everybody, so the person is asked every time, with the former and the new value (decision 99).</summary>
[Tool]
public sealed class SetSettings(AuditStore audit, PlaceAccess access) : Service<SettingsArgs, AiSettings>
{
    public override ServiceInfo Info => new(Op.Write, FilesPermissions.Admin, Area.Admin) { GoesOut = false, Danger = Danger.Dangerous, Preview = typeof(PreviewSetSettings) };

    protected override Error? Validate(SettingsArgs i) => StoredSettings.Check(i);

    protected override async ValueTask<Result<AiSettings>> Run(Call<SettingsArgs> c)
    {
        if (await access.ReleasedAsync(c.Caller, c.Ct) is { Any: false }) return FileErrors.Of("not_released");
        var before = StoredSettings.Parse(await c.Tx.QueryAsync(FilesSettings.ConfigSql, FilesSettings.ReadRow, c.Ct));
        var after = new FilesSettingsInput(c.In.Write, c.In.MaxMb, c.In.PreviewMb);
        if (before == after) return FileErrors.Of("unchanged");
        await SetFilesSettings.ApplyAsync(c.Tx, audit, c.Caller, c.Client.Address, after, c.Ct);
        AiUndo.Note(c, "update", "setting", "files", StoredSettings.Shown(before), StoredSettings.Shown(after));
        return new AiSettings(after.Write, after.MaxMb, after.PreviewMb);
    }
}

[NoTool("the preview of set_settings, shown with the question")]
public sealed class PreviewSetSettings(PlaceAccess access, FilesSettings settings) : Service<SettingsArgs, AiPreview>
{
    public override ServiceInfo Info => new(Op.Execute, FilesPermissions.Admin, Area.Admin) { ReadsOnly = true };

    protected override Error? Validate(SettingsArgs i) => StoredSettings.Check(i);

    protected override async ValueTask<Result<AiPreview>> Run(Call<SettingsArgs> c)
    {
        if (await access.ReleasedAsync(c.Caller, c.Ct) is { Any: false }) return FileErrors.Of("not_released");
        var before = StoredSettings.Parse(await settings.RowsAsync(c.Ct));
        static string Switch(bool on) => on ? "on" : "off";
        static string Size(int? mb, int fallback) => mb is { } n ? $"{n} MB" : $"the default ({fallback} MB)";
        var values = new (string Name, string Old, string New)[]
        {
            ("Changing files on machines and the NAS", Switch(before.Write), Switch(c.In.Write)),
            ("Largest file and operation", Size(before.MaxMb, FilesSettings.DefaultMaxMb), Size(c.In.MaxMb, FilesSettings.DefaultMaxMb)),
            ("Largest preview", Size(before.PreviewMb, FilesSettings.DefaultPreviewMb), Size(c.In.PreviewMb, FilesSettings.DefaultPreviewMb)),
        };
        var items = values.Select(v => new AiPreviewItem(v.Name, $"{v.Old} -> {v.New}", "setting", 0)).ToList();
        return new AiPreview("Change the settings of Files", "Files", items, values.Count(v => v.Old != v.New), 0, 0, 0, true,
            "They count for everybody from the next request on. " + string.Join(" ", values.Where(v => v.Old != v.New).Select(v => $"{v.Name}: {v.Old} -> {v.New}.")));
    }
}
