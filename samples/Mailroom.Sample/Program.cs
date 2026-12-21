using System.Net;
using Mailroom.Imap;

var server = new ImapServer(new IPEndPoint(IPAddress.Loopback, 2143));
await server.RunAsync();
