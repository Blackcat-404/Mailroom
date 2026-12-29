using System.Net;
using Mailroom.Imap;
using Mailroom.Testing;

var store = new InMemoryMailStore();
store.AddMessage("bob", "INBOX", "Subject: Hello\r\n\r\nFirst message\r\n"u8.ToArray(), @"\Seen");
store.AddMessage("bob", "INBOX", "Subject: News\r\n\r\nSecond message\r\n"u8.ToArray());

var authenticator = new SampleAuthenticator();
var plain = new ImapServer(new IPEndPoint(IPAddress.Loopback, 2143), authenticator, store);
var tls = new ImapServer(new IPEndPoint(IPAddress.Loopback, 2993), authenticator, store, SampleCertificate.Create());

// Neither server ever finishes on its own, so the first one to finish has failed: await it to see the exception.
Task finished = await Task.WhenAny(plain.RunAsync(), tls.RunAsync());
await finished;
