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

        /// <summary>
        /// Everyone listening to this mailbox; null when there is nobody.
        /// Read and change it under the lock, call it after leaving: it is someone else's code.
        /// </summary>
        public Action? Changed { get; set; }
    }

    private class Subscription(Action unsubscribe) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            unsubscribe();
            return ValueTask.CompletedTask;
        }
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
        uint uid;
        Action? changed;
        lock (_lock)
        {
            Mailbox box = GetOrCreate(userName, mailbox);
            uid = box.UidNext++;
            // Copies: the caller may reuse its arrays, stored messages never change.
            box.Messages.Add(new StoredMessage(uid, [.. content], [.. flags]));
            changed = box.Changed;
        }
        changed?.Invoke();
        return uid;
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

            MessageInfo[] messages = [.. box.Messages.Select(m => new MessageInfo(m.Uid, m.Content.Length, m.Flags))];
            return Task.FromResult<MailboxSnapshot?>(new MailboxSnapshot(mailbox, _uidValidity, box.UidNext, messages));
        }
    }

    /// <inheritdoc/>
    public Task<ReadOnlyMemory<byte>?> ReadMessageAsync(
        IImapUser user, string mailbox, uint uidValidity, uint uid, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            Mailbox? box = _mailboxes.GetValueOrDefault((user.Name, mailbox));
            if (box is null || uidValidity != _uidValidity)
                return Task.FromResult<ReadOnlyMemory<byte>?>(null);

            StoredMessage? message = box.Messages.Find(m => m.Uid == uid);
            if (message is null)
                return Task.FromResult<ReadOnlyMemory<byte>?>(null);

            return Task.FromResult<ReadOnlyMemory<byte>?>(message.Content);
        }
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<string>?> ChangeFlagsAsync(
        IImapUser user, string mailbox, uint uidValidity, uint uid,
        FlagChange change, IReadOnlyList<string> flags, CancellationToken cancellationToken)
    {
        string[] newFlags;
        Action? changed;
        lock (_lock)
        {
            Mailbox? box = _mailboxes.GetValueOrDefault((user.Name, mailbox));
            if (box is null || uidValidity != _uidValidity)
                return Task.FromResult<IReadOnlyList<string>?>(null);

            int index = box.Messages.FindIndex(m => m.Uid == uid);
            if (index < 0)
                return Task.FromResult<IReadOnlyList<string>?>(null);

            StoredMessage message = box.Messages[index];
            // Flag names are case-insensitive.
            newFlags = change switch
            {
                FlagChange.Add => [.. message.Flags.Union(flags, StringComparer.OrdinalIgnoreCase)],
                FlagChange.Remove => [.. message.Flags.Except(flags, StringComparer.OrdinalIgnoreCase)],
                FlagChange.Replace => [.. flags],
                _ => throw new ArgumentOutOfRangeException(nameof(change)),
            };

            // A new object with a new array: snapshots given out earlier still hold the old array and must not change.
            box.Messages[index] = message with { Flags = newFlags };
            changed = box.Changed;
        }
        changed?.Invoke();
        return Task.FromResult<IReadOnlyList<string>?>(newFlags);
    }

    /// <inheritdoc/>
    public Task ExpungeAsync(IImapUser user, string mailbox, uint uidValidity, CancellationToken cancellationToken)
    {
        Action? changed;
        lock (_lock)
        {
            Mailbox? box = _mailboxes.GetValueOrDefault((user.Name, mailbox));
            if (box is null || uidValidity != _uidValidity)
                return Task.CompletedTask;

            // UidNext stays as it is, so the UIDs of removed messages are never given out again.
            box.Messages.RemoveAll(m => m.Flags.Contains(@"\Deleted", StringComparer.OrdinalIgnoreCase));
            changed = box.Changed;
        }
        changed?.Invoke();
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task<IAsyncDisposable> SubscribeAsync(
        IImapUser user, string mailbox, Action onChanged, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            Mailbox box = GetOrCreate(user.Name, mailbox);
            box.Changed += onChanged;
            return Task.FromResult<IAsyncDisposable>(new Subscription(() =>
            {
                lock (_lock)
                    box.Changed -= onChanged;
            }));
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
