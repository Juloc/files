namespace Files.Links;

/// <summary>A new link: the file (place and path) and for how many days (1, 7 or 30).</summary>
public sealed record LinkInput(string? Place, string? Path, int Days);

/// <summary>The links of one file of the person; without a path (and a place) the list is all of the person's live links, or those of one place.</summary>
public sealed record LinkQuery(string? Place, string? Path, int From = 0);

/// <summary>The answer of a new link: its id, the address path with the token (shown ONCE, never stored) and when it expires.</summary>
public sealed record NewLink(Guid Id, string Url, DateTimeOffset Expires);

/// <summary>A live link in a list: never the token (only its hash is stored). <see cref="Place"/> and <see cref="Path"/> say which file it is for; the name is the last part of the path.</summary>
public sealed record LinkView(Guid Id, string Place, string Path, DateTimeOffset Created, DateTimeOffset Expires, int Downloads);

/// <summary>What the public page shows of a shared file: the name, the size, whether it is a picture and until when the link works. Never the place, the path or the person.</summary>
public sealed record ShareView(string Name, long Size, bool Picture, DateTimeOffset Expires);

/// <summary>The public door asks for the bytes of a link; <see cref="Inline"/> is honoured for a picture only.</summary>
public sealed record ShareOpen(string? Token, bool Inline);

/// <summary>A live link as the store finds it by the hash of its token.</summary>
public sealed record LinkRow(Guid Id, Guid UserId, string PlaceId, string Path, DateTimeOffset Expires, long Size, DateTimeOffset Modified);

/// <summary>A thumbnail to ask for; <see cref="IfNoneMatch"/> is the tag the browser sent (a match answers 304 before anything is rendered).</summary>
public sealed record ThumbInput(string? Place, string? Path, string? IfNoneMatch);

/// <summary>The answer of the thumbnail service: the tag, and the file on disk (null: the browser has the current one, 304).</summary>
public sealed record ThumbResult(string Etag, string? File);
