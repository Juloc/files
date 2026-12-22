using Base.Data;
using Base.Web.Settings;
using Npgsql;

namespace Files.Explorer;

/// <summary>What the explorer's settings say right now: whether changes are allowed, the largest file (and operation), the largest preview.</summary>
public sealed record FilesConfig(bool Write, int MaxMb, int PreviewMb)
{
    public long MaxBytes => MaxMb * 1024L * 1024L;
    public long PreviewBytes => PreviewMb * 1024L * 1024L;
}

/// <summary>
/// The settings of the explorer (OPS-03, instance, decision 4): <c>files.write</c> (the switch "Write files", off by default, reading stays on), <c>files.max_mb</c> (the largest file and the largest operation, 1 to 65536, default 2048) and
/// <c>files.preview_mb</c> (the largest image or PDF the preview shows, 1 to 1024, default 50). They replace JULOS_FILES_WRITE, JULOS_FILES_MAX_MB and JULOS_FILES_PREVIEW_MB of the old JulOS and the two security settings behind them; they take effect on
/// the next request, without a restart. A value that is not valid never switches writing on: it falls back to the default.
/// </summary>
public sealed class FilesSettings(NpgsqlDataSource db)
{
    public const string WriteKey = "files.write", MaxKey = "files.max_mb", PreviewKey = "files.preview_mb";
    public const int DefaultMaxMb = 2048, DefaultPreviewMb = 50, MaxMbLimit = 65536, PreviewMbLimit = 1024;

    public static SettingRule WriteRule => SettingRule.Bool(WriteKey, SettingScope.Instance);
    public static SettingRule MaxRule => SettingRule.Int(MaxKey, SettingScope.Instance, 1, MaxMbLimit);
    public static SettingRule PreviewRule => SettingRule.Int(PreviewKey, SettingScope.Instance, 1, PreviewMbLimit);

    /// <summary>The one statement that reads the three values (to run on any connection: <c>await c.Sql.QueryAsync(ConfigSql, ReadRow, ct)</c>, then <see cref="Parse"/>).</summary>
    public const string ConfigSql = "select key, value #>> '{}' from instance_settings where key in ('files.write', 'files.max_mb', 'files.preview_mb')";

    public static (string Key, string? Value) ReadRow(NpgsqlDataReader r) => (r.GetString(0), r.TextOrNull(1));

    /// <summary>The rows as the config; a missing or invalid value is the default (writing: off).</summary>
    public static FilesConfig Parse(IEnumerable<(string Key, string? Value)> rows)
    {
        string? Get(string key) => rows.Where(r => r.Key == key).Select(r => r.Value).FirstOrDefault();
        int Number(string key, int fallback, int max) => int.TryParse(Get(key), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= max ? n : fallback;
        return new FilesConfig(Get(WriteKey) == "true", Number(MaxKey, DefaultMaxMb, MaxMbLimit), Number(PreviewKey, DefaultPreviewMb, PreviewMbLimit));
    }

    /// <summary>The stored rows themselves, for a caller without a connection of the request.</summary>
    public Task<List<(string Key, string? Value)>> RowsAsync(CancellationToken ct) => db.QueryAsync(ConfigSql, ReadRow, ct);

    /// <summary>The same for a caller that has no connection of the request (an Execute service): one trip.</summary>
    public async Task<FilesConfig> ReadAsync(CancellationToken ct) => Parse(await db.QueryAsync(ConfigSql, ReadRow, ct));
}
