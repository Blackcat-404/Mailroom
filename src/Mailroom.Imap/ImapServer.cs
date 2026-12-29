using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace Mailroom.Imap;

/// <summary>
/// Accepts client connections and runs an <see cref="ImapSession"/> for each of them.
/// </summary>
public class ImapServer
{
    private readonly IPEndPoint _endPoint;
    private readonly IImapAuthenticator _authenticator;
    private readonly IMailStore _store;
    private readonly X509Certificate2? _certificate;
    private readonly TlsMode _tlsMode;

    /// <summary>
    /// Creates a server; it starts listening in <see cref="RunAsync"/>.
    /// </summary>
    /// <param name="endPoint">Address and port to listen on.</param>
    /// <param name="authenticator">Checks user names and passwords. Shared by all sessions.</param>
    /// <param name="store">Gives access to mail. Shared by all sessions.</param>
    /// <param name="certificate">
    /// Certificate with its private key. Null means no encryption at all, passwords included: only for tests and local use.
    /// </param>
    /// <param name="tlsMode">When a connection switches to TLS. Has no effect without a certificate.</param>
    public ImapServer(
        IPEndPoint endPoint, IImapAuthenticator authenticator, IMailStore store,
        X509Certificate2? certificate = null, TlsMode tlsMode = TlsMode.Implicit)
    {
        _endPoint = endPoint;
        _authenticator = authenticator;
        _store = store;
        _certificate = certificate;
        _tlsMode = tlsMode;
    }

    /// <summary>
    /// Listens for connections. Never completes on its own.
    /// </summary>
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

    /// <summary>
    /// Serves one client until it leaves. Nobody awaits this task, so an exception escaping it would be
    /// lost silently. This is the last place that can see it, hence the catch-all at the end.
    /// </summary>
    /// <param name="client">The accepted connection; closed when the session ends.</param>
    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            // Answers go out line by line. By default the system holds small packets back until the client
            // confirms the previous ones (Nagle's algorithm), which costs about 40 ms per answer.
            client.NoDelay = true;

            try
            {
                if (_certificate is not null && _tlsMode == TlsMode.Implicit)
                    await RunOverTlsAsync(client.GetStream(), _certificate);
                else
                    await new ImapSession(client.GetStream(), _authenticator, _store, _certificate).RunAsync();
            }
            catch (IOException)
            {
                // The connection broke (reset, network failure). Expected for a server: nothing to do.
            }
            catch (Exception ex) when (ex is AuthenticationException or OperationCanceledException)
            {
                // The TLS handshake failed or took too long: a port scanner, a client without TLS,
                // or one that does not trust the certificate. There is no secure channel to answer over.
            }
            catch (Exception ex)
            {
                // Anything else is a bug in Mailroom. Report it with type and stack trace.
                Console.Error.WriteLine($"Session failed: {ex}");
            }
        }
    }

    /// <summary>
    /// Implicit TLS: the handshake comes first, the session runs on top of the encrypted stream.
    /// </summary>
    /// <param name="stream">The raw connection.</param>
    /// <param name="certificate">Proves to the client that this is the right server.</param>
    private async Task RunOverTlsAsync(Stream stream, X509Certificate2 certificate)
    {
        await using SslStream tls = await TlsHandshake.AcceptAsync(stream, certificate);
        await new ImapSession(tls, _authenticator, _store).RunAsync();

        // Tells the client that the end is intended and the connection was not cut by someone in between.
        await tls.ShutdownAsync();
    }
}
