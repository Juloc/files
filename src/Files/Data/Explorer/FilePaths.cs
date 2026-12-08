using Base.Web;

namespace Files.Explorer;

/// <summary>The three endpoints of the explorer that are no pages (the bodies of files do not go through a form), and their place on the base's ONE list of raw doors (SEC-03, decision 400 of the base). Each proves the session: a GET the cookie (<c>SameSite=Strict</c>, so a foreign page cannot send it), the upload also the own Origin and the header <c>X-Base: 1</c>.</summary>
public static class FilePaths
{
    public const string Download = "/api/files/download", Preview = "/api/files/preview", Upload = "/api/files/upload";

    public static readonly IReadOnlyList<RawDoor> RawDoors =
    [
        new("GET", Download, DoorProof.Session),
        new("GET", Preview, DoorProof.Session),
        new("POST", Upload, DoorProof.Session),
    ];
}
