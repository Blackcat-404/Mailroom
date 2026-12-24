using Mailroom.Imap;

// One hard-coded user. A real implementation would ask a database and compare password hashes.
public class SampleAuthenticator : IImapAuthenticator
{
    public Task<ImapUser?> AuthenticateAsync(string userName, string password, CancellationToken cancellationToken)
    {
        ImapUser? user = userName == "bob" && password == "secret" ? new ImapUser("bob") : null;
        return Task.FromResult(user);
    }
}
