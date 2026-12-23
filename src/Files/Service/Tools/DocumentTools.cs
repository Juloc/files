using System.Globalization;
using Base.Core;
using Base.Service;
using Files.Documents;
using Files.Explorer;

namespace Files.Tools;

/// <summary>
/// The text of a PDF, a Word or Excel file or a picture for the AI (decision 123), page by page; a Word or Excel file has no pages of its own and comes in parts that fit an answer. Only in released folders like every read, and the file is looked at anew with every
/// question: a release that ended in between ends the answers, too. A read that takes longer than <see cref="Wait"/> goes on beside the request, and the answer says "reading".
/// </summary>
[Tool(Main = true)]
public sealed class ReadDocumentText(PlaceAccess access, DocumentReads reads, LocalRoots roots) : Service<DocumentArgs, DocumentText>
{
    public const long MaxBytes = 25L * 1024 * 1024;
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(8);

    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ForeignText = true, ReadsOnly = true };

    protected override async ValueTask<Result<DocumentText>> Run(Call<DocumentArgs> c)
    {
        using var person = PlaceAccess.PersonWrites(c.Caller);
        if (!access.Within(c.UserId, "text", 120)) return FileErrors.Of("rate_limited");
        OpenedPlace opened;
        try { opened = await access.OpenForAsync(c.Caller, c.In.Place, null, null, c.Ct); }
        catch (Exception e) when (e is not OperationCanceledException) { return FileErrors.Of(e); }
        await using var session = opened.Session;
        var place = opened.Place;
        if (place.Root) return FileErrors.Of("root_never_ai");
        if (RemotePath.Normalize(c.In.Path, null) is not { } path || path == "/") return FileErrors.Of("invalid_path");
        var kind = DocumentReads.KindOf(RemotePath.NameOf(path));
        if (kind == DocumentKind.None) return FileErrors.Of("not_document");
        var page = Math.Max(1, c.In.Page);
        try
        {
            if (await session.StatAsync(path, follow: true, c.Ct) is not { } entry) return FileErrors.Of("not_found");
            if (entry.Kind != RemoteKind.File) return FileErrors.Of("not_a_file");
            if (entry.Size > MaxBytes) return FileErrors.Of("too_large");
            var office = kind is DocumentKind.Word or DocumentKind.Excel;
            var key = string.Join('\u001f', c.UserId.ToString("N"), place.Id, path, entry.Size.ToString(CultureInfo.InvariantCulture), entry.Modified.UtcTicks.ToString(CultureInfo.InvariantCulture), office ? "all" : page.ToString(CultureInfo.InvariantCulture));
            var work = reads.Find(key);
            if (work is null)
            {
                var copy = await CopyAsync(session, path, c.Ct);
                if (copy is null) return FileErrors.Of("too_large");
                work = reads.Start(key, c.UserId, kind, RemotePath.NameOf(path), copy, page);
                if (work is null) return FileErrors.Of("busy");
            }
            if (await Task.WhenAny(work, Task.Delay(Wait, c.Ct)) != work) { c.Ct.ThrowIfCancellationRequested(); return new DocumentText(place.Id, path, "reading", page); }
            var read = await work;
            if (read.Error is { } code) { await access.AuditAsync(c.UserId, place, "text", path, "failed", code); return FileErrors.Of(code); }
            if (!office)
            {
                var (shown, less) = AiAnswer.Fit(read.Text);
                return new DocumentText(place.Id, path, "ready", page, read.Pages, shown, less || read.Cut, read.Recognised);
            }
            var parts = PartsOf(read.Text);
            if (page > parts.Count) return FileErrors.Of("document_page");
            return new DocumentText(place.Id, path, "ready", page, parts.Count, parts[page - 1], read.Cut);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await access.AuditAsync(c.UserId, place, "text", path, "failed", FileErrors.Code(e));
            return FileErrors.Of(e);
        }
    }

    /// <summary>A long text in parts that each fit an answer, cut at the end of a line where there is one near.</summary>
    public static IReadOnlyList<string> PartsOf(string text)
    {
        var parts = new List<string>();
        for (var at = 0; at < text.Length || parts.Count == 0;)
        {
            var (part, _) = AiAnswer.Fit(text.Substring(at, Math.Min(AiAnswer.TextRoom, text.Length - at)));
            if (at + part.Length < text.Length && part.LastIndexOf('\n') is var line && line > part.Length / 2) part = part[..(line + 1)];
            parts.Add(part);
            at += part.Length;
            if (part.Length == 0) break;
        }
        return parts;
    }

    /// <summary>The file as a copy beside the cache, for the reader that works on after this request; null above <see cref="MaxBytes"/> (a Google document says its size only while it is read).</summary>
    private async Task<string?> CopyAsync(IFileSession session, string path, CancellationToken ct)
    {
        var folder = Path.Combine(roots.DataDirectory, "cache", "tmp");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".doc");
        var whole = false;
        try
        {
            await using var from = await session.OpenReadAsync(path, ct);
            await using var to = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            var buffer = new byte[81920];
            long sum = 0;
            for (int n; (n = await from.ReadAsync(buffer, ct)) > 0;)
            {
                if ((sum += n) > MaxBytes) return null;
                await to.WriteAsync(buffer.AsMemory(0, n), ct);
            }
            whole = true;
            return file;
        }
        finally { if (!whole) try { File.Delete(file); } catch (IOException) { /* the daily sweep of the cache takes it */ } }
    }
}
