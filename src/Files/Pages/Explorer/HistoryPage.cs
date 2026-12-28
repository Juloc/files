using Base.Core;
using Base.Service;
using Base.Ui;

namespace Files.Explorer;

/// <summary>
/// The history of the person's own explorer (decision 5): every changing step, every read as root and every failure, newest first (the last 100; the newest 2000 are kept). Paths, counts and short codes only; never a content, never a password. The line
/// "started" is written before a step runs and cannot be missing when the step was done (the history is fail-closed).
/// </summary>
[Page(FileLinks.Root + "/history", Permissions.Session, MaxBody = 4096)]
// 100 entries of six columns, each with its phone lines beside the cells: about 1 kB an entry
[Budget(Calls = 3, Trips = 3, Kb = 110)]
public sealed class HistoryPage(ReadFilesAudit read, ReadPlaces places) : Page
{
    private static readonly HashSet<string> Actions = ["list", "mkdir", "rename", "delete", "copy", "move", "upload", "download", "text", "preview", "save", "link", "unlink", "restore", "purge", "conn_add", "conn_change", "conn_remove", "give", "keep", "ai_release", "ai_end", "ai_noask_on", "ai_noask_off", "former_keep", "former_delete"];
    private static readonly HashSet<string> Results = ["started", "ok", "failed", "denied", "cancelled"];

    private IReadOnlyList<FileAuditEntry> _entries = [];
    private Dictionary<string, string> _names = [];

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new AuditInput(100));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        // "started" is the proof that a step was written down before it ran; once its end is there too, one line says it all
        _entries = WithoutEnded(result.Value);
        if (_entries.Any(e => Guid.TryParse(e.Place, out _) || e.Place.StartsWith("h-", StringComparison.Ordinal)) && await c.Run(places, default) is { Ok: true } all) _names = all.Value.Places.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First().Name);
    }

    /// <summary>
    /// The lines without the "started" ones whose own end is there. An end belongs to the last start of the same step before it, once: a run that was cut off has no end and stays to be seen, also when the same step succeeds later.
    /// </summary>
    public static IReadOnlyList<FileAuditEntry> WithoutEnded(IReadOnlyList<FileAuditEntry> lines)
    {
        var open = new Dictionary<(string, string, string?), Stack<long>>();
        var ended = new HashSet<long>();
        foreach (var e in lines.OrderBy(e => e.Id))
        {
            var step = (e.Place, e.Action, e.Path);
            if (e.Result == "started") { if (!open.TryGetValue(step, out var starts)) open[step] = starts = new(); starts.Push(e.Id); }
            else if (open.TryGetValue(step, out var starts) && starts.TryPop(out var id)) ended.Add(id);
        }
        return lines.Where(e => !ended.Contains(e.Id)).ToList();
    }

    /// <summary>A place's own name; the app's own places are stored by an English one, also in "from → to".</summary>
    private void Place(ref Html h, string place)
    {
        var parts = place.Split(" → ");
        for (var i = 0; i < parts.Length; i++)
        {
            if (i > 0) h.Text(" → ");
            if (parts[i] == PlaceAccess.MineName) h.T(FilePlaces.NameKey(FilePlaces.MineId)!);
            else if (parts[i] == PlaceAccess.SharedName) h.T(FilePlaces.NameKey(FilePlaces.SharedId)!);
            else h.Text(_names.GetValueOrDefault(parts[i]) ?? parts[i]);          // a machine that never opened stands there by its id
        }
    }

    /// <summary>What the detail says in the person's words: the reason of a failure; the marks of the program itself ("trash", "recursive") say nothing to a person.</summary>
    private static void Detail(ref Html h, FileAuditEntry e)
    {
        if (e.Via is { Length: > 0 } computer) { h.T("files.audit.via"); h.Text(": " + computer + " "); }
        if (e.Result is "failed" or "denied" && e.Detail is { Length: > 0 } code && FxTexts.ErrorCodes.Contains(code)) h.T("err.files." + code);
        else if (e.Action is "give" or "keep") h.Text(e.Detail ?? "");          // the app it went to or came from
        else if (e.Detail is "overwrite") h.T("files.audit.detail.overwrite");
        else if (e.Detail is { } left && left.StartsWith("left ", StringComparison.Ordinal)) { h.T("files.job.left"); h.Text(": " + left[5..]); }
    }

    public override void Define(PageBody page)
    {
        page.Title("files.history").Sub("files.history_sub").Back("/settings");
        var columns = new Column<FileAuditEntry>[]
        {
            new("files.audit.col.at", static (ref Html h, FileAuditEntry e) => h.At(e.At)) { Width = ColumnWidth.Medium },
            new("files.audit.col.action", static (ref Html h, FileAuditEntry e) => { if (Actions.Contains(e.Action)) h.T("files.audit.action." + e.Action); else h.Text(e.Action); }) { Width = ColumnWidth.Medium },
            new("files.audit.col.place", (ref Html h, FileAuditEntry e) => Place(ref h, e.Place)) { From = ColumnFrom.M, Width = ColumnWidth.Narrow },
            new("files.audit.col.path", static (ref Html h, FileAuditEntry e) => Files.Drive.DriveShared.WritePath(ref h, e.Place.StartsWith(Files.Drive.DrivePlace.Name, StringComparison.Ordinal), e.Path ?? "")) { Wrap = true, From = ColumnFrom.M, OwnLine = true, PhoneOrder = 9 },
            new("files.audit.col.result", static (ref Html h, FileAuditEntry e) =>
                StateTag.Write(ref h, e.Result switch { "ok" => "ok", "started" => "waiting", "cancelled" => "hidden", "denied" => "blocked", _ => "warn" }, Results.Contains(e.Result) ? "files.audit.result." + e.Result : "files.audit.result.failed", null, null, true)) { State = true, Width = ColumnWidth.Medium },
            new("files.audit.col.detail", static (ref Html h, FileAuditEntry e) => Detail(ref h, e)) { Wrap = true, PhoneHide = true },
        };
        page.Add(new Table<FileAuditEntry>(_entries, columns, "files.audit.empty") { Explorer = true, LabelKey = "files.history", Empty = new EmptyState("list", "files.audit.empty", "files.audit.empty_text") });
    }
}

/// <summary>
/// The settings of the explorer (decision 4): the largest file or operation and the largest preview, in MB; an empty number takes the default. They take effect on the next request.
/// A dangerous step (AUTH-15): the proof first, and the post runs again after it. The role administrator alone; a line goes to the history of the accounts.
/// </summary>
[Page(FileLinks.Root + "/settings", FilesPermissions.Admin, MaxBody = 8192)]
[Budget(Calls = 3, Trips = 3, Kb = 100)]
public sealed class FilesSettingsPage(ReadFilesSettings read, SetFilesSettings set) : Page
{
    private FilesConfig _config = new(FilesSettings.DefaultMaxMb, FilesSettings.DefaultPreviewMb);

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _config = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var (max, maxBad) = Number(form.Get("max_mb"));
        var (preview, previewBad) = Number(form.Get("preview_mb"));
        var (gb, gbBad) = Number(form.Get("reserve_gb"));
        var (percent, percentBad) = Number(form.Get("reserve_percent"));
        if (maxBad || previewBad || gbBad || percentBad) return PageResult.Again(new Error(ErrorKind.Invalid, "invalid", "Not a number.", new Dictionary<string, string> { [maxBad ? "max_mb" : previewBad ? "preview_mb" : gbBad ? "reserve_gb" : "reserve_percent"] = Validator.NotValid }));
        var result = await c.Run(set, new FilesSettingsInput(max, preview, gb, percent, Reserve: true));
        return result.Ok ? PageResult.Redirect("/files/settings", "files.settings_saved") : PageResult.Again(result.Error!);
    }

    /// <summary>An empty field forgets the value; text that is no whole number is the person's mistake at that field.</summary>
    private static (int? Value, bool Bad) Number(string text) =>
        string.IsNullOrWhiteSpace(text) ? (null, false) : int.TryParse(text.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? (n, false) : (null, true);

    public override void Define(PageBody page)
    {
        page.Title("files.area_files").Sub("files.area_files_sub").Back("/settings");
        page.Add(new Card(null,
                new Muted("files.settings_text"),
                new ProblemNotice(Form.Problem),
                new Form("/files/settings",
                    new FormControl("max_mb", "files.setting.max_mb", Form, ControlKind.Number, start: _config.MaxMb.ToString(System.Globalization.CultureInfo.InvariantCulture)).Hint("files.setting.max_mb_hint").Hints(inputmode: "numeric"),
                    new FormControl("preview_mb", "files.setting.preview_mb", Form, ControlKind.Number, start: _config.PreviewMb.ToString(System.Globalization.CultureInfo.InvariantCulture)).Hint("files.setting.preview_mb_hint").Hints(inputmode: "numeric"),
                    new FormControl("reserve_gb", "files.setting.reserve_gb", Form, ControlKind.Number, start: _config.ReserveGb.ToString(System.Globalization.CultureInfo.InvariantCulture)).Hint("files.setting.reserve_gb_hint").Hints(inputmode: "numeric"),
                    new FormControl("reserve_percent", "files.setting.reserve_percent", Form, ControlKind.Number, start: _config.ReservePercent.ToString(System.Globalization.CultureInfo.InvariantCulture)).Hint("files.setting.reserve_percent_hint").Hints(inputmode: "numeric")
                    ) { Id = "files-settings", Autosave = true }));         // every change saves at once (the owner, 22 Dec)
    }
}
