using System.Net;
using System.Net.Http.Headers;
using Base.Web;
using Files.Explorer;

namespace Files.Drive;

/// <summary>
/// One person's Google Drive as a place (decision 78): read only, the top is "My Drive" with the folder "Shared with me" first (<see cref="DriveShared"/>). A path is made of names (<see cref="DriveNames"/>) and is found by listing its parents (<see cref="DriveCache"/>); a file that is asked for is read now by
/// its id, so a change is seen. Every change is refused. The token is the person's own (<see cref="OutsideTokens"/>), asked once and again after a 401; a connection that ended is <see cref="PlaceProblem"/> <c>drive_connect</c>.
/// </summary>
public sealed class DriveSession(DriveApi api, DriveCache cache, DriveExports exports, OutsideTokens tokens, Guid person, Guid connection, string account) : IFileSession, IStableIds, IRangedRead
{
    /// <summary>The most entries of one folder that are listed; a path is found among these.</summary>
    public const int ResolveLimit = 10_000;

    private const string Top = "root";

    private static readonly DriveNode Shared = new(DriveShared.Name, new DriveItem(DriveShared.Id, DriveShared.Name, DriveApi.FolderType, -1, DateTimeOffset.UnixEpoch));

    private readonly Dictionary<string, DriveNode> _seen = new(StringComparer.Ordinal);
    private string? _token;

    public string HomeDirectory => "/";

    public string? IdOf(string path) => _seen.TryGetValue(path, out var node) ? node.Item.Id : null;

    public async Task<RemoteListing> ListAsync(string directory, int limit, CancellationToken ct)
    {
        var id = Top;
        if (directory != "/")
        {
            var (node, _) = await FindAsync(directory, ct);
            if (node is null) throw new RemoteFileException(RemoteFileError.NotFound, "No such folder.");
            if (!node.IsFolder) throw new RemoteFileException(RemoteFileError.NotADirectory, "This is not a folder.");
            id = node.Item.Id;
        }
        var (list, _) = await ChildrenAsync(id, Math.Max(limit, ResolveLimit), fresh: false, ct);
        IReadOnlyList<DriveNode> nodes = directory == "/" ? [Shared, .. list.Nodes] : list.Nodes;
        var entries = nodes.Take(limit).Select(n => Entry(n, RemotePath.Join(directory, n.Name))).ToList();
        return new RemoteListing(entries, !list.Complete || nodes.Count > limit, list.Hidden);
    }

    public async Task<RemoteEntry?> StatAsync(string path, bool follow, CancellationToken ct)
    {
        if (path == "/") return new RemoteEntry("/", "/", RemoteKind.Directory, 0, DateTimeOffset.UnixEpoch, "");
        var (node, parent) = await FindAsync(path, ct);
        if (node is null) return null;
        if (!node.IsFolder)
        {
            // read now by its id; gone, renamed or moved: the path is looked up again, from the top and fresh
            node = await NowAsync(node, parent, ct) ?? (await FindAsync(path, ct, fresh: true)).Node;
            if (node is null) return null;
            _seen[path] = node;
        }
        return Entry(node, path);
    }

    public async Task<Stream> OpenReadAsync(string path, CancellationToken ct)
    {
        if (!_seen.TryGetValue(path, out var node))
        {
            if (await StatAsync(path, follow: true, ct) is null) throw new RemoteFileException(RemoteFileError.NotFound, "No such file.");
            if (!_seen.TryGetValue(path, out node)) throw new RemoteFileException(RemoteFileError.Failed, "This is not a file.");
        }
        var id = node.Item.Id;
        if (node.Export)
        {
            if (!exports.Enter(person)) throw new FileRuleException("busy", "Two documents are being exported already.");
            try { return await CallAsync(token => api.ExportPdfAsync(token, id, ct), ct); }
            finally { exports.Leave(person); }
        }
        var (response, stream, length) = await CallAsync(token => api.DownloadAsync(token, id, ct), ct);
        if (length is { } announced && announced != node.Size)
        {
            response.Dispose();
            throw new FileRuleException("changed", "The file changed while it was opened.");
        }
        return new DriveDownload(response, stream, node.Size);
    }

    public async Task<(Stream Stream, long Before)?> OpenRangeAsync(string path, long start, long end, CancellationToken ct)
    {
        // an export is made whole and has no parts
        if (!_seen.TryGetValue(path, out var node) || node.Export || start < 0 || end < start || end >= node.Size) return null;
        var (response, stream, length) = await CallAsync(token => api.DownloadAsync(token, node.Item.Id, ct, new RangeHeaderValue(start, end)), ct);
        var partial = response.StatusCode == HttpStatusCode.PartialContent;
        var given = response.Content.Headers.ContentRange;
        if (partial ? given?.From != start || given.To != end || given.Length != node.Size || (length is { } n && n != end - start + 1) : length is { } whole && whole != node.Size)
        {
            response.Dispose();
            throw new FileRuleException("changed", "The file changed while it was opened.");
        }
        return partial ? (new DriveDownload(response, stream, end - start + 1), 0) : (new DriveDownload(response, stream, node.Size), start);
    }

    public Task<Stream> CreateAsync(string path, CancellationToken ct) => throw ReadOnly();

    public Task RenameAsync(string from, string to, bool overwrite, bool fromIsLink, CancellationToken ct) => throw ReadOnly();

    public Task DeleteFileAsync(string path, bool isLink, CancellationToken ct) => throw ReadOnly();

    public Task DeleteDirectoryAsync(string path, CancellationToken ct) => throw ReadOnly();

    public Task CreateDirectoryAsync(string path, CancellationToken ct) => throw ReadOnly();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static RemoteFileException ReadOnly() => new(RemoteFileError.Denied, "Google Drive is read only.");

    private static RemoteEntry Entry(DriveNode n, string path) =>
        new(n.Name, path, n.IsFolder ? RemoteKind.Directory : RemoteKind.File, n.IsFolder ? 0 : n.Size, n.Item.Modified, "");

    /// <summary>The entry of a path (not "/") and the id of its folder. A part that a kept list does not have is looked for once more in a fresh one (it may be new).</summary>
    private async Task<(DriveNode? Node, string Parent)> FindAsync(string path, CancellationToken ct, bool fresh = false)
    {
        var parent = Top;
        DriveNode? node = null;
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (node is not null)
            {
                if (!node.IsFolder) return (null, parent);
                parent = node.Item.Id;
            }
            else if (part == DriveShared.Name) { node = Shared; continue; }
            var (list, kept) = await ChildrenAsync(parent, ResolveLimit, fresh, ct);
            node = list.Nodes.FirstOrDefault(n => n.Name == part);
            if (node is null && kept) node = (await ChildrenAsync(parent, ResolveLimit, fresh: true, ct)).List.Nodes.FirstOrDefault(n => n.Name == part);
            if (node is null) return (null, parent);
        }
        return (node, parent);
    }

    /// <summary>The same file as it is now, or null when it is not under this name in this folder any more.</summary>
    private async Task<DriveNode?> NowAsync(DriveNode node, string parent, CancellationToken ct)
    {
        DriveItem now;
        try { now = await CallAsync(token => api.GetAsync(token, node.Item.Id, ct), ct); }
        catch (RemoteFileException e) when (e.Error == RemoteFileError.NotFound) { return null; }
        if (now.Trashed || now.Name != node.Item.Name || now.Type != node.Item.Type || (parent != Top && parent != DriveShared.Id && now.Parents?.Contains(parent) != true)) return null;
        if (!node.Export && now.Size < 0) return null;
        return node with { Item = now };
    }

    private async Task<(DriveFolderList List, bool Kept)> ChildrenAsync(string folder, int upTo, bool fresh, CancellationToken ct)
    {
        if (!fresh && cache.Find(person, account, folder) is { } kept && (kept.Complete || kept.Nodes.Count >= upTo)) return (kept, true);
        var items = new List<DriveItem>();
        string? cursor = null;
        do
        {
            var at = cursor;
            var (page, next) = await CallAsync(token => api.ListAsync(token, folder, at, ct), ct);
            items.AddRange(page);
            cursor = next;
        }
        while (cursor is not null && items.Count < upTo);
        var complete = cursor is null && items.Count <= upTo;
        if (items.Count > upTo) items.RemoveRange(upTo, items.Count - upTo);
        var (nodes, hidden) = DriveNames.Name(items, folder == Top ? DriveShared.Name : null);
        var list = new DriveFolderList(nodes, complete, hidden);
        cache.Keep(person, account, folder, list);
        return (list, false);
    }

    private async Task<T> CallAsync<T>(Func<string, Task<T>> call, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var token = _token ??= await TokenAsync(ct);
            try { return await call(token); }
            catch (DriveRejected)
            {
                _token = null;
                // the token may only be old: a fresh one once; a second refusal ends the connection and the person connects again
                if (await tokens.RejectedAsync(person, DriveGoogle.Provider, connection, token, ct) != OutsideRejection.Retry || attempt > 0) throw Ended();
            }
        }
    }

    private async Task<string> TokenAsync(CancellationToken ct)
    {
        try { return await tokens.AccessTokenAsync(person, DriveGoogle.Provider, connection, ct) ?? throw Ended(); }
        catch (OutsideException) { throw new RemoteFileException(RemoteFileError.Closed, "Google could not be asked."); }
    }

    internal static PlaceProblem Ended() => new("drive_connect", "Google Drive is not connected.");
}

/// <summary>The bytes of a download with their length: what Drive sends is exactly that many, never more (a longer answer is a failure, so nothing is cut off quietly; a shorter one is seen by whoever sends it on).</summary>
internal sealed class DriveDownload(HttpResponseMessage response, Stream inner, long length) : Stream
{
    private long _read;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => length;
    public override long Position { get => _read; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private int Counted(int n)
    {
        _read += n;
        return _read > length ? throw new IOException("Drive sent more than it said.") : n;
    }

    public override int Read(byte[] buffer, int offset, int count) => Counted(inner.Read(buffer, offset, count));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => Counted(await inner.ReadAsync(buffer, cancellationToken));

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    protected override void Dispose(bool disposing)
    {
        if (disposing) { inner.Dispose(); response.Dispose(); }
        base.Dispose(disposing);
    }
}
