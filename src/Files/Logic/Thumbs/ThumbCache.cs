using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using NetVips;

namespace Files.Thumbs;

/// <summary>
/// The thumbnails of pictures by path (decision 31): a JPEG of at most <see cref="Side"/> pixels on its longest side, kept on disk under <c>BASE_DATA/cache/thumbs/&lt;sha256&gt;.jpg</c> (never inside a person's place, so never listed; the name is a hash of the
/// person, the place, the path, the size and the time of the file, so a changed file gets a new one). At most <see cref="Parallel"/> are rendered at once; a request that cannot get its turn in <see cref="Wait"/> answers "busy".
/// The picture is decoded in a limited way as in the base (FILE-06): only the four loaders of FILE-02 may run, the header is read first and a picture above <see cref="MaxPixels"/> is refused before a pixel is decoded, one thread, a small cache, a job is
/// cancelled after <see cref="Timeout"/>. The source is copied to a temporary file first (it comes from the safe stream of the place), because libvips loads from a file path with the allowed file loaders only.
/// // stopgap until base offers path thumbnails (C-14): the base makes WebP thumbnails of the files it stores itself, by id.
/// </summary>
public sealed class ThumbCache(string dataDirectory, ILogger<ThumbCache> log, TimeProvider? clock = null)
{
    public const int Side = 256, Quality = 80, Parallel = 2;

    /// <summary>40 megapixels, and 200 for a JPEG, which libvips shrinks while it loads: the base's own numbers (FILE-06, its <c>PictureLimits</c>, which no app can read yet).</summary>
    public const long MaxPixels = 40_000_000, MaxJpegPixels = 200_000_000;

    /// <summary>Whether a picture of this size, opened by this loader of libvips, may be decoded.</summary>
    public static bool Allows(int width, int height, string? loader) => width > 0 && height > 0 && (long)width * height <= (loader?.StartsWith("jpegload", StringComparison.Ordinal) == true ? MaxJpegPixels : MaxPixels);

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20), Wait = TimeSpan.FromSeconds(10), MaxAge = TimeSpan.FromDays(30);

    private static readonly string[] Loaders = ["VipsForeignLoadPngFile", "VipsForeignLoadJpegFile", "VipsForeignLoadNsgifFile", "VipsForeignLoadWebpFile"];
    private static readonly object InitLock = new();
    private static bool _ready, _broken;

    private readonly SemaphoreSlim _turns = new(Parallel, Parallel);
    private readonly string _thumbs = Path.Combine(dataDirectory, "cache", "thumbs"), _temp = Path.Combine(dataDirectory, "cache", "tmp");
    private int _made;

    /// <summary>The name of a thumbnail: everything that makes it a different picture. The person is part of it (the place "mine" is a different folder for everybody).</summary>
    public static string KeyOf(Guid person, string place, string path, long size, DateTimeOffset modified) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{person:N}|{place}|{path}|{Side}|{size}|{modified.UtcTicks}"))).ToLowerInvariant();

    /// <summary>The tag of the answer: from the same key, so it changes exactly when the thumbnail does.</summary>
    public static string EtagOf(string key) => "\"" + key[..32] + "\"";

    public string PathOf(string key) => Path.Combine(_thumbs, key + ".jpg");

    public bool Has(string key) => File.Exists(PathOf(key));

    /// <summary>
    /// Renders the thumbnail of <paramref name="source"/> (already known to be a picture of the four types) into the cache. Null when it is made (or was made while this waited), else the code: <c>busy</c> (no turn in time),
    /// <c>not_found</c> (too large, broken, no library).
    /// </summary>
    public async Task<string?> MakeAsync(string key, Stream source, CancellationToken ct)
    {
        if (!await _turns.WaitAsync(Wait, ct)) return "busy";
        string? input = null, output = null;
        try
        {
            if (Has(key)) return null;                      // another request made it while this one waited for its turn
            if (!Ready()) return "not_found";
            Directory.CreateDirectory(_thumbs);
            Directory.CreateDirectory(_temp);
            input = Path.Combine(_temp, Guid.NewGuid().ToString("N") + ".src");
            await using (var copy = new FileStream(input, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true)) await source.CopyToAsync(copy, ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);
            var bytes = await Task.Run(() => Render(input, timeout.Token), timeout.Token);
            if (bytes is null) { log.LogInformation("A picture is too large for a thumbnail."); return "not_found"; }
            output = Path.Combine(_temp, Guid.NewGuid().ToString("N") + ".out");
            await File.WriteAllBytesAsync(output, bytes, ct);
            File.Move(output, PathOf(key), overwrite: true);
            output = null;
            if (Interlocked.Increment(ref _made) % 200 == 0) Sweep();
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e)
        {
            log.LogWarning(e, "No thumbnail could be made for a picture; it stays without one.");
            return "not_found";
        }
        finally
        {
            _turns.Release();
            TryDelete(input);
            TryDelete(output);
        }
    }

    /// <summary>The JPEG bytes, or null above the pixel cap. The header is read first (lazy open: no pixel is decoded), then libvips shrinks while it loads, so a large picture is never held whole. A picture with transparency is laid on white.</summary>
    private static byte[]? Render(string path, CancellationToken ct)
    {
        using (var head = Image.NewFromFile(path, access: Enums.Access.Sequential, failOn: Enums.FailOn.Error))
            if (!Allows(head.Width, head.Height, head.Get("vips-loader") as string)) return null;
        using var thumb = Image.Thumbnail(path, Side, Side, Enums.Size.Down, failOn: Enums.FailOn.Error);
        thumb.SetProgress(new Progress<int>(), ct);
        using var flat = thumb.HasAlpha() ? thumb.Flatten(background: [255.0, 255.0, 255.0]) : null;
        return (flat ?? thumb).JpegsaveBuffer(q: Quality, keep: Enums.ForeignKeep.None);
    }

    /// <summary>Takes away thumbnails nobody asked for in a month and leftovers of the temporary folder older than an hour.</summary>
    public void Sweep()
    {
        try
        {
            if (!Directory.Exists(_thumbs)) return;     // nothing made yet
            var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
            foreach (var f in Directory.EnumerateFiles(_thumbs, "*.jpg")) if (now - File.GetLastAccessTimeUtc(f) > MaxAge && now - File.GetLastWriteTimeUtc(f) > MaxAge) TryDelete(f);
            if (Directory.Exists(_temp)) foreach (var f in Directory.EnumerateFiles(_temp)) if (now - File.GetLastWriteTimeUtc(f) > TimeSpan.FromHours(1)) TryDelete(f);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogWarning(e, "The thumbnail cache could not be swept."); }
    }

    private static void TryDelete(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a leftover; the sweep takes it */ }
    }

    /// <summary>Sets the limits of libvips once for the process (they are global, and the same as the base's): the four file loaders, one thread, a small cache. False when the native library does not load.</summary>
    private bool Ready()
    {
        lock (InitLock)
        {
            if (_ready) return true;
            if (_broken) return false;
            try
            {
                NetVips.NetVips.BlockUntrusted = true;
                Operation.Block("VipsForeignLoad", true);
                foreach (var loader in Loaders) Operation.Block(loader, false);
                NetVips.NetVips.Concurrency = 1;
                Cache.Max = 10;
                Cache.MaxMem = 64 * 1024 * 1024;
                Cache.MaxFiles = 4;
                _ready = true;
            }
            catch (Exception e)
            {
                _broken = true;
                log.LogWarning(e, "libvips did not load: pictures get no thumbnails.");
            }
            return _ready;
        }
    }
}
