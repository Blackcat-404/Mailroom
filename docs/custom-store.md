# Writing a mail store

Mailroom stores nothing itself. It asks your code for mail through two interfaces:

- `IImapAuthenticator` checks a user name and password and returns the user.
- `IMailStore` opens mailboxes, reads messages, changes flags, removes messages and reports changes.

One instance of each serves all connections, so their methods may run at the same time. Exact descriptions of every method are in the XML comments, which your editor shows. This page explains the rules behind them. [InMemoryMailStore](../src/Mailroom.Testing/InMemoryMailStore.cs) is a complete implementation in one file.

## Users

`AuthenticateAsync` returns your own object that implements `IImapUser`. Mailroom does not look inside; it passes the same object to every call of the store. Put there whatever your store needs to find the user's mail:

```csharp
public record DbUser(long Id, string Name) : IImapUser;
```

Return `null` when the name or the password is wrong. Throw only when the check itself failed, for example because the database is down.

## UIDs

Clients remember messages by UID and do not download them again. If a UID starts to mean a different message, the client shows the wrong mail. So:

- **A new message gets the current `UidNext`,** and `UidNext` grows by at least one.
- **A UID is never used again,** even after its message has been removed. Save `UidNext`; do not calculate it from the largest UID that is left.
- **A message never changes.** If its content must differ, it is a new message with a new UID.
- **If the UIDs cannot be kept,** for example after restoring a backup, the mailbox needs a larger `UidValidity`. Clients then forget everything they knew about it. The time of creation in seconds is a good value.

The session passes the `UidValidity` it knows to the store. Compare it, and if it is no longer current, act as if the message did not exist.

## Opening a mailbox

`OpenAsync` returns everything at once: `UidValidity`, `UidNext` and the list of messages, sorted by UID. Read them in one transaction. Otherwise a message that arrives in between may be missing from the list while `UidNext` already counts it, and the client will never hear about it.

Every user must have an `INBOX`. Its name always arrives in upper case.

`MessageInfo.Size` must equal the exact number of bytes that `ReadMessageAsync` returns.

## Reading a message

Return the bytes exactly as they were received. Changing even a line ending can break signatures such as DKIM.

When there is no such message, write `return null` explicitly. A `null` array converts to an empty message without any warning:

```csharp
byte[]? content = await FindAsync(uid);
return content; // wrong: null becomes an empty message
```

```csharp
if (content is null)
    return null;
return content;
```

## Changing flags

`ChangeFlagsAsync` receives a change ("add `\Seen`"), not the resulting list, because two devices may change the same message at once. Read and write the flags in one step, under a lock or in a transaction, so that neither change is lost. Return the flags the message has afterwards.

Compare flag names without regard to case.

## Removing messages

A client marks messages with `\Deleted` and then closes the mailbox. `ExpungeAsync` removes every message that has the flag at that moment. Another session may still have such a message in its list; when it asks for the content, return `null`.

## Reporting changes

While a client waits in `IDLE`, the session is subscribed to its mailbox through `SubscribeAsync`. Call `onChanged` after every change: a new message, changed flags, removed messages, a new `UidValidity`.

It takes no arguments. The session opens the mailbox again, compares it with what the client knows and reports the difference. That makes the rules simple:

- **Call it after the change is saved.** If it comes earlier, the session sees the old state and the client waits for news that has already been announced.
- **An extra call does no harm.** A missing one means that the client learns about new mail only when it asks.
- **It returns at once,** so you may call it from any thread. Do not hold your own lock while calling it.

When mail is delivered by another process, that process has to notify yours, for example through a message queue or PostgreSQL's `LISTEN`/`NOTIFY`.

## Errors

If the store cannot answer, throw. The client gets a temporary error and the session goes on. The details go to `ImapServerOptions.OnError` and never to the client.
