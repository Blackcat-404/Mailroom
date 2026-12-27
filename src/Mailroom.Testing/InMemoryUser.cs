using Mailroom.Imap;

namespace Mailroom.Testing;

/// <summary>
/// A user identified by name only, which is all <see cref="InMemoryMailStore"/> needs.
/// </summary>
/// <param name="Name">Owner of the mailboxes in the store.</param>
public record InMemoryUser(string Name) : IImapUser;
