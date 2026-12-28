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

    /// <summary>
    /// Returns the content of one message, byte for byte as it was delivered.
    /// Throw only when the store itself failed: the client is then told to retry later.
    /// </summary>
    /// <param name="user">The user returned by <see cref="IImapAuthenticator"/>.</param>
    /// <param name="mailbox">The name from <see cref="MailboxSnapshot.Name"/>.</param>
    /// <param name="uidValidity">
    /// UIDVALIDITY the session knows. If the mailbox has another one by now, the UID may mean a different message: return null.
    /// </param>
    /// <param name="uid">UID of the message.</param>
    /// <param name="cancellationToken">Signals that the result is no longer needed.</param>
    /// <returns>
    /// The content, or null when there is no such message. Write <c>return null</c> explicitly:
    /// a null byte[] silently converts to an empty message.
    /// </returns>
    Task<ReadOnlyMemory<byte>?> ReadMessageAsync(
        IImapUser user, string mailbox, uint uidValidity, uint uid, CancellationToken cancellationToken);
}
