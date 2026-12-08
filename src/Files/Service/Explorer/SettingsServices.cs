using Base.Accounts;
using Base.Core;
using Base.Service;

namespace Files.Explorer;

/// <summary>The permission of the settings of the explorer: the role administrator holds it (it holds every permission and names none).</summary>
public static class FilesPermissions
{
    public const string Admin = "files.admin";
}

/// <summary>The three settings as they are now (<see cref="FilesSettings"/>), for the settings page.</summary>
[NoTool("the settings of the explorer are the administrator's own (decision 4)")]
public sealed class ReadFilesSettings : Service<None, FilesConfig>
{
    public override ServiceInfo Info => new(Op.Read, FilesPermissions.Admin, Area.Admin);

    protected override async ValueTask<Result<FilesConfig>> Run(Call<None> c) =>
        FilesSettings.Parse(await c.Sql.QueryAsync(FilesSettings.ConfigSql, FilesSettings.ReadRow, c.Ct));
}

/// <summary>
/// Sets "Write files" (off by default; reading, viewing and downloading stay on), the largest file and operation (MB) and the largest preview (MB); an empty number forgets the value (the default counts again). A step-up (the old JulOS wanted a fresh
/// authenticator code for every security setting) and a line in the history of the accounts. It takes effect on the next request, without a restart.
/// </summary>
[NoTool("the settings of the explorer are the administrator's own (decision 4)")]
public sealed class SetFilesSettings(AuditStore audit) : Service<FilesSettingsInput, None>
{
    public const string Purpose = "files.settings";

    public override ServiceInfo Info => new(Op.Write, FilesPermissions.Admin, Area.Admin) { StepUp = Purpose };

    protected override Error? Validate(FilesSettingsInput input)
    {
        var v = new Validator();
        if (input.MaxMb is { } m && (m < 1 || m > FilesSettings.MaxMbLimit)) v.Fail("max_mb", Validator.OutOfRange);
        if (input.PreviewMb is { } p && (p < 1 || p > FilesSettings.PreviewMbLimit)) v.Fail("preview_mb", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<FilesSettingsInput> c)
    {
        await Put(c, FilesSettings.WriteKey, c.In.Write ? "true" : "false");
        await Put(c, FilesSettings.MaxKey, c.In.MaxMb?.ToString());
        await Put(c, FilesSettings.PreviewKey, c.In.PreviewMb?.ToString());
        await audit.AddAsync(c.Tx, c.Caller.Name, "files.settings", c.Client.Address,
            $"write: {(c.In.Write ? "on" : "off")}, largest file: {(c.In.MaxMb?.ToString() ?? "default")} MB, largest preview: {(c.In.PreviewMb?.ToString() ?? "default")} MB", c.Ct);
        return new None();
    }

    /// <summary>The value is a JSON number or boolean written by us from a checked input; null forgets the row.</summary>
    private static async Task Put(Call<FilesSettingsInput> c, string key, string? json)
    {
        if (json is null) { await c.Tx.ExecAsync("delete from instance_settings where key = $1", c.Ct, key); return; }
        await c.Tx.ExecAsync("insert into instance_settings (key, value) values ($1, $2::jsonb) on conflict (key) do update set value = excluded.value, updated_at = now()", c.Ct, key, json);
    }
}
