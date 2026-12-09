using Base.Web;

namespace Files.Explorer;

/// <summary>The endpoints of the explorer that are no pages (the bodies of files do not go through a form, and the script wants JSON), and their place on the base's ONE list of raw doors (SEC-03, decision 400 of the base). Each proves the session: a GET the cookie (<c>SameSite=Strict</c>, so a foreign page cannot send it), the upload also the own Origin and the header <c>X-Base: 1</c>.</summary>
public static class ExplorerPaths
{
    public const string Download = "/api/files/download", Preview = "/api/files/preview", Upload = "/api/files/upload";

    /// <summary>The JSON doors of the explorer's script (decision 16): they ask the same services as the pages.</summary>
    public const string Places = "/api/files/places", List = "/api/files/list", Text = "/api/files/text", Job = "/api/files/job", Pins = "/api/files/pins", Start = "/api/files/start",
        MakeFolder = "/api/files/mkdir", Rename = "/api/files/rename", Delete = "/api/files/delete", Copy = "/api/files/copy", Save = "/api/files/save", CancelJob = "/api/files/job-cancel", Pin = "/api/files/pin", Opened = "/api/files/opened";

    public static readonly IReadOnlyList<RawDoor> RawDoors =
    [
        new("GET", Download, DoorProof.Session),
        new("GET", Preview, DoorProof.Session),
        new("POST", Upload, DoorProof.Session),
        new("GET", Places, DoorProof.Session),
        new("GET", List, DoorProof.Session),
        new("GET", Text, DoorProof.Session),
        new("GET", Job, DoorProof.Session),
        new("GET", Pins, DoorProof.Session),
        new("GET", Start, DoorProof.Session),
        new("POST", MakeFolder, DoorProof.Session),
        new("POST", Rename, DoorProof.Session),
        new("POST", Delete, DoorProof.Session),
        new("POST", Copy, DoorProof.Session),
        new("POST", Save, DoorProof.Session),
        new("POST", CancelJob, DoorProof.Session),
        new("POST", Pin, DoorProof.Session),
        new("POST", Opened, DoorProof.Session),
    ];
}
