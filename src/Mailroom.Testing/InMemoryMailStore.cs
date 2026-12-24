using Mailroom.Imap;

namespace Mailroom.Testing;

// Keeps mail in memory, for tests and samples. Every user has an INBOX from the start.
public class InMemoryMailStore : IMailStore
{
    private record StoredMessage(uint Uid, byte[] Content, string[] Flags);

    private class Mailbox
    {
        public uint UidNext { get; set; } = 1;
        public List<StoredMessage> Messages { get; } = [];
    }

    // Sessions and the code delivering mail run concurrently: every access goes through this lock.
    private readonly Lock _lock = new();
    private readonly Dictionary<(string User, string Mailbox), Mailbox> _mailboxes = [];
    private readonly uint _uidValidity;

    // After a restart UIDs start from 1 again, so UIDVALIDITY must be higher than before
    // (RFC 9051 #2.3.1.1). The start time ensures that; tests can pass a fixed value.
    public InMemoryMailStore(uint? uidValidity = null) =>
        _uidValidity = uidValidity ?? (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public void AddMailbox(string userName, string mailbox)
    {
        lock (_lock)
            GetOrCreate(userName, mailbox);
    }

    // Delivers a message and returns its UID. Creates the mailbox if needed.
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

    public Task<MailboxSnapshot?> OpenAsync(ImapUser user, string mailbox, CancellationToken cancellationToken)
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

    private Mailbox GetOrCreate(string userName, string mailbox)
    {
        if (mailbox.Equals("INBOX", StringComparison.OrdinalIgnoreCase))
            mailbox = "INBOX";

        if (!_mailboxes.TryGetValue((userName, mailbox), out Mailbox? box))
            _mailboxes[(userName, mailbox)] = box = new Mailbox();
        return box;
    }
}
