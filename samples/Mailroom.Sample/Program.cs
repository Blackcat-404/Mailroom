using System.Net;
using System.Text;
using Mailroom.Imap;
using Mailroom.Testing;

var store = new InMemoryMailStore();
store.AddMessage("bob", "INBOX", "Subject: Hello\r\n\r\nFirst message\r\n"u8.ToArray(), @"\Seen");
store.AddMessage("bob", "INBOX", "Subject: News\r\n\r\nSecond message\r\n"u8.ToArray());

var authenticator = new SampleAuthenticator();
var plain = new ImapServer(new IPEndPoint(IPAddress.Loopback, 2143), authenticator, store);
var tls = new ImapServer(new IPEndPoint(IPAddress.Loopback, 2993), authenticator, store, SampleCertificate.Create());

// Every line typed here becomes a new message, so IDLE can be watched live.
_ = Task.Run(() =>
{
    while (Console.ReadLine() is { } line)
        store.AddMessage("bob", "INBOX", Encoding.UTF8.GetBytes($"Subject: Typed\r\n\r\n{line}\r\n"));
});

// Neither server ever finishes on its own, so the first one to finish has failed: await it to see the exception.
Task finished = await Task.WhenAny(plain.RunAsync(), tls.RunAsync());
await finished;
