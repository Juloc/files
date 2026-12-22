namespace Files.Explorer;

/// <summary>One release for the AI: a place and the folder in it ("/" is the whole place). <see cref="Account"/> only for Google Drive; <see cref="Folder"/> only for a folder of an own place: which folder on disk it was given for (decision 104). <see cref="NoAsk"/> only for a machine or the NAS: the AI changes things there without asking first (decision 105).</summary>
public sealed record AiRelease(string Place, string Path, string? Account = null, string? Folder = null, bool NoAsk = false);

/// <summary>What the person presses: release this folder of this place for the AI, or end that release.</summary>
public sealed record AiReleaseInput(string? Place, string? Path, bool Released);

/// <summary>What the person presses on their list: "without asking" on or off for one release of a machine or the NAS.</summary>
public sealed record AiNoAskInput(string? Place, string? Path, bool NoAsk);
