using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Mailroom.Testing;

namespace Mailroom.Imap.Tests;

public class ImapServerTests
{
    private class BobOnly : IImapAuthenticator
    {
        public int Calls;

        public Task<IImapUser?> AuthenticateAsync(string userName, string password, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult<IImapUser?>(userName == "bob" ? new InMemoryUser("bob") : null);
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static X509Certificate2 CreateCertificate()
    {
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    // Starts a TLS server on a free port. It cannot be stopped yet and runs until the test process ends.
    private static IPEndPoint StartServer(X509Certificate2 certificate, TlsMode mode, IImapAuthenticator? authenticator = null)
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var endPoint = (IPEndPoint)probe.LocalEndpoint;
        probe.Stop();

        _ = new ImapServer(endPoint, authenticator ?? new BobOnly(), new InMemoryMailStore(), certificate, mode).RunAsync();
        return endPoint;
    }

    // Sends LOGIN and LOGOUT over TLS and returns everything the server answered until it closed the connection.
    private static async Task<string> TalkOverTlsAsync(IPEndPoint endPoint, X509Certificate2 expected)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(endPoint, Token);
        // Trust exactly the certificate the server was given.
        await using var tls = new SslStream(client.GetStream(), false,
            (_, actual, _, _) => actual!.GetCertHashString() == expected.GetCertHashString());
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "localhost" }, Token);

        await tls.WriteAsync("a1 LOGIN bob x\r\na2 LOGOUT\r\n"u8.ToArray(), Token);
        return await new StreamReader(tls, Encoding.Latin1).ReadToEndAsync(Token);
    }

    private const string ExpectedTalk =
        "* OK [CAPABILITY IMAP4rev1 IDLE] Mailroom ready\r\n" +
        "a1 OK LOGIN completed\r\n" +
        "* BYE Mailroom logging out\r\n" +
        "a2 OK LOGOUT completed\r\n";

    [Fact]
    public async Task Tls_CarriesTheWholeSession()
    {
        using X509Certificate2 certificate = CreateCertificate();
        Assert.Equal(ExpectedTalk, await TalkOverTlsAsync(StartServer(certificate, TlsMode.Implicit), certificate));
    }

    [Fact]
    public async Task Tls_ServerSurvivesFailedHandshakes_AndAnswersNothingInPlaintext()
    {
        using X509Certificate2 certificate = CreateCertificate();
        IPEndPoint endPoint = StartServer(certificate, TlsMode.Implicit);

        // A client without TLS: it must not get the greeting.
        using (var client = new TcpClient())
        {
            await client.ConnectAsync(endPoint, Token);
            NetworkStream stream = client.GetStream();
            await stream.WriteAsync("a1 CAPABILITY\r\n"u8.ToArray(), Token);
            string answer;
            try
            {
                answer = await new StreamReader(stream, Encoding.Latin1).ReadToEndAsync(Token);
            }
            catch (IOException)
            {
                answer = "";   // reset by the server
            }
            Assert.DoesNotContain("OK", answer);
        }

        // A client that does not trust the certificate.
        using (var client = new TcpClient())
        {
            await client.ConnectAsync(endPoint, Token);
            await using var tls = new SslStream(client.GetStream(), false, (_, _, _, _) => false);
            await Assert.ThrowsAsync<AuthenticationException>(() => tls.AuthenticateAsClientAsync("localhost"));
        }

        Assert.Equal(ExpectedTalk, await TalkOverTlsAsync(endPoint, certificate));
    }

    // Reads one line byte by byte, so nothing that belongs to the TLS handshake is taken from the stream.
    private static async Task<string> ReadLineAsync(Stream stream)
    {
        var line = new StringBuilder();
        var one = new byte[1];
        while (await stream.ReadAsync(one, Token) == 1 && one[0] != '\n')
            line.Append((char)one[0]);
        return line.ToString().TrimEnd('\r');
    }

    [Fact]
    public async Task StartTls_UpgradesTheSession_AndDropsInjectedCommands()
    {
        using X509Certificate2 certificate = CreateCertificate();
        using var client = new TcpClient();
        await client.ConnectAsync(StartServer(certificate, TlsMode.StartTls), Token);
        NetworkStream stream = client.GetStream();
        Assert.Equal("* OK [CAPABILITY IMAP4rev1 IDLE STARTTLS LOGINDISABLED] Mailroom ready", await ReadLineAsync(stream));

        // The second command arrives together with STARTTLS, before encryption: it must never be answered.
        await stream.WriteAsync("a1 STARTTLS\r\nevil NOOP\r\n"u8.ToArray(), Token);
        Assert.Equal("a1 OK Begin TLS negotiation now", await ReadLineAsync(stream));

        await using var tls = new SslStream(stream, false,
            (_, actual, _, _) => actual!.GetCertHashString() == certificate.GetCertHashString());
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "localhost" }, Token);
        await tls.WriteAsync("a2 CAPABILITY\r\na3 STARTTLS\r\na4 LOGIN bob {1}\r\nx\r\na5 LOGOUT\r\n"u8.ToArray(), Token);

        Assert.Equal(
            "* CAPABILITY IMAP4rev1 IDLE\r\n" +
            "a2 OK CAPABILITY completed\r\n" +
            "a3 BAD STARTTLS is not available\r\n" +
            "+ Ready for literal data\r\n" +
            "a4 OK LOGIN completed\r\n" +
            "* BYE Mailroom logging out\r\n" +
            "a5 OK LOGOUT completed\r\n",
            await new StreamReader(tls, Encoding.Latin1).ReadToEndAsync(Token));
    }

    [Fact]
    public async Task StartTls_LoginIsRefusedBeforeIt_WithoutCheckingThePassword()
    {
        using X509Certificate2 certificate = CreateCertificate();
        var authenticator = new BobOnly();
        using var client = new TcpClient();
        await client.ConnectAsync(StartServer(certificate, TlsMode.StartTls, authenticator), Token);
        NetworkStream stream = client.GetStream();
        await ReadLineAsync(stream);

        await stream.WriteAsync("a1 LOGIN bob x\r\na2 SELECT INBOX\r\n"u8.ToArray(), Token);
        Assert.Equal("a1 NO [PRIVACYREQUIRED] Use STARTTLS first", await ReadLineAsync(stream));
        Assert.Equal("a2 BAD Log in first", await ReadLineAsync(stream));
        Assert.Equal(0, authenticator.Calls);
    }

    [Fact]
    public async Task StartTls_IsBad_OverImplicitTls()
    {
        using X509Certificate2 certificate = CreateCertificate();
        using var client = new TcpClient();
        await client.ConnectAsync(StartServer(certificate, TlsMode.Implicit), Token);
        await using var tls = new SslStream(client.GetStream(), false, (_, _, _, _) => true);
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "localhost" }, Token);
        await ReadLineAsync(tls);
        await tls.WriteAsync("a1 STARTTLS\r\n"u8.ToArray(), Token);
        Assert.Equal("a1 BAD STARTTLS is not available", await ReadLineAsync(tls));
    }
}
