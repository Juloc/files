using System.Net.Sockets;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace Files.Explorer;

/// <summary>
/// A connected SFTP client that the pool keeps (<see cref="IPooledSession"/>). It is NOT free of secrets: the password (as the answer of the keyboard-interactive method and as the bytes of the password method) and the private key (<paramref name="key"/>) live
/// in the objects of the SSH.NET client for as long as the connection lives, because the library needs them to log on again on its own; that is at most 60 seconds after the last use, but a connection that is used again and again lives longer. The bytes that Files
/// made itself are zeroed after the logon (one copy only); the key file is disposed with the link. <see cref="Broken"/>: a call failed because the connection died, so it is closed instead of going back.
/// </summary>
internal sealed class SftpLink(SftpClient client, string home, IDisposable? key = null) : IPooledSession
{
    public SftpClient Client { get; } = client;

    /// <summary>The home folder of the login (absolute), as the server reports it.</summary>
    public string Home { get; } = home;

    public volatile bool Broken;

    public bool IsAlive => !Broken && Client.IsConnected;

    public ValueTask DisposeAsync()
    {
        try { if (Client.IsConnected) Client.Disconnect(); } catch { /* closing a dead connection */ }
        try { Client.Dispose(); } catch { /* same */ }
        try { key?.Dispose(); } catch { /* same */ }
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// The file operations of one place over SFTP (<see cref="IFileSession"/>), made by <see cref="SftpHostFiles"/>; disposing it gives the connection back to the pool (after the streams it opened are closed). The rules of decision 6 hold here again: every path is
/// normalised (<see cref="RemotePath.Normalize"/>, no "..", no control characters) before it goes to the server, a name that the SERVER reports in a list is used only when <see cref="RemotePath.SafeSegment"/> allows it (a hijacked host cannot walk out of a
/// folder), links are listed as links and never followed (SSH.NET resolves links in its own calls; for a link the entry of the list is used instead, which names the link itself). A failure is a <see cref="RemoteFileException"/> without the words of the server.
/// </summary>
public sealed class SftpFileSession : IFileSession
{
    private readonly SftpLink _link;
    private readonly SessionPool _pool;
    private int _streams, _released;
    private volatile bool _disposed;

    internal SftpFileSession(SftpLink link, SessionPool pool) { _link = link; _pool = pool; }

    public string HomeDirectory => _link.Home;

    private SftpClient Client => _disposed ? throw new RemoteFileException(RemoteFileError.Closed, "The session is closed.") : _link.Client;

    private string P(string? path) =>
        RemotePath.Normalize(path, _link.Home) ?? throw new RemoteFileException(RemoteFileError.Failed, "This path is not allowed.");

    // ---- errors: a code and a plain message, never the words of the server (they can hold paths of the machine)

    private Exception Map(Exception e)
    {
        switch (e)
        {
            case RemoteFileException or OperationCanceledException: return e;
            case SftpPathNotFoundException: return new RemoteFileException(RemoteFileError.NotFound, "Path not found.", e);
            case SftpPermissionDeniedException: return new RemoteFileException(RemoteFileError.Denied, "Permission denied.", e);
            case SshConnectionException or SshOperationTimeoutException or SocketException or ObjectDisposedException or IOException or TimeoutException:
                _link.Broken = true;
                return new RemoteFileException(RemoteFileError.Closed, "The connection to the place was lost.", e);
            default: return new RemoteFileException(RemoteFileError.Failed, "The place could not do this.", e);
        }
    }

    private async Task<T> Guard<T>(Func<SftpClient, Task<T>> action)
    {
        var client = Client;
        try { return await action(client); }
        catch (Exception e) when (e is not (RemoteFileException or OperationCanceledException)) { throw Map(e); }
    }

    private Task Guard(Func<SftpClient, Task> action) => Guard(async c => { await action(c); return 0; });

    // ---- entries

    private static string Mode(SftpFileAttributes a) => string.Create(9, a, static (s, x) =>
    {
        s[0] = x.OwnerCanRead ? 'r' : '-'; s[1] = x.OwnerCanWrite ? 'w' : '-'; s[2] = x.OwnerCanExecute ? 'x' : '-';
        s[3] = x.GroupCanRead ? 'r' : '-'; s[4] = x.GroupCanWrite ? 'w' : '-'; s[5] = x.GroupCanExecute ? 'x' : '-';
        s[6] = x.OthersCanRead ? 'r' : '-'; s[7] = x.OthersCanWrite ? 'w' : '-'; s[8] = x.OthersCanExecute ? 'x' : '-';
    });

    private static RemoteKind KindOf(SftpFileAttributes a) =>
        a.IsSymbolicLink ? RemoteKind.Link : a.IsDirectory ? RemoteKind.Directory : a.IsRegularFile ? RemoteKind.File : RemoteKind.Other;

    private static DateTimeOffset Utc(DateTime t) => new(DateTime.SpecifyKind(t, DateTimeKind.Utc));

    private static RemoteEntry Entry(string name, string path, SftpFileAttributes a, RemoteKind? resolved) =>
        new(name, path, KindOf(a), a.Size, Utc(a.LastWriteTimeUtc), Mode(a), resolved);

    /// <summary>Where a link points: what the server says when the link is followed (SSH.NET follows in its own calls); null for a broken link.</summary>
    private async Task<RemoteKind?> ResolveAsync(SftpClient c, string path, CancellationToken ct)
    {
        try { return KindOf(await c.GetAttributesAsync(path, ct)); }
        catch (SftpPathNotFoundException) { return null; }
        catch (SftpPermissionDeniedException) { return null; }
    }

    public Task<RemoteListing> ListAsync(string directory, int limit, CancellationToken ct)
    {
        var dir = P(directory);
        return Guard(async c =>
        {
            var entries = new List<RemoteEntry>();
            int hidden = 0;
            var budget = new ListReadBudget(limit);
            bool truncated = false;
            try
            {
                await foreach (var f in c.ListDirectoryAsync(dir, ct))
                {
                    if (!budget.Take()) { truncated = true; break; }
                    if (f.Name is "." or "..") continue;
                    if (!RemotePath.SafeSegment(f.Name)) { hidden++; continue; }
                    if (entries.Count >= limit) { truncated = true; break; }
                    var path = RemotePath.Join(dir, f.Name);
                    entries.Add(Entry(f.Name, path, f.Attributes, f.IsSymbolicLink ? await ResolveAsync(c, path, ct) : null));
                }
            }
            catch (SftpException e) when (e is not SftpPermissionDeniedException)
            {
                // the server says "no such file" or only "failure" for a name that is no folder
                if (await IsFileAsync(c, dir, ct)) throw new RemoteFileException(RemoteFileError.NotADirectory, "This is not a folder.", e);
                throw;
            }
            return new RemoteListing(entries, truncated, hidden);
        });
    }

    private async Task<bool> IsFileAsync(SftpClient c, string path, CancellationToken ct)
    {
        try { return KindOf(await c.GetAttributesAsync(path, ct)) != RemoteKind.Directory; }
        catch (SshException) { return false; }
    }

    public Task<RemoteEntry?> StatAsync(string path, bool follow, CancellationToken ct)
    {
        path = P(path);
        return Guard(async c => follow ? await StatFollowAsync(c, path, ct) : await LstatAsync(c, path, ct));
    }

    private static async Task<RemoteEntry?> StatFollowAsync(SftpClient c, string path, CancellationToken ct)
    {
        try { return Entry(RemotePath.NameOf(path), path, await c.GetAttributesAsync(path, ct), null); }
        catch (SftpPathNotFoundException) { return null; }
    }

    /// <summary>
    /// "lstat": a link is a link. SSH.NET's own look-up follows links, so its answer is used only when the server's real path of the entry is the entry itself (no link on the way); anything else (a link, a broken link, a link above) is looked up in the list of its folder,
    /// which names every entry as it is.
    /// </summary>
    private async Task<RemoteEntry?> LstatAsync(SftpClient c, string path, CancellationToken ct)
    {
        try
        {
            var f = await c.GetAsync(path, ct);
            if (f.FullName == path) return Entry(RemotePath.NameOf(path), path, f.Attributes, null);
        }
        catch (SftpPathNotFoundException) { }
        var listed = await FindListedAsync(c, path, ct);
        if (listed is null) return null;
        return Entry(listed.Name, path, listed.Attributes, listed.IsSymbolicLink ? await ResolveAsync(c, path, ct) : null);
    }

    /// <summary>The entry as the list of its folder shows it (a link stays a link, and acts on itself); null when the folder or the entry is not there.</summary>
    private static async Task<ISftpFile?> FindListedAsync(SftpClient c, string path, CancellationToken ct)
    {
        if (path == "/") return null;
        var name = RemotePath.NameOf(path);
        var budget = new ListReadBudget(FileLimits.Default.MaxItems);      // the same bound as a listing: an entry beyond it is "not there"
        try
        {
            await foreach (var f in c.ListDirectoryAsync(RemotePath.Parent(path), ct))
            {
                if (!budget.Take()) return null;
                if (f.Name == name) return f;
            }
        }
        catch (SftpPathNotFoundException) { }
        catch (SftpException) { /* the parent is no folder */ }
        return null;
    }

    // ---- reading and writing

    public Task<Stream> OpenReadAsync(string path, CancellationToken ct)
    {
        path = P(path);
        return Guard(async c =>
        {
            // only a regular file is opened: opening a pipe or a device of the machine would hang the server's side
            RemoteKind kind;
            try { kind = KindOf(await c.GetAttributesAsync(path, ct)); }
            catch (SftpPathNotFoundException) { throw new RemoteFileException(RemoteFileError.NotFound, "Path not found."); }
            if (kind != RemoteKind.File) throw new RemoteFileException(RemoteFileError.Failed, "This is not a file.");
            return Track(await c.OpenAsync(path, FileMode.Open, FileAccess.Read, ct));
        });
    }

    public Task<Stream> CreateAsync(string path, CancellationToken ct)
    {
        path = P(path);
        return Guard(async c =>
        {
            try { return Track(await c.OpenAsync(path, FileMode.CreateNew, FileAccess.Write, ct)); }
            catch (SftpException e) when (e is not (SftpPathNotFoundException or SftpPermissionDeniedException))
            {
                await ThrowIfThereAsync(c, path, e, ct);
                throw;
            }
        });
    }

    public Task RenameAsync(string from, string to, bool overwrite, bool fromIsLink, CancellationToken ct)
    {
        from = P(from); to = P(to);
        return Guard(async c =>
        {
            try
            {
                if (fromIsLink)
                {
                    // the client's rename would follow the link and move its target: the entry of the list moves itself
                    var link = await FindListedAsync(c, from, ct) ?? throw new RemoteFileException(RemoteFileError.NotFound, "Path not found.");
                    if (overwrite && await LstatAsync(c, to, ct) is { Kind: not RemoteKind.Directory } there) await DeleteFileCoreAsync(c, to, there.Kind == RemoteKind.Link, ct);      // a link goes as a link, never its target
                    link.MoveTo(to);
                }
                else if (overwrite) await Task.Run(() => c.RenameFile(from, to, true), ct);
                else await c.RenameFileAsync(from, to, ct);
            }
            catch (SftpException e) when (e is not (SftpPathNotFoundException or SftpPermissionDeniedException))
            {
                if (!overwrite) await ThrowIfThereAsync(c, to, e, ct);
                throw;
            }
        });
    }

    public Task DeleteFileAsync(string path, bool isLink, CancellationToken ct)
    {
        path = P(path);
        return Guard(c => DeleteFileCoreAsync(c, path, isLink, ct));
    }

    private static async Task DeleteFileCoreAsync(SftpClient c, string path, bool isLink, CancellationToken ct)
    {
        if (isLink)
        {
            // the client's delete would follow the link and remove its target: the entry of the list removes itself
            var link = await FindListedAsync(c, path, ct) ?? throw new RemoteFileException(RemoteFileError.NotFound, "Path not found.");
            link.Delete();
        }
        else await c.DeleteFileAsync(path, ct);
    }

    public Task DeleteDirectoryAsync(string path, CancellationToken ct)
    {
        path = P(path);
        return Guard(async c =>
        {
            try { await c.DeleteDirectoryAsync(path, ct); }
            catch (SftpException e) when (e is not (SftpPathNotFoundException or SftpPermissionDeniedException))
            {
                if (await HasEntriesAsync(c, path, ct)) throw new RemoteFileException(RemoteFileError.NotEmpty, "The folder is not empty.", e);
                throw;
            }
        });
    }

    private static async Task<bool> HasEntriesAsync(SftpClient c, string path, CancellationToken ct)
    {
        try
        {
            await foreach (var f in c.ListDirectoryAsync(path, ct))
                if (f.Name is not ("." or "..")) return true;
        }
        catch (SshException) { }
        return false;
    }

    public Task CreateDirectoryAsync(string path, CancellationToken ct)
    {
        path = P(path);
        return Guard(async c =>
        {
            try { await c.CreateDirectoryAsync(path, ct); }
            catch (SftpException e) when (e is not (SftpPathNotFoundException or SftpPermissionDeniedException))
            {
                await ThrowIfThereAsync(c, path, e, ct);
                throw;
            }
        });
    }

    /// <summary>The server says only "failure" when a name is taken; so after a failure the name is looked at: there is something (a link too) means Exists.</summary>
    private async Task ThrowIfThereAsync(SftpClient c, string path, Exception cause, CancellationToken ct)
    {
        if (await LstatAsync(c, path, ct) is not null) throw new RemoteFileException(RemoteFileError.Exists, "This name is taken.", cause);
    }

    // ---- statvfs (used space of the place, decision 65): only where the server offers it

    internal async Task<PlaceUsage?> UsageAsync(CancellationToken ct)
    {
        try
        {
            var s = await Client.GetStatusAsync(_link.Home, ct);
            var block = (long)s.FileSystemBlockSize;
            if (block <= 0 || s.TotalBlocks == 0) return null;
            return new PlaceUsage(checked((long)s.AvailableBlocks * block), checked((long)s.TotalBlocks * block), null);
        }
        catch (Exception e) when (e is not OperationCanceledException) { return null; }
    }

    // ---- the pool: the connection goes back when the session AND its streams are closed

    private Stream Track(Stream inner)
    {
        Interlocked.Increment(ref _streams);
        return new LeaseStream(inner, () => { Interlocked.Decrement(ref _streams); Release(); }, Map);
    }

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        Release();
        return ValueTask.CompletedTask;
    }

    private void Release()
    {
        if (!_disposed || Volatile.Read(ref _streams) > 0 || Interlocked.Exchange(ref _released, 1) != 0) return;
        if (_link.Broken) _pool.Discard(_link); else _pool.Return(_link);
    }
}

/// <summary>
/// What one listing may read from the server, shown or not: the limit plus <see cref="Slack"/> for entries that are never shown (hidden names, "." and ".."). A hostile server that answers without end is cut off, and the number of hidden entries cannot overflow.
/// </summary>
public sealed class ListReadBudget(int limit)
{
    public const int Slack = 10_000;

    /// <summary>The most entries that are read.</summary>
    public int Cap { get; } = (int)Math.Min((long)Math.Max(limit, 0) + Slack, int.MaxValue);

    private int _read;

    /// <summary>Counts one entry read (whatever it is); false when it is beyond the cap and the listing stops.</summary>
    public bool Take() => _read < Cap && ++_read > 0;
}

/// <summary>A stream of a session: closing it tells the session (so the connection can go back to the pool), and a failure of the connection is a <see cref="RemoteFileException"/>.</summary>
internal sealed class LeaseStream(Stream inner, Action closed, Func<Exception, Exception> map) : Stream
{
    private int _closed;

    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => inner.CanWrite;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => inner.Position = value; }

    private T Run<T>(Func<T> f)
    {
        try { return f(); }
        catch (Exception e) when (e is not (RemoteFileException or OperationCanceledException)) { throw map(e); }
    }

    private async ValueTask<T> RunAsync<T>(Func<ValueTask<T>> f)
    {
        try { return await f(); }
        catch (Exception e) when (e is not (RemoteFileException or OperationCanceledException)) { throw map(e); }
    }

    public override void Flush() => Run(() => { inner.Flush(); return 0; });
    public override Task FlushAsync(CancellationToken ct) => RunAsync(async () => { await inner.FlushAsync(ct); return 0; }).AsTask();
    public override int Read(byte[] buffer, int offset, int count) => Run(() => inner.Read(buffer, offset, count));
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => RunAsync(() => inner.ReadAsync(buffer, ct));
    public override long Seek(long offset, SeekOrigin origin) => Run(() => inner.Seek(offset, origin));
    public override void SetLength(long value) => Run(() => { inner.SetLength(value); return 0; });
    public override void Write(byte[] buffer, int offset, int count) => Run(() => { inner.Write(buffer, offset, count); return 0; });
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => new(RunAsync(async () => { await inner.WriteAsync(buffer, ct); return 0; }).AsTask());

    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _closed, 1) == 0)
        {
            try { Run(() => { inner.Dispose(); return 0; }); }
            finally { closed(); }
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
        {
            try { await RunAsync(async () => { await inner.DisposeAsync(); return 0; }); }
            finally { closed(); }
        }
        GC.SuppressFinalize(this);
    }
}
