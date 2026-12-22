using Base.Ui;
using Files.Explorer;

namespace Files.Drive;

/// <summary>
/// The folder "Shared with me" at the root of Google Drive (decision 82): what other people share with this person at Google. It is no folder of Drive, so it has a fixed name in a path, which no real entry can have because
/// <see cref="DriveNames"/> marks a real root entry of exactly that name with its id. Every page writes it in the person's language through this class (the explorer's script: <c>FilesPage.js</c> and <c>ViewPage.js</c>).
/// </summary>
public static class DriveShared
{
    public const string Name = "~shared-with-me";
    public const string Path = "/" + Name;
    public const string TextKey = "files.drive.shared_with_me";

    /// <summary>What stands for the folder where an id of Drive stands; no id of Drive has this shape (<see cref="DriveApi.IdOk"/>).</summary>
    internal const string Id = "~shared";

    /// <summary>The text of the folder's name when the path is that folder, else null.</summary>
    public static string? NameKey(string place, string path) => place == FilePlaces.DriveId && path == Path ? TextKey : null;

    /// <summary>The name of an entry.</summary>
    public static void WriteName(ref Html h, string place, string path, string name)
    {
        if (NameKey(place, path) is { } key) h.T(key); else h.Text(name);
    }

    /// <summary>A whole path of the place.</summary>
    public static void WritePath(ref Html h, bool drive, string path)
    {
        if (!drive || (path != Path && !path.StartsWith(Path + "/", StringComparison.Ordinal))) { h.Text(path); return; }
        h.Text("/");
        h.T(TextKey);
        h.Text(path[Path.Length..]);
    }
}
