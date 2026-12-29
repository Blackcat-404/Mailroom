using System.Security.Cryptography.X509Certificates;

namespace Mailroom.Imap;

/// <summary>
/// Settings of <see cref="ImapServer"/>. The defaults suit most servers, except that there is no certificate.
/// </summary>
public class ImapServerOptions
{
    /// <summary>
    /// Creates the default settings.
    /// </summary>
    public ImapServerOptions()
    {
        // Opened here and not when the first error comes: that error may be "too many open files",
        // and then Console.Error itself can no longer be opened.
        TextWriter standardError = Console.Error;
        OnError = (message, exception) => standardError.WriteLine($"{message}: {exception}");
    }

    /// <summary>
    /// Certificate with its private key. Null means no encryption at all, passwords included: only for tests and local use.
    /// </summary>
    public X509Certificate2? Certificate { get; init; }

    /// <summary>
    /// When a connection switches to TLS. Has no effect without a <see cref="Certificate"/>.
    /// </summary>
    public TlsMode TlsMode { get; init; } = TlsMode.Implicit;

    /// <summary>
    /// How many clients may be connected at once. Further ones wait until somebody leaves.
    /// Keep it well below the process's limit of open files (ulimit -n): every connection takes one,
    /// and .NET itself may crash when there are none left.
    /// </summary>
    public int MaxConnections { get; init; } = 10_000;

    /// <summary>
    /// How long a client that has not logged in may take for its next command.
    /// Short, because anyone on the internet can open such connections.
    /// </summary>
    public TimeSpan LoginTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How long a logged-in client may take for its next command. RFC 9051 #5.4 requires at least 30 minutes.
    /// Does not apply during IDLE, where silence is normal.
    /// </summary>
    public TimeSpan InactivityTimeout { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// How often an idling client hears "* OK Still here". Delta Chat gives up after 5 minutes of silence,
    /// and routers forget quiet connections. It is also how the server notices that the client is gone.
    /// </summary>
    public TimeSpan IdleKeepAlive { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How long a stopping server waits for clients to be told and running commands to finish.
    /// Connections still open after that are cut.
    /// </summary>
    public TimeSpan StopTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Receives errors that the client is not told about: exceptions from the authenticator and the store,
    /// connections that could not be accepted, bugs in Mailroom. By default they go to the standard error stream.
    /// Several sessions may call it at once; it must not throw.
    /// </summary>
    public Action<string, Exception> OnError { get; init; }
}
