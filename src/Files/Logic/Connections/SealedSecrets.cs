namespace Files.Connections;

/// <summary>
/// The remembered password of an own machine (no JulOS, decision 69). STOPGAP of step 3: nothing is stored yet; migration 007 and the sealing with the base's SecretBox come with the next commit.
/// </summary>
public sealed class SealedSecrets
{
    public Task<string?> ReadAsync(Guid person, Guid id, CancellationToken ct) => Task.FromResult<string?>(null);

    public Task WriteAsync(Guid person, Guid id, string password, CancellationToken ct) => throw new NotSupportedException("Sealed secrets are not built yet.");
}
