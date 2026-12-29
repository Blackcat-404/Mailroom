using System.Net;
using Mailroom.DeltaChat;
using Mailroom.Imap;
using Mailroom.Testing;
using SmtpServer;
using SmtpServer.ComponentModel;

// A mail server for trying Mailroom with Delta Chat on one computer. Mail lives in memory and is gone after a restart.
// Any address @mailroom.test exists, its password is "secret".

var store = new InMemoryMailStore();
var certificate = SampleCertificate.Create();

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

// Reading: Delta Chat -> TLS -> ImapLog, which prints the conversation -> Mailroom.
var imap = new ImapServer(new IPEndPoint(IPAddress.Loopback, 0), new Accounts(), store);
Task imapRunning = imap.RunAsync(stop.Token);
var log = new ImapLog(new IPEndPoint(IPAddress.Loopback, 3993), imap.EndPoint, certificate);

// Sending: the SMTP server puts every message straight into the mailboxes of its recipients.
var services = new ServiceProvider();
services.Add(new SmtpDelivery(store));
services.Add(new Accounts());
var smtp = new SmtpServer.SmtpServer(
    new SmtpServerOptionsBuilder()
        .ServerName("mailroom.test")
        .Endpoint(e => e
            .Endpoint(new IPEndPoint(IPAddress.Loopback, 3465))
            .IsSecure(true)
            .Certificate(certificate)
            .AuthenticationRequired())
        .Build(),
    services);

Console.WriteLine("IMAP: localhost:3993 (TLS), SMTP: localhost:3465 (TLS)");
Task[] servers = [imapRunning, log.RunAsync(stop.Token), smtp.StartAsync(stop.Token)];
// A server that finishes before Ctrl+C has failed, e.g. its port is taken: await it to see the exception.
await await Task.WhenAny(servers);
await Task.WhenAll(servers);
