using Base.Ui;
using Base.Web.Notifications;
using Files.Explorer;

namespace Files.Dav;

/// <summary>
/// The names of the two folders of the drive: the texts the explorer shows its two places with (<see cref="FilePlaces.NameKey"/>). The name in every language is an address; so are the English ones the app writes down
/// (<see cref="PlaceAccess.MineName"/>, <see cref="PlaceAccess.SharedName"/>).
/// </summary>
public sealed class DavFolders(TextCatalog texts)
{
    public (string Mine, string Shared) In(string language)
    {
        var words = texts.For(language);
        return (PersonTexts.Plain(words, FilePlaces.NameKey(FilePlaces.MineId)!), PersonTexts.Plain(words, FilePlaces.NameKey(FilePlaces.SharedId)!));
    }

    /// <summary>The place a top folder's name means, or null.</summary>
    public string? PlaceOf(string name)
    {
        if (name == PlaceAccess.MineName) return FilePlaces.MineId;
        if (name == PlaceAccess.SharedName) return FilePlaces.SharedId;
        foreach (var language in Base.Ui.Texts.Languages)
        {
            var (mine, shared) = In(language);
            if (name == mine) return FilePlaces.MineId;
            if (name == shared) return FilePlaces.SharedId;
        }
        return null;
    }
}
