using System.Text.Json.Nodes;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Files.Explorer;

namespace Files.Tools;

/// <summary>The settings of Files as they are stored (a value that is not set stays not set), so an undo puts back exactly that.</summary>
internal static class StoredSettings
{
    /// <summary>The values and whether the switch was set at all: not set means off, and stays not set after an undo.</summary>
    public static async Task<(FilesSettingsInput Values, bool SwitchSet)> ReadAsync(SqlTx tx, CancellationToken ct)
    {
        var rows = await tx.QueryAsync(FilesSettings.ConfigSql, FilesSettings.ReadRow, ct);
        int? Number(string key) => int.TryParse(rows.FirstOrDefault(r => r.Key == key).Value, out var n) ? n : null;
        return (new FilesSettingsInput(rows.FirstOrDefault(r => r.Key == FilesSettings.WriteKey).Value == "true", Number(FilesSettings.MaxKey), Number(FilesSettings.PreviewKey)),
            rows.Any(r => r.Key == FilesSettings.WriteKey));
    }

    public static JsonObject Shown(FilesSettingsInput s) => new() { ["write"] = s.Write, ["maxMb"] = s.MaxMb, ["previewMb"] = s.PreviewMb };
}

/// <summary>Changes the settings of Files (administrators); the undo puts back the former values.</summary>
[Tool]
public sealed class SetSettings(AuditStore audit, PlaceAccess access, TimeProvider clock) : Service<SettingsArgs, AiSettings>
{
    public override ServiceInfo Info => new(Op.Write, FilesPermissions.Admin, Area.Admin) { Undo = typeof(UndoSettings) };

    protected override Error? Validate(SettingsArgs i)
    {
        var v = new Validator();
        if (i.MaxMb is { } m && (m < 1 || m > FilesSettings.MaxMbLimit)) v.Fail("maxMb", Validator.OutOfRange);
        if (i.PreviewMb is { } p && (p < 1 || p > FilesSettings.PreviewMbLimit)) v.Fail("previewMb", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<AiSettings>> Run(Call<SettingsArgs> c)
    {
        if (await access.ReleasedAsync(c.Caller, c.Ct) is { Any: false }) return FileErrors.Of("not_released");
        var (before, switchSet) = await StoredSettings.ReadAsync(c.Tx, c.Ct);
        var after = new FilesSettingsInput(c.In.Write, c.In.MaxMb, c.In.PreviewMb);
        if (before == after) return FileErrors.Of("unchanged");
        await SetFilesSettings.ApplyAsync(c.Tx, audit, c.Caller, c.Client.Address, after, c.Ct);
        var id = await AiUndo.AddAsync(c.Tx, c.UserId, "settings", new UndoData(Before: switchSet, Old: before, New: after), clock.GetUtcNow(), c.Ct);
        AiUndo.Note(c, "update", "setting", "files", StoredSettings.Shown(before), StoredSettings.Shown(after));
        return new AiSettings(id, after.Write, after.MaxMb, after.PreviewMb);
    }
}

/// <summary>Puts back the settings an AI changed, while they are still as it left them.</summary>
[Tool]
public sealed class UndoSettings(AuditStore audit, PlaceAccess access) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, FilesPermissions.Admin, Area.Admin);

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        if (await access.ReleasedAsync(c.Caller, c.Ct) is { Any: false }) return FileErrors.Of("not_released");
        if (await AiUndo.TakeAsync(c.Tx, c.UserId, c.In, c.Ct) is not { Kind: "settings", Data: { Old: { } old, New: { } set } data }) return FileErrors.Of("nothing_to_undo");
        if ((await StoredSettings.ReadAsync(c.Tx, c.Ct)).Values != set) return FileErrors.Of("changed");
        await SetFilesSettings.ApplyAsync(c.Tx, audit, c.Caller, c.Client.Address, old, c.Ct);
        if (data.Before == false) await c.Tx.ExecAsync("delete from instance_settings where key = $1", c.Ct, FilesSettings.WriteKey);
        AiUndo.Note(c, "update", "setting", "files", StoredSettings.Shown(set), StoredSettings.Shown(old));
        return new None();
    }
}
