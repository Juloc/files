using Base.Ui;

namespace Files.Explorer;

/// <summary>
/// The addresses of the explorer's pages. A place and a path are always in the query (a path is data, never part of a route), written percent-encoded here and read again by <see cref="PageContext.Query"/>; the page that receives them checks them
/// again in the services (<see cref="RemotePath"/>), so nothing here is trusted. One place to write them keeps every link of every page the same.
/// </summary>
internal static class FileLinks
{
    public const string Root = "/files";

    private static string E(string? s) => Uri.EscapeDataString(s ?? "");

    public static string Folder(string? place, string? path = null, int from = 0) =>
        Root + "?place=" + E(place) + (string.IsNullOrEmpty(path) ? "" : "&path=" + E(path)) + (from > 0 ? "&from=" + from : "");

    public static string Search(string place, string dir, string query) => Root + "?place=" + E(place) + "&path=" + E(dir) + "&q=" + E(query);

    public static string Entry(string place, string path, string? ticket = null) => Root + "/entry?place=" + E(place) + "&path=" + E(path) + (ticket is null ? "" : "&ticket=" + E(ticket));

    /// <summary>A page of the explorer that works on a place and a path (<c>/files/rename</c>, <c>/files/text</c>, ...); <paramref name="key"/> names the second value (<c>path</c> or <c>dir</c>).</summary>
    public static string At(string page, string place, string path, string key = "path", string? ticket = null) =>
        Root + "/" + page + "?place=" + E(place) + "&" + key + "=" + E(path) + (ticket is null ? "" : "&ticket=" + E(ticket));

    public static string Job(Guid id, string place, string dir) => Root + "/job/" + id.ToString("D") + "?place=" + E(place) + "&path=" + E(dir);

    /// <summary>The door that sends the bytes of a file (an attachment, never shown).</summary>
    public static string Download(string place, string path, string? ticket = null) => ExplorerPaths.Download + "?place=" + E(place) + "&path=" + E(path) + (ticket is null ? "" : "&ticket=" + E(ticket));

    public static string Preview(string place, string path, string? ticket = null) => ExplorerPaths.Preview + "?place=" + E(place) + "&path=" + E(path) + (ticket is null ? "" : "&ticket=" + E(ticket));

    /// <summary>The folder above a path (the root stays the root).</summary>
    public static string Up(string path) => RemotePath.Parent(path);
}
