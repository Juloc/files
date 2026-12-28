using Base.Core;

namespace Files.Explorer;

/// <summary>
/// The fixed codes of the explorer and what kind of refusal each is. A code has a text in both languages, <c>err.files.&lt;code&gt;</c> (I18N-02); the message of an <see cref="Error"/> is English for programs and never shown. The code of an exception is
/// never its text (that can hold paths or names of a library).
/// </summary>
public static class FileErrors
{
    private static readonly Dictionary<string, ErrorKind> Kinds = new()
    {
        ["not_found"] = ErrorKind.NotFound, ["denied"] = ErrorKind.Forbidden, ["exists"] = ErrorKind.Conflict, ["not_empty"] = ErrorKind.Conflict,
        ["not_a_directory"] = ErrorKind.Invalid, ["not_a_file"] = ErrorKind.Invalid, ["connection_lost"] = ErrorKind.BadGateway, ["failed"] = ErrorKind.BadGateway,
        ["too_many_items"] = ErrorKind.TooLarge, ["too_deep"] = ErrorKind.TooLarge, ["too_large"] = ErrorKind.TooLarge,
        ["into_itself"] = ErrorKind.Invalid, ["same_place"] = ErrorKind.Invalid, ["type_mismatch"] = ErrorKind.Conflict, ["target_is_link"] = ErrorKind.Conflict,
        ["no_space"] = ErrorKind.TooLarge, ["locked"] = ErrorKind.Conflict, ["key_ended"] = ErrorKind.Unauthorized,
        ["root_forbidden"] = ErrorKind.Invalid, ["protected_path"] = ErrorKind.Forbidden,
        ["root_off"] = ErrorKind.Forbidden, ["root_not_permitted"] = ErrorKind.Forbidden, ["root_offline"] = ErrorKind.Conflict, ["root_outdated"] = ErrorKind.Conflict, ["root_paused"] = ErrorKind.Forbidden, ["root_helper"] = ErrorKind.BadGateway,
        ["invalid_name"] = ErrorKind.Invalid, ["invalid_path"] = ErrorKind.Invalid, ["invalid_request"] = ErrorKind.Invalid,
        ["not_text"] = ErrorKind.Invalid, ["not_document"] = ErrorKind.Invalid, ["document_unreadable"] = ErrorKind.Invalid, ["document_page"] = ErrorKind.NotFound, ["preview_type"] = ErrorKind.Invalid, ["preview_content"] = ErrorKind.Invalid, ["preview_too_large"] = ErrorKind.TooLarge, ["preview_root_type"] = ErrorKind.Invalid,
        ["machine_read_only"] = ErrorKind.Forbidden, ["root_ticket"] = ErrorKind.Forbidden, ["root_never_ai"] = ErrorKind.Forbidden, ["nas_asleep"] = ErrorKind.Conflict, ["not_released"] = ErrorKind.Forbidden, ["ai_person_only"] = ErrorKind.Forbidden, ["too_many_releases"] = ErrorKind.TooLarge, ["on_machine"] = ErrorKind.Invalid, ["on_local"] = ErrorKind.Invalid, ["nothing_to_undo"] = ErrorKind.NotFound, ["unchanged"] = ErrorKind.Conflict, ["no_bin"] = ErrorKind.Conflict, ["audit_failed"] = ErrorKind.Failed,
        ["connection_not_found"] = ErrorKind.NotFound, ["target_not_allowed"] = ErrorKind.Forbidden, ["password_required"] = ErrorKind.Conflict, ["login_required"] = ErrorKind.Conflict, ["password_unreadable"] = ErrorKind.Conflict,
        ["logon_failed"] = ErrorKind.Invalid, ["unreachable"] = ErrorKind.BadGateway, ["timeout"] = ErrorKind.GatewayTimeout, ["sftp_unavailable"] = ErrorKind.BadGateway,
        ["host_key_changed"] = ErrorKind.Conflict, ["too_many_sessions"] = ErrorKind.TooMany,
        ["slow"] = ErrorKind.GatewayTimeout, ["version_needed"] = ErrorKind.Invalid, ["asks_there"] = ErrorKind.Forbidden, ["refused"] = ErrorKind.Forbidden, ["rate_limited"] = ErrorKind.TooMany, ["busy"] = ErrorKind.TooMany, ["job_not_found"] = ErrorKind.NotFound, ["cancelled"] = ErrorKind.Invalid, ["too_many_pins"] = ErrorKind.TooLarge, ["changed"] = ErrorKind.Conflict,
        ["link_place"] = ErrorKind.Invalid, ["search_place"] = ErrorKind.Invalid, ["trash_place"] = ErrorKind.Invalid, ["trash_lost"] = ErrorKind.NotFound, ["restore_parent_file"] = ErrorKind.Conflict, ["trash_other_disk"] = ErrorKind.Conflict, ["too_many_links"] = ErrorKind.TooLarge,
        // JulOS and its vault (decision 64): the codes of Files.Julos.JulosCodes
        ["julos_not_connected"] = ErrorKind.Unavailable, ["julos_no_right"] = ErrorKind.Forbidden, ["julos_denied"] = ErrorKind.Unavailable, ["julos_unknown_person"] = ErrorKind.Unavailable,
        ["julos_unreachable"] = ErrorKind.BadGateway, ["julos_busy"] = ErrorKind.TooMany, ["julos_failed"] = ErrorKind.BadGateway,
        // the NAS app (decision 71): the codes of Files.Nas.NasCodes
        ["nas_not_connected"] = ErrorKind.Unavailable, ["nas_unreachable"] = ErrorKind.BadGateway, ["nas_no_right"] = ErrorKind.Forbidden, ["nas_denied"] = ErrorKind.Unavailable, ["nas_not_confirmed"] = ErrorKind.Forbidden,
        ["nas_wake_not_allowed"] = ErrorKind.Forbidden, ["nas_quiet_hours"] = ErrorKind.Forbidden, ["nas_paused"] = ErrorKind.Conflict, ["nas_too_soon"] = ErrorKind.TooMany, ["nas_daily_cap"] = ErrorKind.TooMany,
        ["nas_agent_offline"] = ErrorKind.Unavailable, ["nas_lease_lost"] = ErrorKind.NotFound, ["nas_not_place"] = ErrorKind.NotFound, ["nas_not_ready"] = ErrorKind.GatewayTimeout, ["nas_failed"] = ErrorKind.BadGateway,
        // Google Drive (decision 78): the connection ended; a place that can only be read
        ["drive_connect"] = ErrorKind.Conflict, ["read_only"] = ErrorKind.Forbidden,
        // the pick and save windows for other apps (decision 74)
        ["pick_not_connected"] = ErrorKind.NotFound, ["pick_none"] = ErrorKind.Invalid, ["pick_too_many"] = ErrorKind.Invalid, ["pick_root"] = ErrorKind.Forbidden, ["pick_no_subject"] = ErrorKind.Forbidden, ["pick_too_many_documents"] = ErrorKind.Invalid, ["pick_not_accepted"] = ErrorKind.Invalid, ["save_place"] = ErrorKind.Invalid,
        ["vault_missing"] = ErrorKind.NotFound, ["vault_conflict"] = ErrorKind.Conflict, ["vault_full"] = ErrorKind.TooLarge, ["vault_too_large"] = ErrorKind.TooLarge,
    };

    public static bool Known(string code) => Kinds.ContainsKey(code);

    /// <summary>The error of a code (an unknown code is <c>failed</c>).</summary>
    public static Error Of(string code)
    {
        if (!Kinds.TryGetValue(code, out var kind)) (code, kind) = ("failed", ErrorKind.BadGateway);
        return new Error(kind, "files." + code, Messages.GetValueOrDefault(code) ?? "The file operation was refused: " + code + ".");
    }

    /// <summary>The codes a model meets that need more than their name to act on (the message of an <see cref="Error"/> is for programs and models, never shown to a person).</summary>
    private static readonly Dictionary<string, string> Messages = new()
    {
        ["root_never_ai"] = "Reading as root is only for the person in the browser.",
        ["not_released"] = "This is not released for the AI. Only the person can release it: in Files, the menu (\u22ee) of the folder or place, \"F\u00fcr die KI freigeben\" (\"Release for the AI\").",
        ["ai_person_only"] = "Only the person releases folders for the AI, in the browser.",
        ["nas_asleep"] = "The NAS is asleep; nothing was asked of it. Wake it with the NAS app's tool nas_wake, then ask again.",
        ["on_machine"] = "This place is a machine, which has no recycle bin: use save_text_on_machine.",
        ["on_local"] = "Nothing on a machine is changed by this: use the tool without _on_machine (save_text for a text, which keeps the former one in the recycle bin).",
        ["machine_read_only"] = "The person set this machine to \"Read only\" in Files. Only the person can change that: in Files, the menu (\u22ee) of the machine.",
        ["asks_there"] = "On this machine or the NAS the AI asks the person before every change. Use the tool with _on_machine (make_folder_on_machine, create_text_on_machine, rename_on_machine, copy_on_machine, move_on_machine), or the person switches \"Without asking\" on for this release in Files (Settings, Released for the AI).",
        ["changed"] = "It changed since it was read. Read it again.",
        ["version_needed"] = "Nothing was done: give the version of every entry (the preview of this tool names them; the current ones are in fields.versions, in the order of the entries) and call again.",
        ["unchanged"] = "Nothing to change: it is like that already.",
        ["nothing_to_undo"] = "There is nothing to undo here (used already, or too old).",
        ["no_bin"] = "A machine has no recycle bin, so this is not undone by deleting; the person removes it in Files.",
    };

    /// <summary>The error of an exception; a problem with a host key carries what the page shows for the confirmation in the fields (<c>key</c>, <c>fingerprint</c>, <c>algorithm</c>, <c>known</c>).</summary>
    public static Error Of(Exception e) => e is PlaceProblem { Detail: { } detail } p ? Of(Code(e)) with { Fields = detail } : Of(Code(e));

    /// <summary>The code of an exception: a rule, a failure of the place, a problem opening it, or a cancel.</summary>
    public static string Code(Exception e) => e switch
    {
        FileRuleException r => Known(r.Code) ? r.Code : "failed",
        PlaceProblem p => Known(p.Code) ? p.Code : "failed",
        RemoteFileException f => f.Error switch
        {
            RemoteFileError.NotFound => "not_found", RemoteFileError.Denied => "denied", RemoteFileError.Exists => "exists", RemoteFileError.NotEmpty => "not_empty",
            RemoteFileError.NotADirectory => "not_a_directory", RemoteFileError.OtherDevice => "trash_other_disk", RemoteFileError.Closed => "connection_lost", _ => "failed",
        },
        OperationCanceledException => "cancelled",
        IOException { HResult: 28 } => "no_space",          // the disk is full (ENOSPC)
        IOException or InvalidOperationException => "connection_lost",
        _ => "failed",
    };
}
