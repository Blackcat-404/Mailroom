namespace Mailroom.Imap;

// Implemented by the code that uses Mailroom: only it knows where the mail is.
// One instance serves all sessions, so calls may run concurrently.
public interface IMailStore
{
    // Returns the mailbox as it is now, or null when the user has no such mailbox.
    // The name INBOX always arrives in upper case; how other names compare is up to the store.
    // Throw only when the store itself failed: the client is then told to retry later.
    Task<MailboxSnapshot?> OpenAsync(ImapUser user, string mailbox, CancellationToken cancellationToken);
}
