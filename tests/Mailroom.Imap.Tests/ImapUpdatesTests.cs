using System.Net;
using System.Net.Sockets;
using System.Text;
using Mailroom.Testing;

namespace Mailroom.Imap.Tests;

// NOOP and IDLE: how a client learns about changes made by others.
public class ImapUpdatesTests
{
    private class BobOnly : IImapAuthenticator
    {
        public Task<IImapUser?> AuthenticateAsync(string userName, string password, CancellationToken cancellationToken) =>
            Task.FromResult<IImapUser?>(userName == "bob" ? new InMemoryUser("bob") : null);
    }

    // Passes everything to another store, which can be swapped, and can be told to fail.
    private class TestStore : IMailStore
    {
        public InMemoryMailStore Inner { get; set; } = new(uidValidity: 42);
        public bool OpenFails { get; set; }
        public bool SubscribeFails { get; set; }
        public int Subscribers;

        public Task<MailboxSnapshot?> OpenAsync(IImapUser user, string mailbox, CancellationToken cancellationToken) =>
            OpenFails ? throw new IOException("disk is gone") : Inner.OpenAsync(user, mailbox, cancellationToken);

        public Task<ReadOnlyMemory<byte>?> ReadMessageAsync(
            IImapUser user, string mailbox, uint uidValidity, uint uid, CancellationToken cancellationToken) =>
            Inner.ReadMessageAsync(user, mailbox, uidValidity, uid, cancellationToken);

        public Task<IReadOnlyList<string>?> ChangeFlagsAsync(
            IImapUser user, string mailbox, uint uidValidity, uint uid,
            FlagChange change, IReadOnlyList<string> flags, CancellationToken cancellationToken) =>
            Inner.ChangeFlagsAsync(user, mailbox, uidValidity, uid, change, flags, cancellationToken);

        public Task ExpungeAsync(IImapUser user, string mailbox, uint uidValidity, CancellationToken cancellationToken) =>
            Inner.ExpungeAsync(user, mailbox, uidValidity, cancellationToken);

        public async Task<IAsyncDisposable> SubscribeAsync(
            IImapUser user, string mailbox, Action onChanged, CancellationToken cancellationToken)
        {
            if (SubscribeFails)
                throw new IOException("disk is gone");
            IAsyncDisposable inner = await Inner.SubscribeAsync(user, mailbox, onChanged, cancellationToken);
            Interlocked.Increment(ref Subscribers);
            return new Counted(this, inner);
        }

        private class Counted(TestStore store, IAsyncDisposable inner) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                Interlocked.Decrement(ref store.Subscribers);
                return inner.DisposeAsync();
            }
        }
    }

    // A client that talks to a session line by line. A missing answer fails the test instead of hanging it.
    private sealed class Client : IDisposable
    {
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

        private readonly TcpClient _client;
        private readonly TcpClient _server;
        private readonly StreamReader _reader;

        public Task Session { get; }

        private Client(TcpClient client, TcpClient server, IMailStore store, TimeSpan keepAlive)
        {
            _client = client;
            _server = server;
            _server.NoDelay = true;   // as ImapServer does
            _reader = new StreamReader(client.GetStream());
            Session = new ImapSession(server.GetStream(), new BobOnly(), store) { IdleKeepAlive = keepAlive }.RunAsync();
        }

        public static async Task<Client> ConnectAsync(IMailStore store, TimeSpan? keepAlive = null)
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var client = new TcpClient();
            await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
            var result = new Client(client, await listener.AcceptTcpClientAsync(), store, keepAlive ?? TimeSpan.FromMinutes(1));
            await result.ReadAsync();   // greeting
            return result;
        }

        // Connects, logs in and selects INBOX.
        public static async Task<Client> OpenInboxAsync(IMailStore store, TimeSpan? keepAlive = null)
        {
            Client client = await ConnectAsync(store, keepAlive);
            await client.SendAsync("s1 LOGIN bob x\r\ns2 SELECT INBOX\r\n");
            while (!(await client.ReadAsync())!.StartsWith("s2 ")) { }
            return client;
        }

        public Task SendAsync(string text) =>
            _client.GetStream().WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask();

        public Task<string?> ReadAsync() => _reader.ReadLineAsync().WaitAsync(Patience);

        public async Task ExpectAsync(params string?[] lines)
        {
            foreach (string? line in lines)
                Assert.Equal(line, await ReadAsync());
        }

        public Task SessionEndsAsync() => Session.WaitAsync(Patience);

        public void HangUp() => _client.Client.Shutdown(SocketShutdown.Send);

        public void Dispose()
        {
            _client.Dispose();
            _server.Dispose();
        }
    }

    private static readonly InMemoryUser Bob = new("bob");
    private readonly TestStore _store = new();

    private void Add(params string[] flags) => _store.Inner.AddMessage("bob", "INBOX", [], flags);

    private Task ChangeFlagsAsync(uint uid, FlagChange change, params string[] flags) =>
        _store.ChangeFlagsAsync(Bob, "INBOX", 42, uid, change, flags, CancellationToken.None);

    private Task ExpungeAsync() => _store.ExpungeAsync(Bob, "INBOX", 42, CancellationToken.None);

    [Fact]
    public async Task Idle_ReportsEveryKindOfChangeAtOnce()
    {
        Add(@"\Deleted");
        Add();
        Add(@"\Deleted");
        using Client client = await Client.OpenInboxAsync(_store);
        await client.SendAsync("a1 IDLE\r\n");
        await client.ExpectAsync("+ idling");

        Add();
        await client.ExpectAsync("* 4 EXISTS");
        await ChangeFlagsAsync(2, FlagChange.Add, @"\Seen");
        await client.ExpectAsync(@"* 2 FETCH (UID 2 FLAGS (\Seen))");
        await ExpungeAsync();
        await client.ExpectAsync("* 3 EXPUNGE", "* 1 EXPUNGE");

        await client.SendAsync("DONE\r\na2 UID FETCH 1:* UID\r\n");
        await client.ExpectAsync(
            "a1 OK IDLE completed", "* 1 FETCH (UID 2)", "* 2 FETCH (UID 4)", "a2 OK UID FETCH completed");
    }

    [Fact]
    public async Task Idle_ReportsChangesMadeBeforeItStarted()
    {
        using Client client = await Client.OpenInboxAsync(_store);
        Add();
        await client.SendAsync("a1 IDLE\r\n");
        await client.ExpectAsync("+ idling", "* 1 EXISTS");
    }

    [Fact]
    public async Task Idle_ReportsChangesMadeByAnotherSession()
    {
        Add();
        using Client laptop = await Client.OpenInboxAsync(_store);
        using Client phone = await Client.OpenInboxAsync(_store);
        await laptop.SendAsync("a1 IDLE\r\n");
        await laptop.ExpectAsync("+ idling");

        await phone.SendAsync("b1 UID STORE 1 +FLAGS (\\Deleted)\r\n");
        await laptop.ExpectAsync(@"* 1 FETCH (UID 1 FLAGS (\Deleted))");
        await phone.SendAsync("b2 CLOSE\r\n");
        await laptop.ExpectAsync("* 1 EXPUNGE");
    }

    [Fact]
    public async Task Idle_LosesNothing_WhenManyMessagesArriveAtOnce()
    {
        using Client client = await Client.OpenInboxAsync(_store);
        await client.SendAsync("a1 IDLE\r\n");
        await client.ExpectAsync("+ idling");

        Parallel.For(0, 500, _ => Add());

        // Several messages may share one EXISTS, but the last one must show all of them.
        string? line;
        do
        {
            line = await client.ReadAsync();
            Assert.Matches(@"^\* \d+ EXISTS$", line);
        }
        while (line != "* 500 EXISTS");
    }

    [Theory]
    [InlineData("done\r\n", "a1 OK IDLE completed")]
    [InlineData("a2 NOOP\r\n", "a1 BAD Expected DONE")]
    [InlineData("x {5}\r\n", "a1 BAD Expected DONE")]   // not a literal: no "+" is sent
    public async Task Idle_EndsWithAnyLine_AndSessionGoesOn(string line, string expected)
    {
        using Client client = await Client.OpenInboxAsync(_store);
        await client.SendAsync($"a1 IDLE\r\n{line}a3 NOOP\r\n");
        await client.ExpectAsync("+ idling", expected, "a3 OK NOOP completed");
        Assert.Equal(0, _store.Subscribers);
    }

    [Fact]
    public async Task Idle_NeedsLogin_ButNoMailbox()
    {
        using Client client = await Client.ConnectAsync(_store);
        await client.SendAsync("a1 IDLE\r\na2 LOGIN bob x\r\na3 IDLE\r\nDONE\r\n");
        await client.ExpectAsync("a1 BAD Log in first", "a2 OK LOGIN completed", "+ idling", "a3 OK IDLE completed");
    }

    [Fact]
    public async Task Idle_SendsKeepAlive_AndRetriesFailedStore()
    {
        using Client client = await Client.OpenInboxAsync(_store, TimeSpan.FromMilliseconds(50));
        _store.OpenFails = true;
        Add();
        await client.SendAsync("a1 IDLE\r\n");
        await client.ExpectAsync("+ idling", "* OK Still here", "* OK Still here");

        _store.OpenFails = false;
        string? line;
        while ((line = await client.ReadAsync()) == "* OK Still here") { }
        Assert.Equal("* 1 EXISTS", line);
    }

    [Fact]
    public async Task Idle_EndsAndUnsubscribes_WhenClientDisappears()
    {
        using Client client = await Client.OpenInboxAsync(_store);
        await client.SendAsync("a1 IDLE\r\n");
        await client.ExpectAsync("+ idling");
        Assert.Equal(1, _store.Subscribers);

        client.HangUp();
        await client.SessionEndsAsync();
        Assert.Equal(0, _store.Subscribers);
    }

    [Fact]
    public async Task Idle_ClosesConnection_WhenLineIsTooLong()
    {
        using Client client = await Client.OpenInboxAsync(_store);
        await client.SendAsync("a1 IDLE\r\n" + new string('x', 65537));
        await client.ExpectAsync("+ idling", "* BAD Command line exceeds 65536 bytes", "* BYE Closing connection");
        await client.SessionEndsAsync();
    }

    [Fact]
    public async Task Idle_IsRefused_WhenStoreCannotSubscribe()
    {
        _store.SubscribeFails = true;
        using Client client = await Client.OpenInboxAsync(_store);
        await client.SendAsync("a1 IDLE\r\na2 NOOP\r\n");
        await client.ExpectAsync("a1 NO [UNAVAILABLE] IDLE is temporarily unavailable", "a2 OK NOOP completed");
    }

    [Fact]
    public async Task Noop_ReportsAllChanges_InOrder()
    {
        for (int i = 0; i < 4; i++)
            Add();
        using Client client = await Client.OpenInboxAsync(_store);

        await ChangeFlagsAsync(1, FlagChange.Add, @"\Deleted");
        await ChangeFlagsAsync(4, FlagChange.Add, @"\Deleted");   // the message with the largest UID
        await ExpungeAsync();
        await ChangeFlagsAsync(3, FlagChange.Add, @"\Seen");
        Add();

        // Numbers in FETCH and EXISTS already count without the removed messages.
        await client.SendAsync("a1 NOOP\r\na2 NOOP\r\n");
        await client.ExpectAsync(
            "* 4 EXPUNGE", "* 1 EXPUNGE", @"* 2 FETCH (UID 3 FLAGS (\Seen))", "* 3 EXISTS",
            "a1 OK NOOP completed", "a2 OK NOOP completed");
    }

    [Fact]
    public async Task Noop_DoesNotRepeatOwnChanges()
    {
        Add();
        using Client client = await Client.OpenInboxAsync(_store);
        await client.SendAsync("a1 UID STORE 1 +FLAGS.SILENT (\\Seen)\r\na2 NOOP\r\n");
        await client.ExpectAsync("a1 OK UID STORE completed", "a2 OK NOOP completed");
    }

    [Fact]
    public async Task Noop_StillSucceeds_WhenStoreFails()
    {
        using Client client = await Client.OpenInboxAsync(_store);
        _store.OpenFails = true;
        await client.SendAsync("a1 NOOP\r\n");
        await client.ExpectAsync("a1 OK NOOP completed");
    }

    [Theory]
    [InlineData("a1 NOOP\r\n")]
    [InlineData("a1 IDLE\r\n")]
    public async Task Session_Ends_WhenUidValidityChanges(string command)
    {
        using Client client = await Client.OpenInboxAsync(_store);
        _store.Inner = new InMemoryMailStore(uidValidity: 43);
        await client.SendAsync(command);
        if (command.Contains("IDLE"))
            await client.ExpectAsync("+ idling");
        await client.ExpectAsync("* BYE The mailbox was deleted or replaced");
        await client.SessionEndsAsync();
        Assert.Equal(0, _store.Subscribers);
    }
}
