namespace Mailroom.Imap;

/// <summary>
/// Checks credentials. Implemented by the code that uses Mailroom: only it knows where the users are.
/// One instance serves all sessions, so calls may run concurrently.
/// </summary>
public interface IImapAuthenticator
{
    /// <summary>
    /// Checks a user name and password sent with LOGIN.
    /// Throw only when the check itself failed (e.g. the database is down): the client is then told to retry later.
    /// </summary>
    /// <param name="userName">User name as sent by the client.</param>
    /// <param name="password">Password as sent by the client.</param>
    /// <param name="cancellationToken">Signals that the result is no longer needed.</param>
    /// <returns>The user, or null when the name or password is wrong.</returns>
    Task<IImapUser?> AuthenticateAsync(string userName, string password, CancellationToken cancellationToken);
}
