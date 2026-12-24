using System.Net;
using System.Net.Sockets;

namespace Mailroom.Imap;

public class ImapServer
{
    private readonly IPEndPoint _endPoint;
    private readonly IImapAuthenticator _authenticator;
    private readonly IMailStore _store;

    public ImapServer(IPEndPoint endPoint, IImapAuthenticator authenticator, IMailStore store)
    {
        _endPoint = endPoint;
        _authenticator = authenticator;
        _store = store;
    }

    public async Task RunAsync()
    {
        var listener = new TcpListener(_endPoint);
        listener.Start();

        while (true)
        {
            TcpClient client = await listener.AcceptTcpClientAsync();
            // Not awaited: the loop must go back to accepting while this client is served.
            _ = HandleClientAsync(client);
        }
    }

    // Nobody awaits this task, so an exception escaping it would be lost silently.
    // This is the last place that can see it, hence the catch-all at the end.
    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                await new ImapSession(client.GetStream(), _authenticator, _store).RunAsync();
            }
            catch (IOException)
            {
                // The connection broke (reset, network failure). Expected for a server: nothing to do.
            }
            catch (Exception ex)
            {
                // Anything else is a bug in Mailroom. Report it with type and stack trace.
                Console.Error.WriteLine($"Session failed: {ex}");
            }
        }
    }
}
