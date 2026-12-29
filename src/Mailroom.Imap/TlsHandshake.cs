using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace Mailroom.Imap;

/// <summary>
/// The server side of the TLS handshake; the same for implicit TLS and STARTTLS.
/// </summary>
internal static class TlsHandshake
{
    /// <summary>
    /// How long a client may take. Without a limit a silent client would hold its connection forever.
    /// </summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Encrypts a connection.
    /// </summary>
    /// <param name="stream">The raw connection.</param>
    /// <param name="certificate">Proves to the client that this is the right server. Must have its private key.</param>
    /// <param name="stopping">The server is stopping: give up.</param>
    /// <returns>The encrypted stream. Disposing it also closes the raw one.</returns>
    /// <exception cref="AuthenticationException">The handshake failed.</exception>
    /// <exception cref="OperationCanceledException">The handshake took too long, or the server is stopping.</exception>
    public static async Task<SslStream> AcceptAsync(Stream stream, X509Certificate2 certificate, CancellationToken stopping)
    {
        var tls = new SslStream(stream);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            timeout.CancelAfter(Timeout);
            // Protocol versions are left to the operating system, as Microsoft recommends.
            var options = new SslServerAuthenticationOptions { ServerCertificate = certificate };
            await tls.AuthenticateAsServerAsync(options, timeout.Token);
            return tls;
        }
        catch
        {
            await tls.DisposeAsync();
            throw;
        }
    }
}
