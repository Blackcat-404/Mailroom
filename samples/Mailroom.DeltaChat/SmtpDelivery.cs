using System.Buffers;
using Mailroom.Testing;
using SmtpServer;
using SmtpServer.Protocol;
using SmtpServer.Storage;

namespace Mailroom.DeltaChat;

/// <summary>
/// Puts messages received over SMTP into the store that Mailroom reads from.
/// </summary>
public class SmtpDelivery(InMemoryMailStore store) : MessageStore
{
    public override Task<SmtpResponse> SaveAsync(
        ISessionContext context, IMessageTransaction transaction, ReadOnlySequence<byte> buffer, CancellationToken cancellationToken)
    {
        // The recipients come from RCPT TO, not from the To header: it does not list blind copies.
        string[] recipients = [.. transaction.To.Select(to => $"{to.User}@{to.Host}".ToLowerInvariant()).Distinct()];
        if (recipients.Any(address => !address.EndsWith("@" + Accounts.Domain)))
            return Task.FromResult(SmtpResponse.MailboxUnavailable);

        byte[] message = buffer.ToArray();
        foreach (string address in recipients)
        {
            uint uid = store.AddMessage(address, "INBOX", message);
            Console.WriteLine($"SMTP {message.Length} bytes for {address}, UID {uid}");
        }
        return Task.FromResult(SmtpResponse.Ok);
    }
}
