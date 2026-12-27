namespace Mailroom.Imap;

/// <summary>
/// What a client asks FETCH to return for every message.
/// </summary>
public abstract record FetchItem;

/// <summary>
/// UID: the unique identifier of the message.
/// </summary>
public record UidItem : FetchItem;

/// <summary>
/// FLAGS: the flags of the message, e.g. \Seen.
/// </summary>
public record FlagsItem : FetchItem;

/// <summary>
/// RFC822.SIZE: the size of the message in bytes.
/// </summary>
public record SizeItem : FetchItem;

/// <summary>
/// BODY[...] or BODY.PEEK[...]: the message itself or some of its headers.
/// </summary>
/// <param name="Peek">True for BODY.PEEK, which does not set \Seen.</param>
/// <param name="HeaderFields">Null for the whole message (BODY[]), otherwise the names from HEADER.FIELDS (...).</param>
public record BodyItem(bool Peek, IReadOnlyList<string>? HeaderFields) : FetchItem;
