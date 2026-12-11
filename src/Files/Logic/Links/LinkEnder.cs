using Npgsql;

namespace Files.Links;

/// <summary>
/// Ends share links when what they point at is removed or replaced through the app (decision 32): the links of that path and of everything below it, for ALL makers on the place. The explorer's local session calls it BEFORE every step that deletes,
/// renames, moves away or overwrites an entry. What changes outside the app is caught by the size and time stored in the link (<see cref="Shares"/>).
/// </summary>
public sealed class LinkEnder(NpgsqlDataSource db)
{
    public Task EndUnderAsync(string place, string path, Guid? owner, CancellationToken ct) => LinkStore.EndUnderAsync(db, place, path, owner, ct);
}
