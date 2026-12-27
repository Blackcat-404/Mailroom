namespace Mailroom.Imap;

/// <summary>
/// Who has logged in, as reported by <see cref="IImapAuthenticator"/>.
/// </summary>
/// <param name="Name">Identifies the user to the <see cref="IMailStore"/>.</param>
public record ImapUser(string Name);
