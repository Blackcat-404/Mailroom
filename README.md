# Mailroom

An embeddable IMAP server library for .NET.

Mailroom speaks the IMAP protocol: parsing, sessions, IDLE, TLS. Your code decides where the mail lives and who may log in, by implementing two interfaces. It is to a mail server like Dovecot what Kestrel is to nginx: not a finished server you configure, but a building block for your own application.

> **Alpha.** Mailroom works with [Delta Chat](https://delta.chat), but it supports only part of IMAP and its interfaces will still change. It is not ready for general-purpose mail clients such as Thunderbird: see [what is supported](#what-is-supported).

## What it is for

- **Chat over email.** The IMAP side of a relay for Delta Chat, with mailboxes wherever you like.
- **Custom mailboxes.** Show any data to a mail client: notifications, tickets, captured test mail.
- **Tests.** An in-memory IMAP server inside the test process, on a free port, with no container to start.

## Quick start

Requires .NET 10.

```bash
dotnet add package Mailroom.Imap --prerelease
dotnet add package Mailroom.Testing --prerelease
```

`Mailroom.Testing` contains a store that keeps mail in memory. This is a complete server with one user and one message:

```csharp
using System.Net;
using Mailroom.Imap;
using Mailroom.Testing;

var store = new InMemoryMailStore();
store.AddMessage("bob", "INBOX", "Subject: Hello\r\n\r\nFirst message\r\n"u8.ToArray());

var server = new ImapServer(new IPEndPoint(IPAddress.Loopback, 2143), new OnlyBob(), store);
await server.RunAsync();

class OnlyBob : IImapAuthenticator
{
    public Task<IImapUser?> AuthenticateAsync(string userName, string password, CancellationToken cancellationToken) =>
        Task.FromResult<IImapUser?>(userName == "bob" && password == "secret" ? new InMemoryUser("bob") : null);
}
```

Talk to it by hand, for example with `socat - TCP:localhost:2143,crlf`:

```
a1 LOGIN bob secret
a2 SELECT INBOX
a3 UID FETCH 1:* (FLAGS BODY.PEEK[])
a4 LOGOUT
```

## Encryption

Without a certificate nothing is encrypted, passwords included. Keep that for tests and local use.

```csharp
using System.Security.Cryptography.X509Certificates;

var options = new ImapServerOptions
{
    Certificate = X509Certificate2.CreateFromPemFile("fullchain.pem", "privkey.pem"),
    TlsMode = TlsMode.Implicit, // port 993; TlsMode.StartTls is for port 143
};
var server = new ImapServer(new IPEndPoint(IPAddress.Any, 993), authenticator, store, options);
```

With `TlsMode.StartTls` the server refuses `LOGIN` until the connection is encrypted.

`ImapServerOptions` also holds the timeouts, the connection limit and `OnError`, which receives errors for your log.

## Your own storage

Implement `IMailStore` to serve mail from a database, files or anything else, and `IImapAuthenticator` to check passwords. [Writing a mail store](https://github.com/Blackcat-404/Mailroom/blob/main/docs/custom-store.md) explains the rules a store must follow.

## What is supported

| Command | Notes |
|---|---|
| `CAPABILITY`, `NOOP`, `LOGOUT` | `NOOP` reports changes in the selected mailbox |
| `STARTTLS`, `LOGIN` | implicit TLS is supported too |
| `SELECT` | |
| `UID FETCH` | `UID`, `FLAGS`, `RFC822.SIZE`, `BODY[]`, `BODY[HEADER.FIELDS (...)]` and their `BODY.PEEK` forms |
| `UID STORE` | system flags such as `\Seen` and `\Deleted`; other flags are ignored |
| `CLOSE` | removes messages marked `\Deleted` |
| `IDLE` | reports new, changed and removed messages at once |

Everything else is answered with `BAD`. That includes commands which IMAP4rev1 requires and most mail clients need: `LIST`, `STATUS`, `SEARCH`, `APPEND`, `COPY`, `EXPUNGE`, `AUTHENTICATE`, `FETCH` with `ENVELOPE` or `BODYSTRUCTURE`, and commands that use sequence numbers instead of UIDs.

Mailroom only gives access to mail. Receiving it, usually over SMTP, is up to your application.

## Samples

- [Mailroom.Sample](https://github.com/Blackcat-404/Mailroom/tree/main/samples/Mailroom.Sample): a server without encryption, with implicit TLS and with STARTTLS. Lines typed into its console arrive as new messages.
- [Mailroom.DeltaChat](https://github.com/Blackcat-404/Mailroom/tree/main/samples/Mailroom.DeltaChat): IMAP and SMTP together, enough for two Delta Chat profiles on one computer to talk to each other.

## License

[Apache-2.0](https://github.com/Blackcat-404/Mailroom/blob/main/LICENSE)
