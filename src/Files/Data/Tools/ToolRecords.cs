using Files.Explorer;
using Files.Trash;

namespace Files.Tools;

// The inputs and answers of the tools that change something (decision 92). Required arguments are not nullable, so the schema the model reads says so; paths are checked by RemotePath in the services, never trusted here.

public sealed record AiPlaces(IReadOnlyList<AiPlace> Places, string Note);

/// <summary>A place as the AI sees it; all but the name and <see cref="Released"/> only for a place with a release.</summary>
public sealed record AiPlace(string Name, bool Released, string? Id = null, bool? Nas = null, bool? Asleep = null, IReadOnlyList<string>? Folders = null, bool? ReadOnly = null);

public sealed record FolderArgs(string Place, string Dir, string Name);

public sealed record NewTextArgs(string Place, string Dir, string Name, string Text);

/// <summary><see cref="Version"/> is what <c>read_file_text</c> answered: the file is replaced only while it still holds that content.</summary>
public sealed record SaveTextArgs(string Place, string Path, string Text, string Version);

public sealed record RenameArgs(string Place, string Path, string Name);

/// <summary>What a copy or a move takes: up to 50 entries of one place and the folder they go into, in the same place or another.</summary>
public sealed record CopyArgs(string Place, string[] Paths, string TargetDir, string? TargetPlace = null);

/// <summary>A rename on a machine; <see cref="Version"/> as the preview gave it: the entry gets the name only while it is still that one (decision 110).</summary>
public sealed record RenameOnMachineArgs(string Place, string Path, string Name, string? Version = null);

/// <summary>An asked copy or move; <see cref="Versions"/>: one per path, in the same order, as the preview gave them: each entry goes only while it is still that one (decision 110).</summary>
public sealed record SendArgs(string Place, string[] Paths, string TargetDir, string? TargetPlace = null, string[]? Versions = null);

/// <summary>A copy or move that was started: <see cref="Job"/> is followed with read_job, <see cref="Id"/> is what the undo takes, <see cref="Paths"/> are the new places of the entries.</summary>
public sealed record AiJob(Guid Id, Guid Job, string Place, IReadOnlyList<string> Paths);

public sealed record PinArgs(string Place, string Path, bool Pinned);

/// <summary>The ids of items of the recycle bin, as list_trash gives them; up to 50.</summary>
public sealed record TrashArgs(Guid[] Ids);

/// <summary>What came back from the recycle bin; <see cref="Id"/> is what the undo takes.</summary>
public sealed record AiRestored(Guid Id, IReadOnlyList<RestoredItem> Restored, int Missing, string? Error);

/// <summary>
/// Up to 50 entries of one place to delete; a folder with content needs <see cref="Recursive"/>. <see cref="Versions"/>: one per path, in the same order, as the preview gave them: each entry goes only while it is still that one (decision 96).
/// </summary>
public sealed record DeleteArgs(string Place, string[] Paths, bool Recursive = false, string[]? Versions = null);

/// <summary>The ids of items of the recycle bin to remove for good, up to 50, with the version of each as the preview gave it.</summary>
public sealed record PurgeArgs(Guid[] Ids, string[]? Versions = null);

/// <summary>The new text of a file on a machine; <see cref="Version"/> is what <c>read_file_text</c> or the preview answered for the text it replaces.</summary>
public sealed record SaveOnMachineArgs(string Place, string Path, string Text, string? Version = null);

public sealed record AiPurged(int Removed);

/// <summary>A public link to one file for 1, 7 or 30 days; <see cref="Version"/> as the preview gave it: the link is made for that file and no other (decision 96).</summary>
public sealed record LinkArgs(string Place, string Path, int Days, string? Version = null);

/// <summary>The place id of a machine, as read_places gives it.</summary>
public sealed record MachineArgs(string Id);

/// <summary>The three settings of Files; a number left out takes the default.</summary>
public sealed record SettingsArgs(bool Write, int? MaxMb = null, int? PreviewMb = null);

public sealed record AiSettings(bool Write, int? MaxMb, int? PreviewMb);

/// <summary>What an asked step on a machine made or renamed.</summary>
public sealed record AiMade(string Place, string Path);

/// <summary>A copy or move the person approved: <see cref="Job"/> is followed with read_job.</summary>
public sealed record AiSent(Guid Job, string Place, IReadOnlyList<string> Paths);

/// <summary>An answer that names what was made or changed; <see cref="Id"/> is what the undo takes.</summary>
public sealed record AiDone(Guid Id, string Place, string Path);

public sealed record AiSaved(string Place, string Path, long Bytes);

/// <summary>What a step would do, for whoever approves it: the names, how many, how big, where, and whether it can be brought back.</summary>
public sealed record AiPreview(string What, string Place, IReadOnlyList<AiPreviewItem> Items, int Count, int Files, int Folders, long Bytes, bool CanBeBroughtBack, string Note);

/// <summary><see cref="Version"/> is what the call gives back for this entry, so that the step runs on this one only (decision 96).</summary>
public sealed record AiPreviewItem(string Name, string Path, string Kind, long Size, string? Version = null);

/// <summary>
/// One thing of an undo: the path as it is now (<see cref="Path"/>), where it was (<see cref="From"/>), how it looked, the short hash of a content, the id of a kept text in the recycle bin, and the fingerprint it had when the step ended
/// (<see cref="Mark"/>, decision 98; for a copy or move it is in <c>files_ai_marks</c>).
/// </summary>
public sealed record UndoItem(string Path, string? From = null, bool IsDir = false, long Size = 0, DateTimeOffset? Modified = null, string? Hash = null, Guid? TrashId = null, string? Place = null, string? Mark = null);

/// <summary>What one undo needs, kept as JSON: the place (and the other one of a move or copy), the things, the job that did it, and for a pin how it was before.</summary>
public sealed record UndoData(string? Place = null, string? TargetPlace = null, IReadOnlyList<UndoItem>? Items = null, Guid? Job = null, bool? Before = null);

/// <summary>A document to read; <see cref="Page"/> counts from 1.</summary>
public sealed record DocumentArgs(string? Place, string? Path, int Page = 1);

/// <summary>What <c>read_document_text</c> answers: <see cref="State"/> is <c>ready</c> or <c>reading</c> (ask again with the same values). <see cref="Recognised"/>: the text was read from a picture and may hold mistakes.</summary>
public sealed record DocumentText(string Place, string Path, string State, int Page, int? Pages = null, string? Text = null, bool Truncated = false, bool Recognised = false);
