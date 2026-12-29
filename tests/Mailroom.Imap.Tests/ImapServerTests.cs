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
        public Task<IImapUser?> AuthenticateAsync(string userName, string password, CancellationToken cancellationToken) =>
            Task.FromResult<IImapUser?>(userName == "bob" ? new InMemoryUser("bob") : null);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static X509Certificate2 CreateCertificate()
    {
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    // Starts a TLS server on a free port. It cannot be stopped yet and runs until the test process ends.
    private static IPEndPoint StartTlsServer(X509Certificate2 certificate)
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var endPoint = (IPEndPoint)probe.LocalEndpoint;
        probe.Stop();

        _ = new ImapServer(endPoint, new BobOnly(), new InMemoryMailStore(), certificate).RunAsync();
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
        Assert.Equal(ExpectedTalk, await TalkOverTlsAsync(StartTlsServer(certificate), certificate));
    }

    [Fact]
    public async Task Tls_ServerSurvivesFailedHandshakes_AndAnswersNothingInPlaintext()
    {
        using X509Certificate2 certificate = CreateCertificate();
        IPEndPoint endPoint = StartTlsServer(certificate);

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
}
