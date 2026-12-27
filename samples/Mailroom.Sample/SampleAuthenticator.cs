using Mailroom.Imap;
using Mailroom.Testing;

// One hard-coded user. A real implementation would ask a database and compare password hashes.
public class SampleAuthenticator : IImapAuthenticator
{
    public Task<IImapUser?> AuthenticateAsync(string userName, string password, CancellationToken cancellationToken)
    {
        IImapUser? user = userName == "bob" && password == "secret" ? new InMemoryUser("bob") : null;
        return Task.FromResult(user);
    }
}
