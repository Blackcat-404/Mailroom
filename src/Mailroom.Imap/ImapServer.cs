using System.Collections.Concurrent;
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
    /// <summary>
    /// Pause after a failed accept. When the process has run out of file descriptors, every attempt fails
    /// at once; without a pause the loop would eat a whole processor core until some connection closes.
    /// </summary>
    private static readonly TimeSpan AcceptRetryDelay = TimeSpan.FromMilliseconds(500);

    private readonly IImapAuthenticator _authenticator;
    private readonly IMailStore _store;
    private readonly ImapServerOptions _options;

    /// <summary>
    /// Creates a server; it starts listening in <see cref="RunAsync"/>.
    /// </summary>
    /// <param name="endPoint">Address and port to listen on. Port 0 lets the system choose a free one.</param>
    /// <param name="authenticator">Checks user names and passwords. Shared by all sessions.</param>
    /// <param name="store">Gives access to mail. Shared by all sessions.</param>
    /// <param name="options">Certificate and timeouts; null for the defaults.</param>
    public ImapServer(
        IPEndPoint endPoint, IImapAuthenticator authenticator, IMailStore store, ImapServerOptions? options = null)
    {
        EndPoint = endPoint;
        _authenticator = authenticator;
        _store = store;
        _options = options ?? new ImapServerOptions();
    }

    /// <summary>
    /// The address and port the server listens on. When port 0 was requested, the real port is here
    /// as soon as the call to <see cref="RunAsync"/> has returned its task; there is no need to await it.
    /// </summary>
    public IPEndPoint EndPoint { get; private set; }

    /// <summary>
    /// Listens for connections until it is told to stop. Then says goodbye to the clients and completes normally.
    /// </summary>
    /// <param name="cancellationToken">Stops the server.</param>
    /// <exception cref="SocketException">The address cannot be used, e.g. the port is taken.</exception>
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        using var listener = new TcpListener(EndPoint);
        listener.Start();
        EndPoint = (IPEndPoint)listener.LocalEndpoint;

        // Needed only for stopping: whom to wait for and which connections to cut.
        var sessions = new ConcurrentDictionary<Task, TcpClient>();
        var freeSlots = new SemaphoreSlim(_options.MaxConnections);

        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                await freeSlots.WaitAsync(cancellationToken);
                client = await listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException ex)
            {
                freeSlots.Release();
                // One connection could not be accepted. The others are served as before, and the next attempt may succeed.
                _options.OnError("Cannot accept a connection", ex);
                await Task.Delay(AcceptRetryDelay, CancellationToken.None);
                continue;
            }

            // Not awaited: the loop must go back to accepting while this client is served.
            Task session = HandleClientAsync(client, cancellationToken);
            sessions[session] = client;
            _ = session.ContinueWith(ended =>
            {
                sessions.TryRemove(ended, out _);
                freeSlots.Release();
            }, TaskScheduler.Default);
        }

        listener.Stop();
        await StopSessionsAsync(sessions);
    }

    /// <summary>
    /// Waits until the sessions have ended; they have been told to by the same token. Cuts off those that take too long.
    /// </summary>
    private async Task StopSessionsAsync(ConcurrentDictionary<Task, TcpClient> sessions)
    {
        Task allEnded = Task.WhenAll(sessions.Keys);
        if (await Task.WhenAny(allEnded, Task.Delay(_options.StopTimeout)) == allEnded)
            return;

        foreach (TcpClient client in sessions.Values)
            client.Dispose();
    }

    /// <summary>
    /// Serves one client until it leaves. Nobody looks at the result of this task, so an exception escaping it
    /// would be lost silently. This is the last place that can see it, hence the catch-all at the end.
    /// </summary>
    /// <param name="client">The accepted connection; closed when the session ends.</param>
    /// <param name="stopping">The server is stopping.</param>
    private async Task HandleClientAsync(TcpClient client, CancellationToken stopping)
    {
        using (client)
        {
            try
            {
                // Answers go out line by line. By default the system holds small packets back until the client
                // confirms the previous ones (Nagle's algorithm), which costs about 40 ms per answer.
                client.NoDelay = true;

                if (_options is { Certificate: not null, TlsMode: TlsMode.Implicit })
                    await RunOverTlsAsync(client.GetStream(), _options.Certificate, stopping);
                else
                    await CreateSession(client.GetStream(), _options.Certificate).RunAsync(stopping);
            }
            catch (Exception ex) when (ex is IOException or SocketException)
            {
                // The connection broke (reset, network failure). Expected for a server: nothing to do.
            }
            catch (Exception ex) when (ex is AuthenticationException or OperationCanceledException)
            {
                // The TLS handshake failed or took too long: a port scanner, a client without TLS,
                // or one that does not trust the certificate. There is no secure channel to answer over.
            }
            catch (ObjectDisposedException) when (stopping.IsCancellationRequested)
            {
                // StopSessionsAsync has cut the connection.
            }
            catch (Exception ex)
            {
                // Anything else is a bug in Mailroom. Report it with type and stack trace.
                _options.OnError("Session failed", ex);
            }
        }
    }

    /// <summary>
    /// Implicit TLS: the handshake comes first, the session runs on top of the encrypted stream.
    /// </summary>
    /// <param name="stream">The raw connection.</param>
    /// <param name="certificate">Proves to the client that this is the right server.</param>
    /// <param name="stopping">The server is stopping.</param>
    private async Task RunOverTlsAsync(Stream stream, X509Certificate2 certificate, CancellationToken stopping)
    {
        await using SslStream tls = await TlsHandshake.AcceptAsync(stream, certificate, stopping);
        await CreateSession(tls, startTlsCertificate: null).RunAsync(stopping);

        // Tells the client that the end is intended and the connection was not cut by someone in between.
        await tls.ShutdownAsync();
    }

    /// <summary>
    /// Creates a session with the timeouts from the options.
    /// </summary>
    private ImapSession CreateSession(Stream stream, X509Certificate2? startTlsCertificate) =>
        new(stream, _authenticator, _store, startTlsCertificate)
        {
            LoginTimeout = _options.LoginTimeout,
            InactivityTimeout = _options.InactivityTimeout,
            IdleKeepAlive = _options.IdleKeepAlive,
            OnError = _options.OnError,
        };
}
