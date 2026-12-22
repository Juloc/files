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
public sealed class HistoryPage(ReadFilesAudit read) : Page
{
    private static readonly HashSet<string> Actions = ["list", "mkdir", "rename", "delete", "copy", "move", "upload", "download", "text", "preview", "save", "link", "unlink", "restore", "purge", "conn_add", "conn_change", "conn_remove", "give", "keep", "ai_release", "ai_end", "ai_noask_on", "ai_noask_off"];
    private static readonly HashSet<string> Results = ["started", "ok", "failed", "denied", "cancelled"];

    private IReadOnlyList<FileAuditEntry> _entries = [];

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new AuditInput(100));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _entries = result.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("files.history").Sub("files.history_sub").Back("/settings");
        var columns = new Column<FileAuditEntry>[]
        {
            new("files.audit.col.at", static (ref Html h, FileAuditEntry e) => h.At(e.At)) { Width = ColumnWidth.Medium },
            new("files.audit.col.action", static (ref Html h, FileAuditEntry e) => { if (Actions.Contains(e.Action)) h.T("files.audit.action." + e.Action); else h.Text(e.Action); }) { Width = ColumnWidth.Medium },
            new("files.audit.col.place", static (ref Html h, FileAuditEntry e) => h.Text(e.Place)) { From = ColumnFrom.M, Width = ColumnWidth.Narrow },
            new("files.audit.col.path", static (ref Html h, FileAuditEntry e) => Files.Drive.DriveShared.WritePath(ref h, e.Place == Files.Drive.DrivePlace.Place.Name, e.Path ?? "")) { Wrap = true, From = ColumnFrom.M, OwnLine = true, PhoneOrder = 9 },
            new("files.audit.col.result", static (ref Html h, FileAuditEntry e) =>
                StateTag.Write(ref h, e.Result switch { "ok" => "ok", "started" => "waiting", "cancelled" => "hidden", "denied" => "blocked", _ => "warn" }, Results.Contains(e.Result) ? "files.audit.result." + e.Result : "files.audit.result.failed", null, null, true)) { State = true },
            new("files.audit.col.detail", static (ref Html h, FileAuditEntry e) => h.Text(e.Detail ?? "")) { Wrap = true, PhoneHide = true },
        };
        page.Add(new Table<FileAuditEntry>(_entries, columns, "files.audit.empty") { Explorer = true, LabelKey = "files.history", Empty = new EmptyState("list", "files.audit.empty", "files.audit.empty_text") });
    }
}

/// <summary>
/// The settings of the explorer (decision 4): the switch "Write files" (off: reading, looking and downloading stay), the largest file or operation and the largest preview, in MB; an empty number takes the default. They take effect on the next request.
/// A dangerous step (AUTH-15): the proof first, and the post runs again after it. The role administrator alone; a line goes to the history of the accounts.
/// </summary>
[Page(FileLinks.Root + "/settings", FilesPermissions.Admin, MaxBody = 8192)]
// 100 entries of six columns, each with its phone lines beside the cells: about 1 kB an entry
[Budget(Calls = 3, Trips = 3, Kb = 110)]
public sealed class FilesSettingsPage(ReadFilesSettings read, SetFilesSettings set) : Page
{
    private FilesConfig _config = new(false, FilesSettings.DefaultMaxMb, FilesSettings.DefaultPreviewMb);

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
        if (maxBad || previewBad) return PageResult.Again(new Error(ErrorKind.Invalid, "invalid", "Not a number.", new Dictionary<string, string> { [maxBad ? "max_mb" : "preview_mb"] = Validator.NotValid }));
        var result = await c.Run(set, new FilesSettingsInput(form.Get("write") == "1", max, preview));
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
                    new FormSwitch("write", "files.setting.write", Form, _config.Write, "files.setting.write_hint"),
                    new FormControl("max_mb", "files.setting.max_mb", Form, ControlKind.Number, start: _config.MaxMb.ToString(System.Globalization.CultureInfo.InvariantCulture)).Hint("files.setting.max_mb_hint").Hints(inputmode: "numeric"),
                    new FormControl("preview_mb", "files.setting.preview_mb", Form, ControlKind.Number, start: _config.PreviewMb.ToString(System.Globalization.CultureInfo.InvariantCulture)).Hint("files.setting.preview_mb_hint").Hints(inputmode: "numeric")
                    ) { Id = "files-settings" }));
        // the one save of the area sits in the pill (UI-26); it posts the form above through form= and so works without script
        page.Add(new ActionBar(null, null, new Button("common.save", ButtonKind.Primary) { FormId = "files-settings", IconName = Ic.Check }) { Pill = true });
    }
}
