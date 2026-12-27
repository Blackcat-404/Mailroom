namespace Mailroom.Imap;

/// <summary>
/// A mailbox at one moment. Everything comes in one object, because separate calls could
/// contradict each other when a message arrives between them.
/// </summary>
/// <param name="UidValidity">Must increase whenever old UIDs are no longer valid; clients then drop their cache.</param>
/// <param name="UidNext">The UID the next new message will get.</param>
/// <param name="Messages">Ordered by ascending UID; must not change after the snapshot is returned.</param>
public record MailboxSnapshot(uint UidValidity, uint UidNext, IReadOnlyList<MessageInfo> Messages);

/// <summary>
/// What the session knows about a message without reading its content.
/// </summary>
/// <param name="Uid">Unique identifier: only grows, is never reused.</param>
/// <param name="Flags">Flags of the message, e.g. \Seen.</param>
public record MessageInfo(uint Uid, IReadOnlyList<string> Flags);
