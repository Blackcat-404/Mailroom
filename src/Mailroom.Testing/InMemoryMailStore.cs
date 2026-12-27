using Mailroom.Imap;

namespace Mailroom.Testing;

/// <summary>
/// Keeps mail in memory, for tests and samples. Every user has an INBOX from the start.
/// </summary>
public class InMemoryMailStore : IMailStore
{
    private record StoredMessage(uint Uid, byte[] Content, string[] Flags);

    private class Mailbox
    {
        public uint UidNext { get; set; } = 1;
        public List<StoredMessage> Messages { get; } = [];
    }

    /// <summary>
    /// Sessions and the code delivering mail run concurrently: every access goes through this lock.
    /// </summary>
    private readonly Lock _lock = new();
    private readonly Dictionary<(string User, string Mailbox), Mailbox> _mailboxes = [];
    private readonly uint _uidValidity;

    /// <summary>
    /// Creates an empty store.
    /// After a restart UIDs start from 1 again, so UIDVALIDITY must be higher than before (RFC 9051 #2.3.1.1).
    /// </summary>
    /// <param name="uidValidity">Fixed value for tests. By default the start time, which grows with every restart.</param>
    public InMemoryMailStore(uint? uidValidity = null) =>
        _uidValidity = uidValidity ?? (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>
    /// Creates an empty mailbox, unless it exists already.
    /// </summary>
    /// <param name="userName">Owner of the mailbox.</param>
    /// <param name="mailbox">Mailbox name.</param>
    public void AddMailbox(string userName, string mailbox)
    {
        lock (_lock)
            GetOrCreate(userName, mailbox);
    }

    /// <summary>
    /// Delivers a message. Creates the mailbox if needed.
    /// </summary>
    /// <param name="userName">Owner of the mailbox.</param>
    /// <param name="mailbox">Mailbox name.</param>
    /// <param name="content">The whole message, headers included.</param>
    /// <param name="flags">Initial flags, e.g. \Seen.</param>
    /// <returns>The UID given to the message.</returns>
    public uint AddMessage(string userName, string mailbox, byte[] content, params string[] flags)
    {
        lock (_lock)
        {
            Mailbox box = GetOrCreate(userName, mailbox);
            uint uid = box.UidNext++;
            // Copies: the caller may reuse its arrays, stored messages never change.
            box.Messages.Add(new StoredMessage(uid, [.. content], [.. flags]));
            return uid;
        }
    }

    /// <inheritdoc/>
    public Task<MailboxSnapshot?> OpenAsync(IImapUser user, string mailbox, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            Mailbox? box = mailbox == "INBOX"
                ? GetOrCreate(user.Name, mailbox)
                : _mailboxes.GetValueOrDefault((user.Name, mailbox));
            if (box == null)
                return Task.FromResult<MailboxSnapshot?>(null);

            MessageInfo[] messages = [.. box.Messages.Select(m => new MessageInfo(m.Uid, m.Flags))];
            return Task.FromResult<MailboxSnapshot?>(new MailboxSnapshot(_uidValidity, box.UidNext, messages));
        }
    }

    /// <summary>
    /// Finds a mailbox or creates it. Call only while holding the lock.
    /// </summary>
    private Mailbox GetOrCreate(string userName, string mailbox)
    {
        if (mailbox.Equals("INBOX", StringComparison.OrdinalIgnoreCase))
            mailbox = "INBOX";

        if (!_mailboxes.TryGetValue((userName, mailbox), out Mailbox? box))
            _mailboxes[(userName, mailbox)] = box = new Mailbox();
        return box;
    }
}
