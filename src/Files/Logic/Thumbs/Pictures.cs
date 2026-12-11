namespace Files.Thumbs;

/// <summary>
/// What a picture is, by its first bytes and never by its name (FILE-02): only png, jpeg, gif and webp. SVG, HEIC, TIFF, PDF and everything else is "not a picture" here, so a file named like one is neither thumbnailed nor shown inline.
/// // stopgap until base offers path thumbnails (C-14): the base sniffs the files it stores itself.
/// </summary>
public static class Pictures
{
    /// <summary>The bytes a decision needs.</summary>
    public const int HeadBytes = 16;

    /// <summary>The content type the SERVER sets for what the bytes say; null when they are no picture of the four types.</summary>
    public static string? Sniff(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return "image/png";
        if (head.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF })) return "image/jpeg";
        if (head.StartsWith("GIF87a"u8) || head.StartsWith("GIF89a"u8)) return "image/gif";
        if (head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head.Slice(8, 4).SequenceEqual("WEBP"u8)) return "image/webp";
        return null;
    }

    /// <summary>Reads the start of a stream and says what picture it is (null: none). The stream stays where it was moved to; the caller seeks back or sends the head first.</summary>
    public static async Task<(string? Type, byte[] Head)> ReadAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[HeadBytes];
        var n = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
        var head = n == buffer.Length ? buffer : buffer[..n];
        return (Sniff(head), head);
    }

    /// <summary>The file extension that goes with a type, for the <see cref="Files.Explorer.PreviewType"/> of a shared picture.</summary>
    public static Explorer.PreviewType TypeOf(string contentType) => contentType switch
    {
        "image/png" => new("png", Explorer.PreviewKind.Image, contentType),
        "image/gif" => new("gif", Explorer.PreviewKind.Image, contentType),
        "image/webp" => new("webp", Explorer.PreviewKind.Image, contentType),
        _ => new("jpg", Explorer.PreviewKind.Image, "image/jpeg"),
    };
}
