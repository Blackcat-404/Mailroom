using System.Net;
using System.Net.Sockets;
using System.Text;
using Mailroom.Testing;

namespace Mailroom.Imap.Tests;

public class ImapSessionTests
{
    private class FakeAuthenticator : IImapAuthenticator
    {
        public int Calls { get; private set; }

        public Task<IImapUser?> AuthenticateAsync(string userName, string password, CancellationToken cancellationToken)
        {
            Calls++;
            return (userName, password) switch
            {
                ("bob", "secret") or ("bob", "пароль") => Task.FromResult<IImapUser?>(new InMemoryUser("bob")),
                // IOException on purpose: it must not be mistaken for a broken client connection.
                ("broken", _) => throw new IOException("database is down"),
                _ => Task.FromResult<IImapUser?>(null),
            };
        }
    }

    private class BrokenStore : IMailStore
    {
        public Task<MailboxSnapshot?> OpenAsync(IImapUser user, string mailbox, CancellationToken cancellationToken) =>
            throw new IOException("disk is gone");
    }

    private readonly FakeAuthenticator _authenticator = new();
    private readonly InMemoryMailStore _store = new(uidValidity: 42);

    // Runs a session over a loopback connection: sends the input, closes the sending side
    // and returns everything the server answered after the greeting.
    private async Task<string[]> TalkAsync(string input, IMailStore? store = null)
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

        await new ImapSession(server.GetStream(), _authenticator, store ?? _store).RunAsync();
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

    [Fact]
    public async Task Select_DescribesTheMailbox()
    {
        _store.AddMessage("bob", "INBOX", [], @"\Seen");
        _store.AddMessage("bob", "INBOX", []);
        _store.AddMessage("bob", "INBOX", []);
        _store.AddMessage("alice", "INBOX", []);   // someone else's mail must not be counted

        string[] answers = await TalkAsync("a1 LOGIN bob secret\r\na2 SELECT inbox\r\n");

        Assert.Equal(
        [
            @"* FLAGS (\Answered \Flagged \Deleted \Seen \Draft)",
            @"* OK [PERMANENTFLAGS (\Answered \Flagged \Deleted \Seen \Draft)] Flags permitted",
            "* 3 EXISTS",
            "* 0 RECENT",
            "* OK [UNSEEN 2] First unseen message",
            "* OK [UIDVALIDITY 42] UIDs valid",
            "* OK [UIDNEXT 4] Predicted next UID",
            "a2 OK [READ-WRITE] SELECT completed",
        ], answers[1..]);
    }

    [Theory]
    [InlineData(false)]   // empty mailbox
    [InlineData(true)]    // everything is seen
    public async Task Select_OmitsUnseen_WhenThereIsNothingUnseen(bool withSeenMessage)
    {
        if (withSeenMessage)
            _store.AddMessage("bob", "INBOX", [], @"\seen");

        string[] answers = await TalkAsync("a1 LOGIN bob secret\r\na2 SELECT INBOX\r\n");

        Assert.DoesNotContain(answers, line => line.Contains("UNSEEN"));
        Assert.Equal("a2 OK [READ-WRITE] SELECT completed", answers[^1]);
    }

    [Fact]
    public async Task Select_IsBad_BeforeLogin()
    {
        Assert.Equal(["a1 BAD Log in first"], await TalkAsync("a1 SELECT INBOX\r\n"));
    }

    [Fact]
    public async Task Select_OpensMailboxWithUtf8Name()
    {
        _store.AddMailbox("bob", "Архив");
        string[] answers = await TalkAsync("a1 LOGIN bob secret\r\na2 SELECT \"Архив\"\r\n");
        Assert.Equal("a2 OK [READ-WRITE] SELECT completed", answers[^1]);
    }

    [Fact]
    public async Task Select_ClosesPreviousMailbox_EvenWhenItFails()
    {
        string[] answers = await TalkAsync(
            "a1 LOGIN bob secret\r\na2 SELECT INBOX\r\na3 SELECT Nope\r\na4 SELECT Nope\r\n");

        // CLOSED only once: after a3 nothing is selected any more.
        Assert.Equal(
        [
            "a2 OK [READ-WRITE] SELECT completed",
            "* OK [CLOSED] Previous mailbox closed",
            "a3 NO [NONEXISTENT] No such mailbox",
            "a4 NO [NONEXISTENT] No such mailbox",
        ], answers[^4..]);
    }

    [Fact]
    public async Task Select_ReportsUnavailable_AndSessionSurvives_WhenStoreThrows()
    {
        string[] answers = await TalkAsync(
            "a1 LOGIN bob secret\r\na2 SELECT INBOX\r\na3 NOOP\r\n", new BrokenStore());
        Assert.Equal(["a2 NO [UNAVAILABLE] Mailbox is temporarily unavailable", "a3 OK NOOP completed"], answers[1..]);
    }
}
