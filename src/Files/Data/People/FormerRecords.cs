namespace Files.People;

/// <summary>The folder of a person who no longer exists (decision 66): the id (the folder's name), the bytes below it (null when too big to walk) and the number of files.</summary>
public sealed record FormerPersonView(Guid Id, long? Bytes, int Files);

/// <summary>The id of a former person as text; only a guid is accepted (it holds no path).</summary>
public sealed record FormerPersonInput(string? Id);

/// <summary>Where a kept folder went: the path inside Shared.</summary>
public sealed record KeptView(string Path);
