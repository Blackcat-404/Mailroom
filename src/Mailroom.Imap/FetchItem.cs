namespace Mailroom.Imap;

// What a client asks FETCH to return for every message.
public abstract record FetchItem;

public record UidItem : FetchItem;

public record FlagsItem : FetchItem;

// RFC822.SIZE
public record SizeItem : FetchItem;

// BODY[...] or BODY.PEEK[...]. Peek means "do not set \Seen".
// HeaderFields: null for the whole message (BODY[]), otherwise the names from HEADER.FIELDS (...).
public record BodyItem(bool Peek, IReadOnlyList<string>? HeaderFields) : FetchItem;
