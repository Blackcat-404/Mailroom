using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Mailroom.Imap.Tests;

public class ImapSessionTests
{
    private class FakeAuthenticator : IImapAuthenticator
    {
        public int Calls { get; private set; }

        public Task<ImapUser?> AuthenticateAsync(string userName, string password, CancellationToken cancellationToken)
        {
            Calls++;
            return (userName, password) switch
            {
                ("bob", "secret") or ("bob", "пароль") => Task.FromResult<ImapUser?>(new ImapUser("bob")),
                // IOException on purpose: it must not be mistaken for a broken client connection.
                ("broken", _) => throw new IOException("database is down"),
                _ => Task.FromResult<ImapUser?>(null),
            };
        }
    }

    private readonly FakeAuthenticator _authenticator = new();

    // Runs a session over a loopback connection: sends the input, closes the sending side
    // and returns everything the server answered after the greeting.
    private async Task<string[]> TalkAsync(string input)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, token);
        using TcpClient server = await listener.AcceptTcpClientAsync(token);

        NetworkStream stream = client.GetStream();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(input), token);
        client.Client.Shutdown(SocketShutdown.Send);

        await new ImapSession(server.GetStream(), _authenticator).RunAsync();
        server.Close();

        string output = await new StreamReader(stream).ReadToEndAsync(token);
        return output.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)[1..];
    }

    [Fact]
    public async Task Login_Succeeds()
    {
        Assert.Equal(["a1 OK LOGIN completed"], await TalkAsync("a1 LOGIN bob secret\r\n"));
    }

    [Fact]
    public async Task Login_PassesUtf8CredentialsUndamaged()
    {
        Assert.Equal(["a1 OK LOGIN completed"], await TalkAsync("a1 LOGIN bob \"пароль\"\r\n"));
    }

    [Theory]
    [InlineData("a1 LOGIN bob wrong\r\n")]
    [InlineData("a1 LOGIN nobody secret\r\n")]
    public async Task Login_IsRefused_WhenCredentialsAreWrong(string input)
    {
        Assert.Equal(["a1 NO [AUTHENTICATIONFAILED] Authentication failed"], await TalkAsync(input));
    }

    [Fact]
    public async Task Login_CanBeRetried_AfterRefusal()
    {
        string[] answers = await TalkAsync("a1 LOGIN bob wrong\r\na2 LOGIN bob secret\r\n");
        Assert.Equal(["a1 NO [AUTHENTICATIONFAILED] Authentication failed", "a2 OK LOGIN completed"], answers);
    }

    [Fact]
    public async Task Login_ReportsUnavailable_AndSessionSurvives_WhenAuthenticatorThrows()
    {
        string[] answers = await TalkAsync("a1 LOGIN broken x\r\na2 LOGIN bob secret\r\n");
        // The exception text is for the server log and must not reach the client.
        Assert.Equal(["a1 NO [UNAVAILABLE] Authentication is temporarily unavailable", "a2 OK LOGIN completed"], answers);
    }

    [Fact]
    public async Task Login_IsBad_WhenAlreadyLoggedIn()
    {
        string[] answers = await TalkAsync("a1 LOGIN bob secret\r\na2 LOGIN bob secret\r\n");
        Assert.Equal(["a1 OK LOGIN completed", "a2 BAD Already logged in"], answers);
        Assert.Equal(1, _authenticator.Calls);
    }
}
