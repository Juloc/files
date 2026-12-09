using System.Globalization;
using System.Text;

namespace Files.Explorer;

public enum PreviewKind { Image, Video, Audio, Pdf, Word, Sheet }

/// <summary>A type the preview may show: the extension (lower case), the kind and the content type THE SERVER sets (never one from the content of the file).</summary>
public sealed record PreviewType(string Extension, PreviewKind Kind, string ContentType);

/// <summary>What a Range header becomes: <c>Start</c> and <c>End</c> (inclusive) of the bytes sent; <c>Partial</c> = 206, else the whole file (200); <c>Unsatisfiable</c> = 416.</summary>
public readonly record struct PreviewRange(long Start, long End, bool Partial, bool Unsatisfiable);

/// <summary>
/// The pure rules of the preview (docs/FILES-VIEWER.md of the old JulOS, part C): a narrow answer of its own next to the download, which never shows a page. Only what is on a FIXED list (extension) AND whose start fits that extension (magic bytes) is shown;
/// the content type comes from the list. HTML, SVG, XML, scripts and everything unknown are refused, never delivered. The file comes in a stream, never whole into memory; Range exists for files that can be positioned (not on a root place, whose confirmation counts once).
/// </summary>
public static class FilePreview
{
    /// <summary>The number of bytes from the start the comparison reads (a PDF may have its head moved down to 1024 bytes).</summary>
    public const int HeadSize = 1024;

    /// <summary>Preview streams open at once per person on places: a video asks with several Range requests, and downloads (3) would choke it.</summary>
    public const int MaxStreams = 6;

    private static readonly Dictionary<string, PreviewType> Types = Build(
        ("png", PreviewKind.Image, "image/png"), ("jpg", PreviewKind.Image, "image/jpeg"), ("jpeg", PreviewKind.Image, "image/jpeg"), ("gif", PreviewKind.Image, "image/gif"),
        ("webp", PreviewKind.Image, "image/webp"), ("avif", PreviewKind.Image, "image/avif"),
        ("mp4", PreviewKind.Video, "video/mp4"), ("webm", PreviewKind.Video, "video/webm"),
        ("mp3", PreviewKind.Audio, "audio/mpeg"), ("ogg", PreviewKind.Audio, "audio/ogg"), ("wav", PreviewKind.Audio, "audio/wav"), ("flac", PreviewKind.Audio, "audio/flac"), ("m4a", PreviewKind.Audio, "audio/mp4"),
        ("pdf", PreviewKind.Pdf, "application/pdf"),
        // Word, Excel and csv are shown by the script of the viewer from a fetch (vendored libraries, decision 23): the server delivers them as an unknown type, never as a document
        ("docx", PreviewKind.Word, "application/octet-stream"), ("xlsx", PreviewKind.Sheet, "application/octet-stream"), ("csv", PreviewKind.Sheet, "application/octet-stream"));

    private static Dictionary<string, PreviewType> Build(params (string Ext, PreviewKind Kind, string Type)[] all) => all.ToDictionary(t => t.Ext, t => new PreviewType(t.Ext, t.Kind, t.Type), StringComparer.Ordinal);

    /// <summary>The type by the extension of the name; null when it is not on the list (SVG, HTML, XML, JS, no extension, anything unknown).</summary>
    public static PreviewType? ByName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        var dot = name.LastIndexOf('.');
        return dot < 0 || dot == name.Length - 1 ? null : Types.GetValueOrDefault(name[(dot + 1)..].ToLowerInvariant());
    }

    /// <summary>The error code when this file is not shown (else null): type not on the list, video or audio on a root place, too large. Only the name and the size; nothing is read.</summary>
    public static string? Refuse(string? name, long size, bool root, long previewMax, long hardMax)
    {
        if (ByName(name) is not { } type) return "preview_type";
        if (root && type.Kind is PreviewKind.Video or PreviewKind.Audio) return "preview_root_type";
        // image and PDF up to the set limit (50 MiB); video and audio come in pieces (Range) and stand only under the limit for every file (files.max_mb)
        var limit = type.Kind is PreviewKind.Video or PreviewKind.Audio ? hardMax : Math.Min(previewMax, hardMax);
        return size > limit ? "preview_too_large" : null;
    }

    private static bool Starts(ReadOnlySpan<byte> head, ReadOnlySpan<byte> prefix) => head.StartsWith(prefix);
    private static bool At(ReadOnlySpan<byte> head, int offset, string ascii) => head.Length >= offset + ascii.Length && head.Slice(offset, ascii.Length).SequenceEqual(Encoding.ASCII.GetBytes(ascii));

    /// <summary>An ISO base media file (mp4, m4a, avif): the box "ftyp" stands right at the start; <paramref name="brand"/> checks the brands (null: any).</summary>
    private static bool Ftyp(ReadOnlySpan<byte> head, Func<string, bool>? brand)
    {
        if (!At(head, 4, "ftyp") || head.Length < 12) return false;
        if (brand is null) return true;
        var size = (long)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(head);
        var end = (int)Math.Clamp(size, 12, Math.Min(head.Length, 64));
        // the major brand (byte 8) and the compatible brands (from byte 16, four bytes each)
        if (brand(Encoding.ASCII.GetString(head.Slice(8, 4)))) return true;
        for (var i = 16; i + 4 <= end; i += 4) if (brand(Encoding.ASCII.GetString(head.Slice(i, 4)))) return true;
        return false;
    }

    /// <summary>Does the start look like text (csv)? No NUL byte, except in UTF-16 with a mark (Excel's "Unicode text"). A text is harmless: the answer is never a document.</summary>
    private static bool IsText(ReadOnlySpan<byte> head) => Starts(head, [0xFF, 0xFE]) || Starts(head, [0xFE, 0xFF]) || head.IndexOf((byte)0) < 0;

    /// <summary>Does the start of the file fit the extension? As a browser would sniff the content, but strict: when it does not fit, the file is not delivered.</summary>
    public static bool MatchesContent(PreviewType type, ReadOnlySpan<byte> head) => type.Extension switch
    {
        "png" => Starts(head, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]),
        "jpg" or "jpeg" => Starts(head, [0xFF, 0xD8, 0xFF]),
        "gif" => At(head, 0, "GIF87a") || At(head, 0, "GIF89a"),
        "webp" => At(head, 0, "RIFF") && At(head, 8, "WEBP"),
        "avif" => Ftyp(head, b => b is "avif" or "avis"),
        "mp4" => Ftyp(head, null),
        "m4a" => Ftyp(head, null),
        "webm" => Starts(head, [0x1A, 0x45, 0xDF, 0xA3]),
        "mp3" => At(head, 0, "ID3") || (head.Length >= 2 && head[0] == 0xFF && (head[1] & 0xE0) == 0xE0),
        "ogg" => At(head, 0, "OggS"),
        "wav" => At(head, 0, "RIFF") && At(head, 8, "WAVE"),
        "flac" => At(head, 0, "fLaC"),
        "pdf" => head.IndexOf("%PDF-"u8) is >= 0 and < HeadSize,
        // docx and xlsx are ZIP files (the head of a local entry); the check of the content and the limit for what is unpacked is the browser's, the server never unpacks
        "docx" or "xlsx" => Starts(head, [0x50, 0x4B, 0x03, 0x04]),
        "csv" => IsText(head),
        _ => false,
    };

    /// <summary>Reads the start of the stream (at most <see cref="HeadSize"/> bytes) and compares it with the extension. Code <c>preview_content</c> when it does not fit (or the file is empty).</summary>
    public static async Task<(string? Code, byte[] Head)> ReadHeadAsync(Stream stream, PreviewType type, long length, CancellationToken ct)
    {
        var buffer = new byte[(int)Math.Min(HeadSize, length)];
        var n = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
        var head = n == buffer.Length ? buffer : buffer[..n];
        return (n > 0 && MatchesContent(type, head) ? null : "preview_content", head);
    }

    /// <summary>
    /// Reads the Range header (<c>bytes=a-b</c>, <c>bytes=a-</c>, <c>bytes=-n</c>). Several ranges, a header nobody understands and <c>If-Range</c> (we send no validator) count as absent: the whole file, 200. A start behind the end is 416.
    /// <paramref name="allowed"/> false (a root place): always the whole file.
    /// </summary>
    public static PreviewRange ResolveRange(string? range, bool ifRange, long length, bool allowed)
    {
        var whole = new PreviewRange(0, length - 1, false, false);
        if (!allowed || ifRange || string.IsNullOrEmpty(range) || !range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) || range.Contains(',')) return whole;
        var spec = range[6..].Trim();
        var dash = spec.IndexOf('-');
        if (dash < 0) return whole;
        var (from, to) = (spec[..dash].Trim(), spec[(dash + 1)..].Trim());
        static bool Num(string s, out long v) => long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out v);
        if (from.Length == 0)
        {
            // "-n": the last n bytes
            if (!Num(to, out var last)) return whole;
            return last == 0 || length == 0 ? new PreviewRange(0, 0, false, true) : new PreviewRange(Math.Max(0, length - last), length - 1, true, false);
        }
        if (!Num(from, out var start) || (to.Length > 0 && !Num(to, out _))) return whole;
        long end = length - 1;
        if (to.Length > 0) { Num(to, out var e); if (e < start) return whole; end = Math.Min(e, length - 1); }
        return start >= length ? new PreviewRange(0, 0, false, true) : new PreviewRange(start, end, true, false);
    }

    /// <summary>Content-Disposition for a file: an ASCII name to fall back on and the name in UTF-8 (RFC 6266), without characters that could disturb the header.</summary>
    public static string ContentDisposition(string name, string disposition = "attachment")
    {
        var clean = new string(name.Select(c => char.IsControl(c) || c is '"' or '\\' or '/' or ';' ? '_' : c).ToArray());
        var ascii = new string(clean.Select(c => c < 127 && c >= 32 ? c : '_').ToArray());
        return $"{disposition}; filename=\"{ascii}\"; filename*=UTF-8''{Uri.EscapeDataString(clean)}";
    }
}
