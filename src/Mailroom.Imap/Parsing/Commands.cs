using System.Text;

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
/// IDLE: wait for changes and report them at once. Lasts until the client sends DONE.
/// </summary>
/// <param name="Tag">Echoed by the server in the tagged response.</param>
public record IdleCommand(string Tag) : Command(Tag);

/// <summary>
/// LOGOUT: end the session.
/// </summary>
/// <param name="Tag">Echoed by the server in the tagged response.</param>
public record LogoutCommand(string Tag) : Command(Tag);

/// <summary>
/// STARTTLS: switch this connection to TLS.
/// </summary>
/// <param name="Tag">Echoed by the server in the tagged response.</param>
public record StartTlsCommand(string Tag) : Command(Tag);

/// <summary>
/// LOGIN: authenticate with a plaintext password.
/// </summary>
/// <param name="Tag">Echoed by the server in the tagged response.</param>
/// <param name="User">User name, one char per byte.</param>
/// <param name="Password">Password, one char per byte.</param>
public record LoginCommand(string Tag, string User, string Password) : Command(Tag)
{
    /// <summary>
    /// Used by ToString(). The generated method would print the password, and sooner or later it would end up in a log.
    /// </summary>
    protected override bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"Tag = {Tag}, User = {User}, Password = ***");
        return true;
    }
}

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

/// <summary>
/// UID STORE: change flags of messages chosen by UID.
/// </summary>
/// <param name="Tag">Echoed by the server in the tagged response.</param>
/// <param name="Uids">Which messages.</param>
/// <param name="Change">Add, remove or replace.</param>
/// <param name="Flags">Flags as the client sent them; may include ones Mailroom does not support.</param>
/// <param name="Silent">True for the .SILENT form: the client does not want to see the resulting flags.</param>
public record UidStoreCommand(
    string Tag, IReadOnlyList<UidRange> Uids, FlagChange Change, IReadOnlyList<string> Flags, bool Silent) : Command(Tag);

/// <summary>
/// CLOSE: remove messages marked \Deleted and leave the mailbox.
/// </summary>
/// <param name="Tag">Echoed by the server in the tagged response.</param>
public record CloseCommand(string Tag) : Command(Tag);
