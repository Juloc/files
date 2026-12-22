namespace Files.Explorer;

/// <summary>One release for the AI: a place and the folder in it ("/" is the whole place). <see cref="Account"/> only for Google Drive; <see cref="Folder"/> only for a folder of an own place: which folder on disk it was given for (decision 104).</summary>
public sealed record AiRelease(string Place, string Path, string? Account = null, string? Folder = null);

/// <summary>What the person presses: release this folder of this place for the AI, or end that release.</summary>
public sealed record AiReleaseInput(string? Place, string? Path, bool Released);
