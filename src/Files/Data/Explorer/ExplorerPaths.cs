using Base.Web;

namespace Files.Explorer;

/// <summary>The endpoints of the explorer that are no pages (the bodies of files do not go through a form, and the script wants JSON), and their place on the base's ONE list of raw doors (SEC-03, decision 400 of the base). Each proves the session: a GET the cookie (<c>SameSite=Strict</c>, so a foreign page cannot send it), the upload also the own Origin and the header <c>X-Base: 1</c>.</summary>
public static class ExplorerPaths
{
    public const string Download = "/api/files/download", Preview = "/api/files/preview", Upload = "/api/files/upload";

    /// <summary>The JSON doors of the explorer's script (decision 16): they ask the same services as the pages.</summary>
    public const string Places = "/api/files/places", List = "/api/files/list", Text = "/api/files/text", Job = "/api/files/job", Pins = "/api/files/pins", Start = "/api/files/start",
        MakeFolder = "/api/files/mkdir", Rename = "/api/files/rename", Delete = "/api/files/delete", Copy = "/api/files/copy", Taken = "/api/files/taken", Save = "/api/files/save", CancelJob = "/api/files/job-cancel", Pin = "/api/files/pin", Opened = "/api/files/opened", Search = "/api/files/search";

    /// <summary>What the person released for the AI (decision 93): the list, and releasing or ending a release (<c>POST</c>). For the browser only; the services refuse anything else.</summary>
    public const string Ai = "/api/files/ai";

    /// <summary>The thumbnail of a picture and the share links of a file (decisions 31, 32): JSON doors of the script over the same session. A link is taken back by <c>DELETE /api/files/links/{id}</c>.</summary>
    public const string Thumb = "/api/files/thumb", Links = "/api/files/links", LinkOne = "/api/files/links/{id}";

    /// <summary>A decoder of the PDF reader, by its name (decision 113): leads to the vendored file, whose address holds its own hash.</summary>
    public const string PdfDecoder = "/api/files/pdf/{name}";

    /// <summary>One choice of how the person looks at their files (view, order, panes; decision 116), kept with the account.</summary>
    public const string Look = "/api/files/look";

    /// <summary>Several files or a folder as one ZIP (decision 115): the post looks through them and answers a ticket, the get with it streams the ZIP, once.</summary>
    public const string Zip = "/api/files/zip";

    /// <summary>The recycle bin of the app's own places (decision 47): the list, bringing items back, removing them for good.</summary>
    public const string Trash = "/api/files/trash", TrashRestore = "/api/files/trash/restore", TrashDelete = "/api/files/trash/delete";

    /// <summary>The machines of a person (decision 69): add one without JulOS, remove one, and whether JulOS decides them (<c>GET</c> answers {julos}).</summary>
    public const string Machines = "/api/files/machines", MachineMode = "/api/files/machines/mode", MachineAccess = "/api/files/machines/access";

    /// <summary>One machine's used and free space for the start page, asked one place at a time (decision 69): <c>GET /api/files/usage?place=</c>.</summary>
    public const string Usage = "/api/files/usage";

    /// <summary>The family NAS (decision 71): the state the wake page asks while its question is open, and the renewal of the lease while a NAS folder is open (<c>POST</c>, every five minutes). Neither wakes anything.</summary>
    public const string NasStatus = "/api/files/nas/status", NasRenew = "/api/files/nas/renew";

    /// <summary>The public page of a link (a page, no account) and the door of its bytes: a stranger opens them with the token alone (FILE-04). The page is no raw door; the bytes are.</summary>
    public const string SharePage = "/s/{token}", ShareFile = "/s/{token}/file";

    /// <summary>The one raw door that needs no session: the bytes of a share link, proven by the token (<see cref="DoorProof.Link"/>).</summary>
    public static readonly IReadOnlyList<RawDoor> PublicDoors = [new("GET", ShareFile, DoorProof.Link)];

    public static readonly IReadOnlyList<RawDoor> RawDoors =
    [
        new("GET", Download, DoorProof.Session),
        new("GET", Preview, DoorProof.Session),
        new("GET", PdfDecoder, DoorProof.Session),
        new("POST", Look, DoorProof.Session),
        new("GET", Zip, DoorProof.Session),
        new("POST", Zip, DoorProof.Session),
        new("POST", Upload, DoorProof.Session),
        new("GET", Places, DoorProof.Session),
        new("GET", Search, DoorProof.Session),
        new("GET", List, DoorProof.Session),
        new("POST", List, DoorProof.Session),
        new("GET", Text, DoorProof.Session),
        new("GET", Job, DoorProof.Session),
        new("GET", Pins, DoorProof.Session),
        new("GET", Start, DoorProof.Session),
        new("POST", MakeFolder, DoorProof.Session),
        new("POST", Rename, DoorProof.Session),
        new("POST", Delete, DoorProof.Session),
        new("POST", Copy, DoorProof.Session),
        new("POST", Taken, DoorProof.Session),
        new("POST", Save, DoorProof.Session),
        new("POST", CancelJob, DoorProof.Session),
        new("POST", Pin, DoorProof.Session),
        new("POST", Opened, DoorProof.Session),
        new("GET", Ai, DoorProof.Session),
        new("POST", Ai, DoorProof.Session),
        new("GET", Thumb, DoorProof.Session),
        new("GET", Links, DoorProof.Session),
        new("DELETE", LinkOne, DoorProof.Session),
        new("GET", Trash, DoorProof.Session),
        new("POST", TrashRestore, DoorProof.Session),
        new("POST", TrashDelete, DoorProof.Session),
        new("POST", Machines, DoorProof.Session),
        new("GET", MachineMode, DoorProof.Session),
        new("POST", MachineAccess, DoorProof.Session),
        new("GET", Usage, DoorProof.Session),
        new("GET", NasStatus, DoorProof.Session),
        new("POST", NasRenew, DoorProof.Session),
    ];
}
