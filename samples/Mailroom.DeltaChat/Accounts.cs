using Mailroom.Imap;
using Mailroom.Testing;
using SmtpServer;
using SmtpServer.Authentication;

namespace Mailroom.DeltaChat;

/// <summary>
/// The same accounts for IMAP and SMTP: any address @mailroom.test with the password "secret".
/// </summary>
public class Accounts : UserAuthenticator, IImapAuthenticator
{
    public const string Domain = "mailroom.test";

    public Task<IImapUser?> AuthenticateAsync(string userName, string password, CancellationToken cancellationToken) =>
        Task.FromResult<IImapUser?>(IsValid(userName, password) ? new InMemoryUser(userName.ToLowerInvariant()) : null);

    public override Task<bool> AuthenticateAsync(
        ISessionContext context, string user, string password, CancellationToken cancellationToken) =>
        Task.FromResult(IsValid(user, password));

    private static bool IsValid(string address, string password) =>
        address.EndsWith("@" + Domain, StringComparison.OrdinalIgnoreCase) && password == "secret";
}
