using System.Net;
using Mailroom.Imap;
using Mailroom.Testing;

var store = new InMemoryMailStore();
store.AddMessage("bob", "INBOX", "Subject: Hello\r\n\r\nFirst message\r\n"u8.ToArray(), @"\Seen");
store.AddMessage("bob", "INBOX", "Subject: News\r\n\r\nSecond message\r\n"u8.ToArray());

var server = new ImapServer(new IPEndPoint(IPAddress.Loopback, 2143), new SampleAuthenticator(), store);
await server.RunAsync();
