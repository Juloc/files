using System.IO.Compression;
using System.Text;
using Base.Core;
using Base.Service;
using Files.Trash;

namespace Files.Explorer;

public sealed record ZipInput(string? Place, string[]? Paths);

/// <summary>A ZIP that is ready to be fetched once with <see cref="Ticket"/>: its name, how many files it holds and how many bytes they are together.</summary>
public sealed record ZipReady(Guid Ticket, string Name, int Files, long Bytes);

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
public sealed class PrepareZip(PlaceAccess access, ZipOrders orders) : Service<ZipInput, ZipReady>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<ZipReady>> Run(Call<ZipInput> c)
    {
        if (!access.Within(c.UserId, "transfer", 60)) return FileErrors.Of("rate_limited");
        if (c.In.Paths is not { Length: > 0 and <= 2000 } asked) return FileErrors.Of("invalid_path");
        try
        {
            var opened = await access.OpenAsync(c.UserId, c.In.Place, null, null, c.Ct);
            await using var session = opened.Session;
            if (opened.Place.Root) return FileErrors.Of("root_ticket");
            var limits = FileLimits.Default with { MaxBytes = (await access.Settings.ReadAsync(c.Ct)).MaxBytes };
            var lines = new List<ZipLine>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long bytes = 0;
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
            return orders.Keep(c.UserId, opened.Place.Id, title + ".zip", lines) is { } ticket ? new ZipReady(ticket, title + ".zip", lines.Count(l => !l.IsDir), bytes) : FileErrors.Of("busy");

            async Task Add(RemoteEntry entry, string name, int depth)
            {
                if (entry.Kind is not (RemoteKind.File or RemoteKind.Directory)) return;
                if (depth > limits.MaxDepth) throw new FileRuleException("too_deep", "The folder is too deep.");
                if (lines.Count >= limits.MaxItems) throw new FileRuleException("too_many_items", "Too many entries.");
                lines.Add(new ZipLine(entry.Path, entry.IsDirectory ? name + "/" : name, entry.IsDirectory, entry.Modified));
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
            await using var zip = await ZipArchive.CreateAsync(target, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8, ct);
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
}
