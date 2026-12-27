namespace Mailroom.Imap;

// A mailbox at one moment. Everything comes in one object, because separate calls could
// contradict each other when a message arrives between them.
// Messages are ordered by ascending UID and must not change after the snapshot is returned.
public record MailboxSnapshot(uint UidValidity, uint UidNext, IReadOnlyList<MessageInfo> Messages);

public record MessageInfo(uint Uid, IReadOnlyList<string> Flags);
