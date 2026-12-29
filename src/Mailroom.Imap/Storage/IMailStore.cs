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

    /// <summary>
    /// Changes the flags of one message. Must be atomic: two sessions may change the same message at once,
    /// and neither change may be lost. That is why it receives the change and not the resulting flags.
    /// Throw only when the store itself failed: the client is then told to retry later.
    /// </summary>
    /// <param name="user">The user returned by <see cref="IImapAuthenticator"/>.</param>
    /// <param name="mailbox">The name from <see cref="MailboxSnapshot.Name"/>.</param>
    /// <param name="uidValidity">UIDVALIDITY the session knows. If the mailbox has another one by now, return null.</param>
    /// <param name="uid">UID of the message.</param>
    /// <param name="change">What to do with <paramref name="flags"/>.</param>
    /// <param name="flags">System flags without duplicates, e.g. \Seen. May be empty.</param>
    /// <param name="cancellationToken">Signals that the result is no longer needed.</param>
    /// <returns>All flags the message has now, or null when there is no such message.</returns>
    Task<IReadOnlyList<string>?> ChangeFlagsAsync(
        IImapUser user, string mailbox, uint uidValidity, uint uid,
        FlagChange change, IReadOnlyList<string> flags, CancellationToken cancellationToken);

    /// <summary>
    /// Permanently removes every message that has the \Deleted flag. Their UIDs must never be used again.
    /// Throw only when the store itself failed.
    /// </summary>
    /// <param name="user">The user returned by <see cref="IImapAuthenticator"/>.</param>
    /// <param name="mailbox">The name from <see cref="MailboxSnapshot.Name"/>.</param>
    /// <param name="uidValidity">UIDVALIDITY the session knows. If the mailbox has another one by now, do nothing.</param>
    /// <param name="cancellationToken">Signals that the result is no longer needed.</param>
    Task ExpungeAsync(IImapUser user, string mailbox, uint uidValidity, CancellationToken cancellationToken);

    /// <summary>
    /// Asks the store to report changes in a mailbox: messages added or removed, flags changed, the mailbox replaced.
    /// The report says only that something changed; the session then calls <see cref="OpenAsync"/> and compares.
    /// </summary>
    /// <param name="user">The user returned by <see cref="IImapAuthenticator"/>.</param>
    /// <param name="mailbox">The name from <see cref="MailboxSnapshot.Name"/>.</param>
    /// <param name="onChanged">
    /// Call it after a change, once <see cref="OpenAsync"/> already returns the new state. Any thread may call it;
    /// it returns at once and never throws. An extra call does no harm, a missing one leaves the client without news.
    /// </param>
    /// <param name="cancellationToken">Signals that the result is no longer needed.</param>
    /// <returns>The subscription. The session disposes it when it stops listening.</returns>
    Task<IAsyncDisposable> SubscribeAsync(
        IImapUser user, string mailbox, Action onChanged, CancellationToken cancellationToken);
}
