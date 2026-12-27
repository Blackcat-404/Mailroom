namespace Mailroom.Imap;

// Implemented by the code that uses Mailroom: only it knows where the users are.
// One instance serves all sessions, so calls may run concurrently.
public interface IImapAuthenticator
{
    // Returns the user, or null when the name or password is wrong.
    // Throw only when the check itself failed (e.g. the database is down): the client is then told to retry later.
    Task<ImapUser?> AuthenticateAsync(string userName, string password, CancellationToken cancellationToken);
}
