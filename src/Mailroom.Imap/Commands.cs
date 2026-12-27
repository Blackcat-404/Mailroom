namespace Mailroom.Imap;

// Every client command carries the tag the server must echo in its tagged response.
public abstract record Command(string Tag);

public record CapabilityCommand(string Tag) : Command(Tag);

public record NoopCommand(string Tag) : Command(Tag);

public record LogoutCommand(string Tag) : Command(Tag);

public record LoginCommand(string Tag, string User, string Password) : Command(Tag);

public record SelectCommand(string Tag, string Mailbox) : Command(Tag);

public record UidFetchCommand(string Tag, IReadOnlyList<UidRange> Uids, IReadOnlyList<FetchItem> Items) : Command(Tag);
