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
public record BodyItem(bool Peek, IReadOnlyList<string>? HeaderFields) : FetchItem
{
    /// <summary>
    /// Compares the header names themselves. The generated method would compare only the references of the two lists.
    /// </summary>
    public virtual bool Equals(BodyItem? other) =>
        other is not null && EqualityContract == other.EqualityContract && Peek == other.Peek &&
        (HeaderFields is null || other.HeaderFields is null
            ? HeaderFields == other.HeaderFields
            : HeaderFields.SequenceEqual(other.HeaderFields, StringComparer.OrdinalIgnoreCase));

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Peek);
        foreach (string name in HeaderFields ?? [])
            hash.Add(name, StringComparer.OrdinalIgnoreCase);
        return hash.ToHashCode();
    }
}
