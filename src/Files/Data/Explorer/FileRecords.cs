namespace Files.Explorer;

// The inputs and outputs of the services of the explorer (SVC-01). Paths are checked by RemotePath in the logic, never trusted here.

/// <summary>A place and, inside it, a path (a folder to list). <see cref="Login"/> and <see cref="Password"/> are typed for this opening and never logged (<see cref="Remember"/>: keep them, decision 69); <see cref="AcceptHostKey"/> is the id of the key the person confirmed after a change.
/// <see cref="Address"/>: where a JulOS machine is, when its name is not found (decision 137); <see cref="ReadOnly"/>: what Files may do there (decision 139). (Login and Remember stand after AcceptHostKey so the positional callers keep their meaning.)</summary>
public sealed record ListInput(string? Place, string? Path, string? Password = null, string? AcceptHostKey = null, string? Login = null, bool Remember = false, int From = 0, string? Address = null, bool? ReadOnly = null);

public sealed record PlacesView(IReadOnlyList<FilePlace> Places, FilesConfig Config);

/// <summary>A folder the explorer opens; <see cref="Page"/>: for the page itself, not for its script; <see cref="Head"/>: its first entries only (decision 118).</summary>
public sealed record OpenInput(string? Place, string? Path, bool Page = false, bool Head = false, bool Long = false);

/// <summary>A folder as the page shows it: the place, the absolute path, the entries (folders first, natural order), whether the list was cut and how many names were hidden.</summary>
public sealed record FolderView(FilePlace Place, string Path, IReadOnlyList<RemoteEntry> Entries, bool Truncated, int Hidden, bool Shared, bool Writable, bool Searchable, FilesConfig Config, int? Next = null, bool Partial = false)
{
    /// <summary>The names of the people who made or changed something here (own places, decision 120).</summary>
    public IReadOnlyDictionary<Guid, string> People { get; init; } = new Dictionary<Guid, string>();
}

public sealed record SearchInput(string? Place, string? Path, string? Query, int From = 0);

public sealed record SearchView(FilePlace Place, string Path, string Query, IReadOnlyList<RemoteEntry> Results, bool Truncated, int? Next = null);

/// <summary>A file to read. <see cref="Ticket"/> is only for a root place (<see cref="RootTickets"/>).</summary>
public sealed record FileInput(string? Place, string? Path, string? Ticket = null);

/// <summary>One entry of a place as the entry page shows it, with the settings that decide what is offered for it.</summary>
public sealed record EntryView(FilePlace Place, RemoteEntry Entry, FilesConfig Config);

/// <summary><see cref="Version"/> stands for the content as read (null when the text was cut): what <c>save_text</c> asks back.</summary>
public sealed record TextView(FilePlace Place, string Path, string Text, bool Truncated, long Size, string? Version = null);

/// <summary>An open file for the door to send: the stream, how long it is, its name, and (for a preview) the type and the start that was read. The session goes back when this is disposed.</summary>
public sealed class OpenedFile(Stream stream, long length, string name, IAsyncDisposable lease, bool root, PreviewType? type = null, byte[]? head = null, Action? release = null, Func<string?, Task>? done = null) : IAsyncDisposable
{
    private int _done;

    /// <summary>The door says how the sending ended (null: all of it went out, else a code); the history line of a root read is written here, once.</summary>
    public async Task DoneAsync(string? failure)
    {
        if (Interlocked.Exchange(ref _done, 1) == 0 && done is not null) await done(failure);
    }

    public Stream Stream { get; } = stream;
    public long Length { get; } = length;
    public string Name { get; } = name;
    public bool Root { get; } = root;
    public PreviewType? Type { get; } = type;
    public byte[] Head { get; } = head ?? [];

    /// <summary>For a place that can give a part of a file without what stands before it (<see cref="IRangedRead"/>): the bytes from start to end and how many of them still stand before start; null for every other place.</summary>
    public Func<long, long, CancellationToken, Task<(Stream Stream, long Before)?>>? Part { get; init; }

    public async ValueTask DisposeAsync()
    {
        await Stream.DisposeAsync();
        await lease.DisposeAsync();
        release?.Invoke();
    }
}

/// <summary>An upload: the raw body streamed to <see cref="Dir"/>/<see cref="Name"/>. <see cref="Length"/> is the announced length when there is one.</summary>
/// <summary>An upload. <see cref="Final"/>: the person was told that the replaced file is gone for good, so it is replaced also where the bin cannot take it.</summary>
/// <summary><see cref="Still"/>: asked after the whole body has arrived, right before the file gets its name (a drive's lock and key); it throws to stop.</summary>
public sealed record UploadInput(string? Place, string? Dir, string? Name, bool Overwrite, Stream Body, long? Length, bool Final = false, Func<CancellationToken, Task>? Still = null);

public sealed record UploadedView(string Path, long Bytes, bool Replaced);

public sealed record MakeFolderInput(string? Place, string? Dir, string? Name);

public sealed record RenameInput(string? Place, string? Path, string? Name, bool Overwrite);

/// <summary><see cref="Permanent"/> deletes for good in an own place too (no bin): the client sends it after <c>trash_other_disk</c> and the person's yes; the step-up is the delete's.
public sealed record DeleteInput(string? Place, string[]? Paths, bool Recursive, bool Permanent = false);

public sealed record CopyInput(string? Place, string[]? Paths, string? TargetPlace, string? TargetDir, bool Move, bool Overwrite)
{
    /// <summary>A copy into the folder the entry is in gets a numbered name ("a (2).txt", a paste there) and is not refused as <c>same_place</c>.</summary>
    public bool Beside { get; init; }
}

/// <summary>The state of a job for the progress page. <see cref="Left"/>: what an approved delete or move did not touch, because it came or changed after the person said yes (decision 110).</summary>
public sealed record JobView(Guid Id, string Kind, string State, string? Error, int Done, int Total, long Bytes, long BytesTotal, int Skipped, int SkippedExisting, string? Current, int ResultFiles, int ResultDirectories, string Place, int Left = 0);

public sealed record RootReadInput(string? Place, string? Path, string? Action);

/// <summary>The new text of an existing file (the editor's save). <see cref="Size"/> is the size the editor read: a file that has changed since is <c>changed</c>, not overwritten.</summary>
public sealed record SaveTextInput(string? Place, string? Path, string? Text, long Size, bool Final = false);

/// <summary>A pinned folder; <see cref="PinInput"/> pins or unpins one.</summary>
public sealed record PinView(string Place, string Path);

public sealed record PinInput(string? Place, string? Path, bool Pinned);

/// <summary>A file the person opened lately (the start page); <see cref="NoteOpenedInput"/> records one.</summary>
public sealed record RecentView(string Place, string Path, DateTimeOffset At);

public sealed record NoteOpenedInput(string? Place, string? Path);

/// <summary>A place as a drive on the start page: the free and total bytes of its storage and one line, each only when known (<see cref="PlaceUsage"/>); <c>UsedBytes</c> is what the own place's folder itself uses (decision 65), null for a machine or a folder too big to walk.</summary>
public sealed record UsageView(string Place, long? FreeBytes, long? TotalBytes, string? Line, long? UsedBytes = null);

public sealed record AuditInput(int Limit = 50, int From = 0);

/// <summary><see cref="Reserve"/>: the two reserve numbers belong to this change (null: the default); without it they stay as they are (the AI's tool never touches them).</summary>
public sealed record FilesSettingsInput(int? MaxMb, int? PreviewMb, int? ReserveGb = null, int? ReservePercent = null, bool Reserve = false);

/// <summary>The three reads of a root place (a ticket is for exactly one of them).</summary>
public static class RootActions
{
    public const string Download = "download", Text = "text", Preview = "preview";

    public static bool Ok(string? action) => action is Download or Text or Preview;
}
