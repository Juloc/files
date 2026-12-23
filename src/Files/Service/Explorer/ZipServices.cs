using System.IO.Compression;
using System.Text;
using Base.Core;
using Base.Service;
using Files.Trash;

namespace Files.Explorer;

public sealed record ZipInput(string? Place, string[]? Paths);

/// <summary>A ZIP that is ready to be fetched once with <see cref="Ticket"/>: its name, how many files it holds, how many bytes they are together, and how many links and special files are not in it.</summary>
public sealed record ZipReady(Guid Ticket, string Name, int Files, long Bytes, int LeftOut);

/// <summary>One line of a ZIP: the path at the place, the name inside the ZIP (a folder ends in "/").</summary>
public sealed record ZipLine(string Path, string Name, bool IsDir, DateTimeOffset Modified);

/// <summary>What a person asked to have as a ZIP, kept in memory for a minute and handed out once (decision 115): the paths never stand in an address, and the size is known before the first byte.</summary>
public sealed class ZipOrders(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);
    private const int MaxPerUser = 5;

    public sealed record Order(Guid User, string Place, string Name, IReadOnlyList<ZipLine> Lines, DateTimeOffset Expires);

    private readonly Dictionary<Guid, Order> _orders = [];
    private readonly Lock _gate = new();

    public Guid? Keep(Guid user, string place, string name, IReadOnlyList<ZipLine> lines)
    {
        var now = time.GetUtcNow();
        lock (_gate)
        {
            foreach (var id in _orders.Where(o => o.Value.Expires <= now).Select(o => o.Key).ToList()) _orders.Remove(id);
            if (_orders.Values.Count(o => o.User == user) >= MaxPerUser) return null;
            var ticket = Guid.NewGuid();
            _orders[ticket] = new Order(user, place, name, lines, now + Lifetime);
            return ticket;
        }
    }

    /// <summary>The order of exactly this person, once.</summary>
    public Order? Take(Guid user, Guid ticket)
    {
        lock (_gate)
        {
            if (!_orders.TryGetValue(ticket, out var order) || order.User != user) return null;
            _orders.Remove(ticket);
            return order.Expires > time.GetUtcNow() ? order : null;
        }
    }
}

/// <summary>
/// Looks through what was chosen before a ZIP is made of it (decision 115): files and folders with all below, in the limits of every operation (depth, entries, <c>files.max_mb</c> together). Links and special files are left out, as a copy does. A root place has no
/// ZIP: its bytes need a ticket per file.
/// </summary>
[NoTool("the explorer is the person's own window on machines, not a tool (decision 9)")]
public sealed class PrepareZip(PlaceAccess access, ZipOrders orders, Zones zones) : Service<ZipInput, ZipReady>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<ZipReady>> Run(Call<ZipInput> c)
    {
        if (!access.Within(c.UserId, "transfer", 60)) return FileErrors.Of("rate_limited");
        if (c.In.Paths is not { Length: > 0 and <= FileLimits.MaxNames } asked) return FileErrors.Of("invalid_path");
        try
        {
            var opened = await access.OpenAsync(c.UserId, c.In.Place, null, null, c.Ct);
            await using var session = opened.Session;
            if (opened.Place.Root) return FileErrors.Of("root_ticket");
            var limits = FileLimits.Default with { MaxBytes = (await access.Settings.ReadAsync(c.Ct)).MaxBytes };
            var lines = new List<ZipLine>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long bytes = 0;
            var leftOut = 0;
            var zone = zones.For(c.Caller);          // a ZIP holds the time of the clock on the wall and no zone: the person's
            foreach (var one in asked.Distinct())
            {
                if (RemotePath.Normalize(one, null) is not { } path || path == "/") return FileErrors.Of("invalid_path");
                if (await session.StatAsync(path, follow: false, c.Ct) is not { } entry) return FileErrors.Of("not_found");
                var name = Safe(entry.Name);
                for (var n = 2; !names.Add(name); n++) name = TrashBin.Numbered(Safe(entry.Name), n, entry.IsDirectory);      // hits of a search may carry one name twice
                await Add(entry, name, 0);
            }
            if (lines.Count == 0) return FileErrors.Of("not_a_file");
            var title = asked.Length == 1 ? lines[0].Name.Split('/')[0] : RemotePath.NameOf(RemotePath.Parent(RemotePath.Normalize(asked[0], null)!)) is { Length: > 0 } folder ? Safe(folder) : "Dateien";
            return orders.Keep(c.UserId, opened.Place.Id, title + ".zip", lines) is { } ticket ? new ZipReady(ticket, title + ".zip", lines.Count(l => !l.IsDir), bytes, leftOut) : FileErrors.Of("busy");

            async Task Add(RemoteEntry entry, string name, int depth)
            {
                if (entry.Kind is not (RemoteKind.File or RemoteKind.Directory)) { leftOut++; return; }
                if (depth > limits.MaxDepth) throw new FileRuleException("too_deep", "The folder is too deep.");
                if (lines.Count >= limits.MaxItems) throw new FileRuleException("too_many_items", "Too many entries.");
                lines.Add(new ZipLine(entry.Path, entry.IsDirectory ? name + "/" : name, entry.IsDirectory, TimeZoneInfo.ConvertTime(entry.Modified, zone)));
                if (!entry.IsDirectory)
                {
                    if ((bytes += Math.Max(0, entry.Size)) > limits.MaxBytes) throw new FileRuleException("too_large", "The files are too large together.");
                    return;
                }
                var list = await session.ListForOperationAsync(entry.Path, limits.MaxItems, c.Ct);
                if (list.Truncated) throw new FileRuleException("too_many_items", "Too many entries.");
                foreach (var child in list.Entries.OrderBy(e => e.Name, StringComparer.Ordinal)) await Add(child, name + "/" + Safe(child.Name), depth + 1);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
    }

    /// <summary>A name as one part of a path inside a ZIP: a backslash is a letter on Linux and a separator in a ZIP opened on Windows.</summary>
    private static string Safe(string name) => name.Replace('\\', '_');
}

/// <summary>The ZIP of an order, written straight to the browser file by file: nothing is stored on the server and no file is held in memory. At most 3 transfers at once per person, as a download.</summary>
[NoTool("the explorer is the person's own window on machines, not a tool (decision 9)")]
public sealed class OpenZip(PlaceAccess access, ZipOrders orders) : Service<Guid, OpenedZip>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<OpenedZip>> Run(Call<Guid> c)
    {
        if (!access.Enter(c.UserId, "transfer", PlaceAccess.MaxStreams)) return FileErrors.Of("busy");
        var handed = false;
        try
        {
            if (orders.Take(c.UserId, c.In) is not { } order) return FileErrors.Of("not_found");
            var limit = (await access.Settings.ReadAsync(c.Ct)).MaxBytes;
            var opened = await access.OpenAsync(c.UserId, order.Place, null, null, c.Ct);
            handed = true;
            return new OpenedZip(opened.Session, order, limit, () => access.Leave(c.UserId, "transfer"), code => access.AuditAsync(c.UserId, opened.Place, "download", order.Name, "failed", code));
        }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        finally { if (!handed) access.Leave(c.UserId, "transfer"); }
    }
}

public sealed class OpenedZip(IFileSession session, ZipOrders.Order order, long maxBytes, Action release, Func<string, Task> failed) : IAsyncDisposable
{
    /// <summary>Types that are packed already: they are stored as they are, which saves the time and gains nothing less.</summary>
    private static readonly HashSet<string> Packed = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp", ".heic", ".gif", ".mp4", ".mkv", ".mov", ".webm", ".mp3", ".m4a", ".ogg", ".zip", ".7z", ".rar", ".gz", ".xz", ".docx", ".xlsx", ".pptx", ".pdf" };

    public string Name => order.Name;

    /// <summary>Writes the whole ZIP. When a file fails, <paramref name="abort"/> cuts the connection before the ZIP is closed: a ZIP with a file missing must never look complete.</summary>
    public async Task WriteAsync(Stream target, Action abort, CancellationToken ct)
    {
        try
        {
            await using var sink = new HeadersFirst(target);
            await using var zip = await ZipArchive.CreateAsync(sink, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8, ct);
            try
            {
                long left = maxBytes;
                var buffer = new byte[FileLimits.Default.BufferSize];
                foreach (var line in order.Lines)
                {
                    var entry = zip.CreateEntry(line.Name, line.IsDir || Packed.Contains(Path.GetExtension(line.Name)) ? CompressionLevel.NoCompression : CompressionLevel.Fastest);
                    entry.LastWriteTime = line.Modified.Year is >= 1980 and <= 2107 ? line.Modified : new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    if (line.IsDir) continue;
                    await using var from = await session.OpenReadAsync(line.Path, ct);
                    await using var to = await entry.OpenAsync(ct);
                    for (int n; (n = await from.ReadAsync(buffer, ct)) > 0;)
                    {
                        if ((left -= n) < 0) throw new FileRuleException("too_large", "The files grew beyond the limit.");
                        await to.WriteAsync(buffer.AsMemory(0, n), ct);
                    }
                }
            }
            catch (Exception e)
            {
                abort();
                if (e is not OperationCanceledException) await failed(FileErrors.Code(e));
                throw;
            }
        }
        catch (Exception) { /* the connection is cut and the history has the reason */ }
    }

    public async ValueTask DisposeAsync()
    {
        try { await session.DisposeAsync(); }
        finally { release(); }
    }

    /// <summary>
    /// .NET writes the head of an empty file or a folder of a ZIP synchronously, which a web answer refuses: such a write (a few bytes, never the content of a file) is kept and goes out with the next asynchronous one, in the same order.
    /// </summary>
    internal sealed class HeadersFirst(Stream target) : Stream
    {
        private readonly MemoryStream _kept = new();

        public override void Write(ReadOnlySpan<byte> buffer) => _kept.Write(buffer);
        public override void Write(byte[] buffer, int offset, int count) => _kept.Write(buffer, offset, count);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await SendKept(cancellationToken);
            await target.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async Task FlushAsync(CancellationToken cancellationToken) { await SendKept(cancellationToken); await target.FlushAsync(cancellationToken); }
        public override void Flush() { }
        public override async ValueTask DisposeAsync() { await SendKept(CancellationToken.None); await base.DisposeAsync(); }

        private async ValueTask SendKept(CancellationToken ct)
        {
            if (_kept.Length == 0) return;
            await target.WriteAsync(_kept.GetBuffer().AsMemory(0, (int)_kept.Length), ct);
            _kept.SetLength(0);
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
