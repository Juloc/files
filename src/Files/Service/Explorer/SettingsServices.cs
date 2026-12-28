using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;

namespace Files.Explorer;

/// <summary>The permission of the settings of the explorer: the role administrator holds it (it holds every permission and names none).</summary>
public static class FilesPermissions
{
    public const string Admin = "files.admin";
}

/// <summary>The settings as they are now (<see cref="FilesSettings"/>), for the settings page.</summary>
[Tool]
public sealed class ReadFilesSettings(PlaceAccess access) : Service<None, FilesConfig>
{
    public override ServiceInfo Info => new(Op.Read, FilesPermissions.Admin, Area.Admin);

    protected override async ValueTask<Result<FilesConfig>> Run(Call<None> c)
    {
        if (await access.ReleasedAsync(c.Caller, c.Ct) is { Any: false }) return FileErrors.Of("not_released");
        return FilesSettings.Parse(await c.Sql.QueryAsync(FilesSettings.ConfigSql, FilesSettings.ReadRow, c.Ct));
    }
}

/// <summary>
/// Sets the largest file and operation (MB) and the largest preview (MB); an empty number forgets the value (the default counts again). A line in the history of the accounts. It takes effect on the next request, without a restart.
/// </summary>
[NoTool("the AI's tool is Files.Tools.SetSettings, which can be undone (decision 92)")]
public sealed class SetFilesSettings(AuditStore audit) : Service<FilesSettingsInput, None>
{
    public const string Purpose = "files.settings";

    public override ServiceInfo Info => new(Op.Write, FilesPermissions.Admin, Area.Admin);

    protected override Error? Validate(FilesSettingsInput input)
    {
        var v = new Validator();
        if (input.MaxMb is { } m && (m < 1 || m > FilesSettings.MaxMbLimit)) v.Fail("max_mb", Validator.OutOfRange);
        if (input.PreviewMb is { } p && (p < 1 || p > FilesSettings.PreviewMbLimit)) v.Fail("preview_mb", Validator.OutOfRange);
        if (input.ReserveGb is { } g && (g < 0 || g > FilesSettings.ReserveGbLimit)) v.Fail("reserve_gb", Validator.OutOfRange);
        if (input.ReservePercent is { } r && (r < 0 || r > FilesSettings.ReservePercentLimit)) v.Fail("reserve_percent", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<FilesSettingsInput> c)
    {
        await ApplyAsync(c.Tx, audit, c.Caller, c.Client.Address, c.In, c.Ct);
        return new None();
    }

    /// <summary>Writes the settings and the line about them, for the browser and for the AI's tool and its undo.</summary>
    internal static async Task ApplyAsync(SqlTx tx, AuditStore audit, Caller caller, string address, FilesSettingsInput i, CancellationToken ct)
    {
        await Put(tx, FilesSettings.MaxKey, i.MaxMb?.ToString(), ct);
        await Put(tx, FilesSettings.PreviewKey, i.PreviewMb?.ToString(), ct);
        if (i.Reserve)
        {
            await Put(tx, FilesSettings.ReserveGbKey, i.ReserveGb?.ToString(), ct);
            await Put(tx, FilesSettings.ReservePercentKey, i.ReservePercent?.ToString(), ct);
        }
        await audit.AddAsync(tx, caller.Name, "files.settings", address,
            $"largest file: {(i.MaxMb?.ToString() ?? "default")} MB, largest preview: {(i.PreviewMb?.ToString() ?? "default")} MB" + (i.Reserve ? $", kept free: {(i.ReserveGb?.ToString() ?? "default")} GB or {(i.ReservePercent?.ToString() ?? "default")} %" : ""), ct);
    }

    /// <summary>The value is a JSON number or boolean written by us from a checked input; null forgets the row.</summary>
    private static async Task Put(SqlTx tx, string key, string? json, CancellationToken ct)
    {
        if (json is null) { await tx.ExecAsync("delete from instance_settings where key = $1", ct, key); return; }
        await tx.ExecAsync("insert into instance_settings (key, value) values ($1, $2::jsonb) on conflict (key) do update set value = excluded.value, updated_at = now()", ct, key, json);
    }
}
