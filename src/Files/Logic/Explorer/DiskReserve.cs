namespace Files.Explorer;

/// <summary>The free and whole bytes of the disk that holds a folder; null when the system does not say. A test puts its own numbers in.</summary>
public interface IDiskSpace
{
    (long Free, long Total)? Of(string folder);
}

public sealed class DiskSpace : IDiskSpace
{
    public (long Free, long Total)? Of(string folder)
    {
        try { var d = new DriveInfo(Path.GetFullPath(folder)); return (d.AvailableFreeSpace, d.TotalSize); }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>
/// What stays free on the disk of the own places: the larger of <c>files.reserve_gb</c> and <c>files.reserve_percent</c> of the disk. A write that would leave less is <c>no_space</c>, so no upload and no copy, from the browser, the drive or another app, can fill
/// the disk the database stands on too. Every file written into an own place goes through <see cref="LocalFiles.CreateAsync"/>, which asks here before and while it is written; a step that knows its size asks before the first byte.
/// </summary>
public sealed class DiskReserve(IDiskSpace disk, LocalRoots roots, FilesSettings settings)
{
    /// <summary>The check as the settings stand now: throws <c>no_space</c> when so many bytes more would reach into the reserve.</summary>
    public async Task<Action<long>> CheckerAsync(CancellationToken ct)
    {
        var config = await settings.ReadAsync(ct);
        return bytes =>
        {
            if (disk.Of(roots.DataDirectory) is not { } space) return;
            var kept = Math.Max(config.ReserveGb * 1024L * 1024 * 1024, space.Total / 100 * config.ReservePercent);
            if (space.Free - bytes < kept) throw new FileRuleException("no_space", "Not enough free space on the server.");
        };
    }

    /// <summary>A file being written that asks again every <see cref="Step"/> bytes, so a length that was not announced, or many files at once, stop at the reserve too.</summary>
    internal static Stream Guard(Stream file, Action<long> check) => new Guarded(file, check);

    private const int Step = 8 * 1024 * 1024;

    private sealed class Guarded(Stream file, Action<long> check) : Stream
    {
        private long _allowed;

        private void Ask(int more)
        {
            if (more <= _allowed) { _allowed -= more; return; }
            check(more);
            _allowed = Step;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) { Ask(buffer.Length); return file.WriteAsync(buffer, cancellationToken); }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override void Write(byte[] buffer, int offset, int count) { Ask(count); file.Write(buffer, offset, count); }
        public override void Flush() => file.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => file.FlushAsync(cancellationToken);
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => file.Length;
        public override long Position { get => file.Position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) file.Dispose(); base.Dispose(disposing); }
        public override async ValueTask DisposeAsync() { await file.DisposeAsync(); GC.SuppressFinalize(this); }
    }
}
