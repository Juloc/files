using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Files.Tools;

/// <summary>
/// What an answer of a tool looks like to a model (decision 92): lists come in pages, a long text is cut and says so (the tool door would cut the JSON in the middle at 32 000 characters), and a text carries a <see cref="VersionOf"/> so a later save knows
/// what was read.
/// </summary>
public static class AiAnswer
{
    /// <summary>The most entries of one page of a list.</summary>
    public const int PageSize = 100;

    /// <summary>The room of one answer in characters of JSON: under the door's 32 000, so nothing is cut behind the tool's back.</summary>
    public const int ListRoom = 24_000, TextRoom = 28_000;

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The page of <paramref name="all"/> that starts at <paramref name="from"/>: at most <see cref="PageSize"/> entries and no more than fits, at least one; <c>Next</c> is where the following page starts, null when there is none.</summary>
    public static (IReadOnlyList<T> Items, int? Next) Page<T>(IReadOnlyList<T> all, int from)
    {
        from = Math.Max(0, from);
        var page = new List<T>();
        var used = 0;
        for (var i = from; i < all.Count && page.Count < PageSize; i++)
        {
            used += JsonSerializer.Serialize(all[i], JsonSerializerOptions.Web).Length + 1;
            if (used > ListRoom && page.Count > 0) break;
            page.Add(all[i]);
        }
        var next = from + page.Count;
        return (page, next < all.Count ? next : null);
    }

    /// <summary>The start of <paramref name="text"/> that fits an answer (never in the middle of a character), and whether something was cut off.</summary>
    public static (string Text, bool Cut) Fit(string text, int room = TextRoom)
    {
        if (Written(text) <= room) return (text, false);
        int low = 0, high = Math.Min(text.Length, room);
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (Written(text[..mid]) <= room) low = mid; else high = mid - 1;
        }
        if (low > 0 && char.IsHighSurrogate(text[low - 1])) low--;
        return (text[..low], true);
    }

    private static int Written(string s) => JsonSerializer.Serialize(s, Relaxed).Length;

    /// <summary>The version of a file's content: what <c>read_file_text</c> answers and <c>save_text</c> asks back. Short on purpose: a longer random text would be taken for a secret by the tool door and removed.</summary>
    public static string VersionOf(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes))[..24];
}
