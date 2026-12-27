namespace Mailroom.Imap;

/// <summary>
/// Who has logged in. Implemented by the code that uses Mailroom, which may add whatever identifies
/// its users: a database key, a tenant, a grain id. Mailroom only passes the object
/// from <see cref="IImapAuthenticator"/> to <see cref="IMailStore"/>.
/// </summary>
public interface IImapUser
{
    /// <summary>
    /// Human-readable name, e.g. for logs. Not necessarily what the client typed.
    /// </summary>
    string Name { get; }
}
