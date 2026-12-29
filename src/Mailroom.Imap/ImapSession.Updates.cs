using System.Threading.Channels;

namespace Mailroom.Imap;

// How a client learns about changes it did not make: NOOP and IDLE.
public partial class ImapSession
{
    /// <summary>
    /// How often an idling client hears "* OK Still here". Delta Chat gives up after 5 minutes of silence,
    /// and routers forget quiet connections. It is also how the server notices that the client is gone.
    /// </summary>
    public TimeSpan IdleKeepAlive { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// NOOP: does nothing itself, but is the client's way to ask for news without IDLE.
    /// </summary>
    private async Task HandleNoopAsync(NoopCommand noop)
    {
        await ReportChangesAsync();
        if (_state != SessionState.Logout)
            await _writer.WriteLineAsync($"{noop.Tag} OK NOOP completed");
    }

    /// <summary>
    /// IDLE: reports changes as they happen, until the client sends DONE.
    /// </summary>
    private async Task HandleIdleAsync(IdleCommand idle)
    {
        if (_state == SessionState.NotAuthenticated)
        {
            await _writer.WriteLineAsync($"{idle.Tag} BAD Log in first");
            return;
        }

        // Holds at most one signal: it says "look again", so a second one would add nothing.
        // The store calls from its own threads; they only leave a signal here, and this method does all the writing.
        var changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

        IAsyncDisposable? subscription = null;
        try
        {
            // IDLE is also allowed without a mailbox; there is just nothing to report then.
            if (_mailbox is not null)
                subscription = await _store.SubscribeAsync(
                    _user!, _mailbox.Name, () => changes.Writer.TryWrite(true), CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Foreign code, so anything may come out. The details go to the log, not to the client.
            Console.Error.WriteLine($"Mail store failed: {ex}");
            await _writer.WriteLineAsync($"{idle.Tag} NO [UNAVAILABLE] IDLE is temporarily unavailable");
            return;
        }

        try
        {
            await _writer.WriteLineAsync("+ idling");
            await ReportUntilDoneAsync(idle.Tag, changes.Reader);
        }
        finally
        {
            try
            {
                if (subscription is not null)
                    await subscription.DisposeAsync();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Mail store failed: {ex}");
            }
        }
    }

    /// <summary>
    /// The waiting part of IDLE: whatever comes first of a line from the client, a change in the store and the timer.
    /// </summary>
    /// <param name="tag">Tag of the IDLE command.</param>
    /// <param name="changes">Gets a signal after every change in the store.</param>
    private async Task ReportUntilDoneAsync(string tag, ChannelReader<bool> changes)
    {
        using var timer = new PeriodicTimer(IdleKeepAlive);

        // Each task is replaced only after it has completed: a second read while one is pending is not allowed.
        Task<string?> line = _framer.ReadLineAsync();
        Task<bool> change = changes.ReadAsync().AsTask();
        Task<bool> tick = timer.WaitForNextTickAsync().AsTask();

        // Changes made between SELECT and the subscription sent no signal, so look once without waiting for one.
        bool upToDate = await ReportChangesAsync();

        while (_state != SessionState.Logout)
        {
            await Task.WhenAny(line, change, tick);

            if (line.IsCompleted)
            {
                await FinishIdleAsync(tag, line);
                return;
            }

            if (change.IsCompleted)
            {
                // Listen again before looking: a change made during the look then leaves a new signal.
                change = changes.ReadAsync().AsTask();
                upToDate = await ReportChangesAsync();
            }

            if (tick.IsCompleted)
            {
                tick = timer.WaitForNextTickAsync().AsTask();
                // The store failed last time, and its signal is already spent: try again.
                if (!upToDate)
                    upToDate = await ReportChangesAsync();
                if (_state != SessionState.Logout)
                    await _writer.WriteLineAsync("* OK Still here");
            }
        }
    }

    /// <summary>
    /// Answers the line that ended IDLE. Only DONE is allowed there, and it has no tag.
    /// </summary>
    private async Task FinishIdleAsync(string tag, Task<string?> line)
    {
        string? text;
        try
        {
            text = await line;
        }
        catch (LineTooLongException ex)
        {
            await CloseAfterBadInputAsync(ex);
            return;
        }

        if (text is null)
        {
            // The client closed the connection.
            _state = SessionState.Logout;
            return;
        }

        await _writer.WriteLineAsync(text.Equals("DONE\r\n", StringComparison.OrdinalIgnoreCase)
            ? $"{tag} OK IDLE completed"
            : $"{tag} BAD Expected DONE");
    }

    /// <summary>
    /// Compares the mailbox in the store with what the client knows, tells the client the difference
    /// and updates <see cref="_messages"/>. Call only where EXPUNGE is allowed (RFC 9051 #7.5.1).
    /// </summary>
    /// <returns>False when the store failed, so the client may still miss something.</returns>
    private async Task<bool> ReportChangesAsync()
    {
        if (_mailbox is null)
            return true;

        MailboxSnapshot? current;
        try
        {
            current = await _store.OpenAsync(_user!, _mailbox.Name, CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Foreign code, so anything may come out. The client loses nothing: the next comparison finds the same changes.
            Console.Error.WriteLine($"Mail store failed: {ex}");
            return false;
        }

        if (current is null || current.UidValidity != _mailbox.UidValidity)
        {
            // Everything the client knows about this mailbox is void, and no response says that inside a session.
            // RFC 2180 #3.3 allows to disconnect; the client then comes back and selects anew.
            await _writer.WriteLineAsync("* BYE The mailbox was deleted or replaced");
            _state = SessionState.Logout;
            return true;
        }

        Dictionary<uint, MessageInfo> stored = current.Messages.ToDictionary(m => m.Uid);

        // From the end: every EXPUNGE shifts the numbers after it, and those have been dealt with already.
        for (int i = _messages.Count - 1; i >= 0; i--)
        {
            if (stored.ContainsKey(_messages[i].Uid)) continue;
            _messages.RemoveAt(i);
            await _writer.WriteLineAsync($"* {i + 1} EXPUNGE");
        }

        for (int i = 0; i < _messages.Count; i++)
        {
            MessageInfo message = stored[_messages[i].Uid];
            if (HaveSameFlags(message, _messages[i])) continue;
            _messages[i] = message;
            // RFC 9051 #6.3.13: a FETCH the client did not ask for must include UID.
            await _writer.WriteLineAsync($"* {i + 1} FETCH (UID {message.Uid} FLAGS ({string.Join(' ', message.Flags)}))");
        }

        // UIDs are given out in order, so new messages are exactly those from the old UIDNEXT on.
        uint firstNewUid = _mailbox.UidNext;
        int known = _messages.Count;
        _messages.AddRange(current.Messages.Where(m => m.Uid >= firstNewUid));
        if (_messages.Count > known)
            await _writer.WriteLineAsync($"* {_messages.Count} EXISTS");

        _mailbox = current;
        return true;
    }

    /// <summary>
    /// Compares flags, ignoring their order and case.
    /// </summary>
    private static bool HaveSameFlags(MessageInfo a, MessageInfo b) =>
        a.Flags.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(b.Flags);
}
