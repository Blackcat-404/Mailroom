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

        public Task<ReadOnlyMemory<byte>?> ReadMessageAsync(
            IImapUser user, string mailbox, uint uidValidity, uint uid, CancellationToken cancellationToken) =>
            throw new IOException("disk is gone");

        public Task<IReadOnlyList<string>?> ChangeFlagsAsync(
            IImapUser user, string mailbox, uint uidValidity, uint uid,
            FlagChange change, IReadOnlyList<string> flags, CancellationToken cancellationToken) =>
            throw new IOException("disk is gone");

        public Task ExpungeAsync(IImapUser user, string mailbox, uint uidValidity, CancellationToken cancellationToken) =>
            throw new IOException("disk is gone");

        public Task<IAsyncDisposable> SubscribeAsync(
            IImapUser user, string mailbox, Action onChanged, CancellationToken cancellationToken) =>
            throw new IOException("disk is gone");
    }

    // Lists messages 5 and 9 although UIDNEXT is 20. Message 5 is already gone when it is read, message 9 fails.
    private class GapStore : IMailStore
    {
        public Task<MailboxSnapshot?> OpenAsync(IImapUser user, string mailbox, CancellationToken cancellationToken) =>
            Task.FromResult<MailboxSnapshot?>(new(mailbox, 1, 20, [new(5, 10, []), new(9, 10, [])]));

        public Task<ReadOnlyMemory<byte>?> ReadMessageAsync(
            IImapUser user, string mailbox, uint uidValidity, uint uid, CancellationToken cancellationToken) =>
            uid == 5 ? Task.FromResult<ReadOnlyMemory<byte>?>(null) : throw new IOException("disk is gone");

        public Task<IReadOnlyList<string>?> ChangeFlagsAsync(
            IImapUser user, string mailbox, uint uidValidity, uint uid,
            FlagChange change, IReadOnlyList<string> flags, CancellationToken cancellationToken) =>
            uid == 5 ? Task.FromResult<IReadOnlyList<string>?>(null) : throw new IOException("disk is gone");

        public Task ExpungeAsync(IImapUser user, string mailbox, uint uidValidity, CancellationToken cancellationToken) =>
            throw new IOException("disk is gone");

        public Task<IAsyncDisposable> SubscribeAsync(
            IImapUser user, string mailbox, Action onChanged, CancellationToken cancellationToken) =>
            throw new IOException("disk is gone");
    }

    private readonly FakeAuthenticator _authenticator = new();
    private readonly InMemoryMailStore _store = new(uidValidity: 42);

    // Runs a session over a loopback connection: sends the input, closes the sending side
    // and returns everything the server answered after the greeting.
    private async Task<string[]> TalkAsync(string input, IMailStore? store = null)
    {
        string output = await TalkRawAsync(input, store);
        return output.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)[1..];
    }

    // The same, but returns the whole output with one char per byte.
    private async Task<string> TalkRawAsync(string input, IMailStore? store = null)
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

        return await new StreamReader(stream, Encoding.Latin1).ReadToEndAsync(token);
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

    // Logs in, selects INBOX, sends the given commands (the first one is tagged a3) and returns the raw answers.
    private async Task<string> InInboxAsync(string command, IMailStore? store = null)
    {
        string output = await TalkRawAsync($"a1 LOGIN bob secret\r\na2 SELECT INBOX\r\na3 {command}\r\n", store);
        const string selected = "SELECT completed\r\n";
        return output[(output.IndexOf(selected, StringComparison.Ordinal) + selected.Length)..];
    }

    [Fact]
    public async Task UidFetch_AnswersOncePerMessage_AndCompletesOnce()
    {
        _store.AddMessage("bob", "INBOX", new byte[10], @"\Seen", @"\Flagged");
        _store.AddMessage("bob", "INBOX", new byte[20]);

        Assert.Equal(
            "* 1 FETCH (UID 1 FLAGS (\\Seen \\Flagged) RFC822.SIZE 10)\r\n" +
            "* 2 FETCH (UID 2 FLAGS () RFC822.SIZE 20)\r\n" +
            "a3 OK UID FETCH completed\r\n",
            await InInboxAsync("UID FETCH 1:* (FLAGS UID RFC822.SIZE)"));
    }

    [Theory]
    [InlineData("1,3", "1 3")]
    [InlineData("3,1,1:1", "1 3")]   // every message once, in mailbox order
    [InlineData("*", "3")]
    [InlineData("14:*", "3")]
    [InlineData("7", "")]
    public async Task UidFetch_ChecksEveryRange(string uids, string expected)
    {
        for (int i = 0; i < 3; i++)
            _store.AddMessage("bob", "INBOX", []);

        IEnumerable<string> lines = expected.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(uid => $"* {uid} FETCH (UID {uid})\r\n");
        Assert.Equal(string.Concat(lines) + "a3 OK UID FETCH completed\r\n", await InInboxAsync($"UID FETCH {uids} UID"));
    }

    [Fact]
    public async Task UidFetch_StarIsTheLargestExistingUid()
    {
        Assert.Equal("* 2 FETCH (UID 9)\r\na3 OK UID FETCH completed\r\n", await InInboxAsync("UID FETCH * UID", new GapStore()));
    }

    [Fact]
    public async Task UidFetch_ReturnsBodyByteForByte()
    {
        byte[] content = [.. "A: b\r\n\r\n"u8, 0xFF, 0x00, 0xD0, (byte)'\n'];
        _store.AddMessage("bob", "INBOX", content);

        Assert.Equal(
            $"* 1 FETCH (UID 1 FLAGS () BODY[] {{12}}\r\n{Encoding.Latin1.GetString(content)})\r\na3 OK UID FETCH completed\r\n",
            await InInboxAsync("UID FETCH 1 (FLAGS BODY.PEEK[])"));
    }

    [Fact]
    public async Task UidFetch_ReturnsRequestedHeaders()
    {
        _store.AddMessage("bob", "INBOX", "From: a\r\nSubject: x\r\n y\r\nDate: d\r\n\r\nDate: body"u8.ToArray());

        Assert.Equal(
            "* 1 FETCH (UID 1 BODY[HEADER.FIELDS (DATE subject \"X(\")] {27}\r\n" +
            "Subject: x\r\n y\r\nDate: d\r\n\r\n)\r\na3 OK UID FETCH completed\r\n",
            await InInboxAsync("UID FETCH 1 BODY.PEEK[HEADER.FIELDS (DATE subject \"X(\")]"));
    }

    [Fact]
    public async Task UidFetch_SaysNo_WhenMessageIsGone()
    {
        Assert.Equal("a3 NO [EXPUNGEISSUED] Some messages no longer exist\r\n",
            await InInboxAsync("UID FETCH 5 BODY.PEEK[]", new GapStore()));
    }

    [Fact]
    public async Task UidFetch_ReportsUnavailable_WhenStoreThrows()
    {
        Assert.Equal("a3 NO [UNAVAILABLE] Message is temporarily unavailable\r\n",
            await InInboxAsync("UID FETCH 9 BODY.PEEK[]", new GapStore()));
    }

    [Fact]
    public async Task UidFetch_IsBad_BeforeLoginAndBeforeSelect()
    {
        string[] answers = await TalkAsync("a1 UID FETCH 1 UID\r\na2 LOGIN bob secret\r\na3 UID FETCH 1 UID\r\n");
        Assert.Equal(["a1 BAD Log in first", "a2 OK LOGIN completed", "a3 BAD Select mailbox first"], answers);
    }

    [Theory]
    [InlineData("bob", 42, 1, true)]
    [InlineData("alice", 42, 1, false)]   // someone else's mailbox
    [InlineData("bob", 41, 1, false)]     // UIDVALIDITY has changed
    [InlineData("bob", 42, 2, false)]     // no such message
    public async Task Store_ReturnsNull_WhenThereIsNoSuchMessage(string user, uint uidValidity, uint uid, bool found)
    {
        _store.AddMessage("bob", "INBOX", "hi"u8.ToArray());
        ReadOnlyMemory<byte>? content = await _store.ReadMessageAsync(
            new InMemoryUser(user), "INBOX", uidValidity, uid, TestContext.Current.CancellationToken);
        Assert.Equal(found, content.HasValue);
    }

    [Fact]
    public async Task UidFetch_BodyWithoutPeek_MarksMessageSeen()
    {
        _store.AddMessage("bob", "INBOX", "hi"u8.ToArray(), @"\Flagged");

        // The change is reported once, and it stays in the store: a new session sees it too.
        Assert.Equal(
            "* 1 FETCH (UID 1 BODY[] {2}\r\nhi FLAGS (\\Flagged \\Seen))\r\na3 OK UID FETCH completed\r\n" +
            "* 1 FETCH (UID 1 BODY[] {2}\r\nhi)\r\na4 OK UID FETCH completed\r\n",
            await InInboxAsync("UID FETCH 1 BODY[]\r\na4 UID FETCH 1 BODY[]"));
        Assert.Equal("* 1 FETCH (UID 1 FLAGS (\\Flagged \\Seen))\r\na3 OK UID FETCH completed\r\n",
            await InInboxAsync("UID FETCH 1 FLAGS"));
    }

    [Fact]
    public async Task UidFetch_BodyWithoutPeek_ReportsNewFlagsOnce_WhenFlagsAreRequested()
    {
        _store.AddMessage("bob", "INBOX", "hi"u8.ToArray());
        Assert.Equal("* 1 FETCH (UID 1 FLAGS (\\Seen) BODY[] {2}\r\nhi)\r\na3 OK UID FETCH completed\r\n",
            await InInboxAsync("UID FETCH 1 (FLAGS BODY[])"));
    }

    [Fact]
    public async Task UidFetch_Peek_DoesNotMarkMessageSeen()
    {
        _store.AddMessage("bob", "INBOX", "hi"u8.ToArray());
        string answer = await InInboxAsync("UID FETCH 1 BODY.PEEK[]\r\na4 UID FETCH 1 FLAGS");
        Assert.EndsWith("* 1 FETCH (UID 1 FLAGS ())\r\na4 OK UID FETCH completed\r\n", answer);
    }

    [Theory]
    [InlineData(@"+FLAGS (\seen)", @"\Flagged \Seen")]
    [InlineData(@"+FLAGS (\FLAGGED)", @"\Flagged")]              // already there
    [InlineData(@"-FLAGS (\flagged \Seen)", "")]
    [InlineData(@"FLAGS (\Draft \draft)", @"\Draft")]
    [InlineData("FLAGS ()", "")]
    [InlineData(@"+FLAGS ($Junk \Recent)", @"\Flagged")]         // unsupported flags are ignored
    public async Task UidStore_ChangesFlags_InStoreAndInSession(string arguments, string expected)
    {
        _store.AddMessage("bob", "INBOX", [], @"\Flagged");
        string flags = $"* 1 FETCH (UID 1 FLAGS ({expected}))\r\n";

        Assert.Equal(
            $"{flags}a3 OK UID STORE completed\r\n{flags}a4 OK UID FETCH completed\r\n",
            await InInboxAsync($"UID STORE 1 {arguments}\r\na4 UID FETCH 1 FLAGS"));
        Assert.Equal($"{flags}a3 OK UID FETCH completed\r\n", await InInboxAsync("UID FETCH 1 FLAGS"));
    }

    [Fact]
    public async Task UidStore_Silent_ChangesFlagsWithoutReportingThem()
    {
        _store.AddMessage("bob", "INBOX", []);
        Assert.Equal(
            "a3 OK UID STORE completed\r\n* 1 FETCH (UID 1 FLAGS (\\Seen))\r\na4 OK UID FETCH completed\r\n",
            await InInboxAsync("UID STORE 1 +FLAGS.SILENT (\\Seen)\r\na4 UID FETCH 1 FLAGS"));
    }

    [Theory]
    [InlineData("5 +FLAGS", "NO [EXPUNGEISSUED] Some messages no longer exist")]
    [InlineData("5 +FLAGS.SILENT", "OK UID STORE completed")]   // RFC 2180 #4.2.1
    [InlineData("9 +FLAGS", "NO [UNAVAILABLE] Flags cannot be changed now")]
    [InlineData("7 +FLAGS", "OK UID STORE completed")]          // never existed: skipped silently
    public async Task UidStore_ReportsProblems(string arguments, string expected)
    {
        Assert.Equal($"a3 {expected}\r\n", await InInboxAsync($"UID STORE {arguments} (\\Seen)", new GapStore()));
    }

    [Fact]
    public async Task Close_RemovesDeletedMessages_AndNeverReusesTheirUids()
    {
        for (int i = 0; i < 3; i++)
            _store.AddMessage("bob", "INBOX", []);

        Assert.Equal(
            "a3 OK UID STORE completed\r\na4 OK CLOSE completed\r\na5 BAD Select mailbox first\r\n",
            await InInboxAsync("UID STORE 2:3 +FLAGS.SILENT (\\Deleted)\r\na4 CLOSE\r\na5 UID FETCH 1 UID"));

        Assert.Equal(4u, _store.AddMessage("bob", "INBOX", []));
        Assert.Equal("* 1 FETCH (UID 1)\r\n* 2 FETCH (UID 4)\r\na3 OK UID FETCH completed\r\n",
            await InInboxAsync("UID FETCH 1:* UID"));
    }

    [Fact]
    public async Task Select_AnotherMailbox_DoesNotRemoveDeletedMessages()
    {
        _store.AddMessage("bob", "INBOX", [], @"\Deleted");
        await InInboxAsync("SELECT INBOX");
        Assert.StartsWith("* 1 FETCH (UID 1)", await InInboxAsync("UID FETCH 1 UID"));
    }

    [Fact]
    public async Task Close_StillCloses_WhenStoreThrows()
    {
        Assert.Equal(
            "* NO [UNAVAILABLE] Deleted messages could not be removed now\r\na3 OK CLOSE completed\r\na4 BAD Select mailbox first\r\n",
            await InInboxAsync("CLOSE\r\na4 CLOSE", new GapStore()));
    }

    [Fact]
    public async Task Store_KeepsBothChanges_AndDoesNotTouchOldSnapshots()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var bob = new InMemoryUser("bob");
        _store.AddMessage("bob", "INBOX", []);
        MailboxSnapshot before = (await _store.OpenAsync(bob, "INBOX", token))!;

        // Two devices that both saw the message without flags.
        await _store.ChangeFlagsAsync(bob, "INBOX", 42, 1, FlagChange.Add, [@"\Seen"], token);
        IReadOnlyList<string>? flags = await _store.ChangeFlagsAsync(bob, "INBOX", 42, 1, FlagChange.Add, [@"\Flagged"], token);

        Assert.Equal([@"\Seen", @"\Flagged"], flags);
        Assert.Empty(before.Messages[0].Flags);
        Assert.Null(await _store.ChangeFlagsAsync(bob, "INBOX", 41, 1, FlagChange.Add, [@"\Draft"], token));
    }
}
