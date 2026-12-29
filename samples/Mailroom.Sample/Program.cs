using System.Net;
using System.Text;
using Mailroom.Imap;
using Mailroom.Testing;

var store = new InMemoryMailStore();
store.AddMessage("bob", "INBOX", "Subject: Hello\r\n\r\nFirst message\r\n"u8.ToArray(), @"\Seen");
store.AddMessage("bob", "INBOX", "Subject: News\r\n\r\nSecond message\r\n"u8.ToArray());

var authenticator = new SampleAuthenticator();
var certificate = SampleCertificate.Create();
var plain = new ImapServer(new IPEndPoint(IPAddress.Loopback, 2143), authenticator, store);
var tls = new ImapServer(new IPEndPoint(IPAddress.Loopback, 2993), authenticator, store,
    new ImapServerOptions { Certificate = certificate });
var startTls = new ImapServer(new IPEndPoint(IPAddress.Loopback, 2144), authenticator, store,
    new ImapServerOptions { Certificate = certificate, TlsMode = TlsMode.StartTls });

// Every line typed here becomes a new message, so IDLE can be watched live.
_ = Task.Run(() =>
{
    while (Console.ReadLine() is { } line)
        store.AddMessage("bob", "INBOX", Encoding.UTF8.GetBytes($"Subject: Typed\r\n\r\n{line}\r\n"));
});

// Ctrl+C stops the servers politely instead of killing the process: clients get a BYE.
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

Task[] servers = [plain.RunAsync(stop.Token), tls.RunAsync(stop.Token), startTls.RunAsync(stop.Token)];
// A server that finishes before Ctrl+C has failed, e.g. its port is taken: await it to see the exception.
await await Task.WhenAny(servers);
await Task.WhenAll(servers);
