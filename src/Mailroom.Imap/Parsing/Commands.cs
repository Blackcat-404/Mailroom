namespace Mailroom.Imap;

/// <summary>
/// A parsed client command.
/// </summary>
/// <param name="Tag">Chosen by the client; the server must echo it in the tagged response.</param>
public abstract record Command(string Tag);

/// <summary>
/// CAPABILITY: what can the server do?
/// </summary>
/// <param name="Tag">Echoed by the server in the tagged response.</param>
public record CapabilityCommand(string Tag) : Command(Tag);

/// <summary>
/// NOOP: does nothing, but gives the server a chance to report news.
/// </summary>
/// <param name="Tag">Echoed by the server in the tagged response.</param>
public record NoopCommand(string Tag) : Command(Tag);

/// <summary>
/// LOGOUT: end the session.
/// </summary>
/// <param name="Tag">Echoed by the server in the tagged response.</param>
public record LogoutCommand(string Tag) : Command(Tag);

/// <summary>
/// LOGIN: authenticate with a plaintext password.
/// </summary>
/// <param name="Tag">Echoed by the server in the tagged response.</param>
/// <param name="User">User name, one char per byte.</param>
/// <param name="Password">Password, one char per byte. Beware: ToString() of a record prints it.</param>
public record LoginCommand(string Tag, string User, string Password) : Command(Tag);

/// <summary>
/// SELECT: open a mailbox.
/// </summary>
/// <param name="Tag">Echoed by the server in the tagged response.</param>
/// <param name="Mailbox">Mailbox name, one char per byte; INBOX is always in upper case.</param>
public record SelectCommand(string Tag, string Mailbox) : Command(Tag);

/// <summary>
/// UID FETCH: return data of messages chosen by UID.
/// </summary>
/// <param name="Tag">Echoed by the server in the tagged response.</param>
/// <param name="Uids">Which messages.</param>
/// <param name="Items">What to return for each of them.</param>
public record UidFetchCommand(string Tag, IReadOnlyList<UidRange> Uids, IReadOnlyList<FetchItem> Items) : Command(Tag);
