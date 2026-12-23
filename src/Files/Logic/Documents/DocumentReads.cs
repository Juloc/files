using Base.Ocr;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Files.Documents;

public enum DocumentKind { None, Word, Excel, Pdf, Picture }

/// <summary>What a read gave: the text of a page (PDF, picture) or of the whole file (Word, Excel), how many pages the file has, whether the text was recognised from a picture and may hold mistakes, whether something was left out; or the code of an error.</summary>
public sealed record DocumentResult(string Text, int Pages, bool Recognised, bool Cut, string? Error = null);

/// <summary>
/// Reads the text of documents beside the requests (decision 123): base's reader may take a minute for a scanned page and is never called inside a request (OCR-01), so a read runs here, and who asked waits a moment and else asks again with the same values.
/// A result is kept for <see cref="Kept"/>, in memory only. Its key holds the person, the place, the path, the size and the time of the file, so a changed file is read anew. The caller checks the release and the file before every question, not only the first.
/// </summary>
public sealed class DocumentReads(IOcr ocr, IHostApplicationLifetime life, TimeProvider clock, ILogger<DocumentReads> log)
{
    public const int MaxPerPerson = 2, MaxPages = 500, MaxKept = 40;
    public static readonly TimeSpan Kept = TimeSpan.FromMinutes(10);

    private sealed record Read(Guid Person, Task<DocumentResult> Work, DateTimeOffset At);

    private readonly Dictionary<string, Read> _reads = [];
    private readonly Lock _gate = new();

    public static DocumentKind KindOf(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".docx" or ".docm" => DocumentKind.Word, ".xlsx" or ".xlsm" => DocumentKind.Excel, ".pdf" => DocumentKind.Pdf,
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" => DocumentKind.Picture, _ => DocumentKind.None,
    };

    public Task<DocumentResult>? Find(string key)
    {
        lock (_gate) { Sweep(); return _reads.TryGetValue(key, out var r) ? r.Work : null; }
    }

    /// <summary>Starts to read <paramref name="file"/>, a copy this class deletes afterwards; null when the person has as many running already.</summary>
    public Task<DocumentResult>? Start(string key, Guid person, DocumentKind kind, string name, string file, int page)
    {
        lock (_gate)
        {
            Sweep();
            if (_reads.TryGetValue(key, out var same)) { Delete(file); return same.Work; }
            if (_reads.Values.Count(r => r.Person == person && !r.Work.IsCompleted) >= MaxPerPerson) { Delete(file); return null; }
            var work = Task.Run(() => ReadAsync(kind, name, file, page, life.ApplicationStopping));
            _reads[key] = new Read(person, work, clock.GetUtcNow());
            return work;
        }
    }

    private async Task<DocumentResult> ReadAsync(DocumentKind kind, string name, string file, int page, CancellationToken ct)
    {
        try
        {
            if (kind is DocumentKind.Word or DocumentKind.Excel)
            {
                await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                var (text, cut) = kind == DocumentKind.Word ? OfficeText.Word(stream, ct) : OfficeText.Excel(stream, ct);
                return new DocumentResult(text, 1, false, cut);
            }
            var type = kind == DocumentKind.Pdf ? "application/pdf" : "image/" + Path.GetExtension(name).ToLowerInvariant() switch { ".jpg" or ".jpeg" => "jpeg", var e => e[1..] };
            var read = await ocr.ReadPageAsync(file, type, page, MaxPages, ct);
            if (!read.Ok) return Failed(read.Error!.Code switch { "ocr_too_large" or "ocr_too_many_pages" => "too_large", "ocr_no_page" => "document_page", "ocr_timeout" => "timeout", _ => "document_unreadable" });
            return new DocumentResult(string.Join('\n', read.Value.Lines.Select(l => l.Text)), read.Value.Pages, read.Value.Engine == "ocr", false);
        }
        catch (Exception e) when (e is InvalidDataException or System.Xml.XmlException or IOException or NotSupportedException) { return Failed("document_unreadable"); }
        catch (OperationCanceledException) { return Failed("cancelled"); }
        catch (Exception e) { log.LogError("A document could not be read ({Type})", e.GetType().Name); return Failed("failed"); }
        finally { Delete(file); }
    }

    private static DocumentResult Failed(string code) => new("", 0, false, false, code);

    /// <summary>Forgets what is older than <see cref="Kept"/> and more than <see cref="MaxKept"/>; what still runs stays.</summary>
    private void Sweep()
    {
        var now = clock.GetUtcNow();
        foreach (var key in _reads.Where(r => r.Value.Work.IsCompleted && now - r.Value.At >= Kept).Select(r => r.Key).ToList()) _reads.Remove(key);
        foreach (var key in _reads.Where(r => r.Value.Work.IsCompleted).OrderByDescending(r => r.Value.At).Skip(MaxKept).Select(r => r.Key).ToList()) _reads.Remove(key);
    }

    private static void Delete(string file) { try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the daily sweep of the cache takes it */ } }
}
