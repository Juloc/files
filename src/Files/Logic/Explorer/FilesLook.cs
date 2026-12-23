using System.Text.Json;
using Base.Web.Settings;

namespace Files.Explorer;

/// <summary>
/// How a person looks at their files (decision 116): the view, the order, the panes and the width of the columns, kept with the account and not with the browser, so a phone, a PC and a window of the JulOS desk show the same. Settings of the person by base's rules
/// (nothing but the listed values is stored); the open tabs stay with the browser, where they were opened.
/// </summary>
public static class FilesLook
{
    private const string Prefix = "files.look.";
    private static readonly string[] YesNo = ["0", "1"];

    private static readonly (string Key, string[]? Allowed)[] Known =
    [
        ("view", ["details", "list", "tiles"]), ("sort", ["name", "mod", "made", "type", "size"]), ("dir", ["1", "-1"]), ("pane", ["none", "details", "preview"]),
        ("nav", YesNo), ("fav", YesNo), ("comfy", YesNo), ("hidden", YesNo), ("cols", null),
    ];

    public static IEnumerable<SettingRule> Rules => Known.Select(k => k.Allowed is { } allowed ? SettingRule.OneOf(Prefix + k.Key, SettingScope.Person, allowed) : SettingRule.Text(Prefix + k.Key, SettingScope.Person, 200));

    /// <summary>The change of one of these settings; null for a key that is none (the rule of the key checks the value).</summary>
    public static SettingChange? Change(string? key, string? value) => value is not null && Known.Any(k => k.Key == key) ? SettingChange.Text(Prefix + key, value) : null;

    /// <summary>What the script starts with: the short keys and their values as one JSON object.</summary>
    public static string Of(IReadOnlyDictionary<string, string> settings) => JsonSerializer.Serialize(Known.Where(k => settings.ContainsKey(Prefix + k.Key)).ToDictionary(k => k.Key, k => JsonSerializer.Deserialize<string>(settings[Prefix + k.Key])));
}
