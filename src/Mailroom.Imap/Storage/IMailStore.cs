namespace Mailroom.Imap;

/// <summary>
/// Gives access to mail. Implemented by the code that uses Mailroom: only it knows where the mail is.
/// One instance serves all sessions, so calls may run concurrently.
/// </summary>
public interface IMailStore
{
    /// <summary>
    /// Returns the mailbox as it is now.
    /// Throw only when the store itself failed: the client is then told to retry later.
    /// </summary>
    /// <param name="user">The user returned by <see cref="IImapAuthenticator"/>.</param>
    /// <param name="mailbox">Mailbox name. INBOX always arrives in upper case; how other names compare is up to the store.</param>
    /// <param name="cancellationToken">Signals that the result is no longer needed.</param>
    /// <returns>The mailbox, or null when the user has no such mailbox.</returns>
    Task<MailboxSnapshot?> OpenAsync(IImapUser user, string mailbox, CancellationToken cancellationToken);
}
