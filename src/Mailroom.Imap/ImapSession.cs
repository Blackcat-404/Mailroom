using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Mailroom.Imap;

/// <summary>
/// The conversation with one client: reads commands, checks whether the state allows them and answers.
/// </summary>
public partial class ImapSession
{
    /// <summary>
    /// Connection states (RFC 9051 #3). The state decides which commands are allowed.
    /// </summary>
    private enum SessionState
    {
        NotAuthenticated,
        Authenticated,
        Selected,
        Logout
    }

    /// <summary>
    /// Sent in the greeting and in the CAPABILITY response. Changes after STARTTLS, so the client asks again.
    /// </summary>
    private string Capabilities =>
        _startTlsCertificate is null ? "IMAP4rev1 IDLE" : "IMAP4rev1 IDLE STARTTLS LOGINDISABLED";

    /// <summary>
    /// The flags every mailbox supports, as listed in the answer to SELECT. Others are not stored.
    /// </summary>
    private static readonly string[] SystemFlags = [@"\Answered", @"\Flagged", @"\Deleted", Seen, @"\Draft"];

    private const string Seen = @"\Seen";

    // Replaced together by STARTTLS, see UseStream.
    private CommandFramer _framer;
    private Stream _stream;
    private StreamWriter _writer;
    private readonly IImapAuthenticator _authenticator;
    private readonly IMailStore _store;

    /// <summary>
    /// Not null while the connection is unencrypted and the client is expected to send STARTTLS.
    /// LOGIN is refused as long as it is set.
    /// </summary>
    private X509Certificate2? _startTlsCertificate;

    /// <summary>
    /// The encrypted stream made by STARTTLS. The session created it, so the session closes it.
    /// </summary>
    private SslStream? _tls;

    /// <summary>
    /// Set when the server is stopping. Interrupts waiting for the client, never a command already running.
    /// </summary>
    private CancellationToken _stopping;

    private SessionState _state = SessionState.NotAuthenticated;

    /// <summary>
    /// Set by a successful LOGIN: tells the store whose mailbox to open.
    /// </summary>
    private IImapUser? _user;

    /// <summary>
    /// The selected mailbox as it was when SELECT opened it; null unless the state is Selected.
    /// For its messages use <see cref="_messages"/>, which is kept up to date.
    /// </summary>
    private MailboxSnapshot? _mailbox;

    /// <summary>
    /// The messages of the selected mailbox as this client knows them.
    /// A message's sequence number is its position here, not in the store.
    /// </summary>
    private List<MessageInfo> _messages = [];

    /// <summary>
    /// Creates a session; the conversation starts in <see cref="RunAsync"/>.
    /// </summary>
    /// <param name="stream">The connection. For implicit TLS, the already encrypted stream.</param>
    /// <param name="authenticator">Checks user names and passwords.</param>
    /// <param name="store">Gives access to mail.</param>
    /// <param name="startTlsCertificate">
    /// Offers STARTTLS with this certificate and refuses LOGIN until the client has used it.
    /// Null when the stream is encrypted already or encryption is not wanted.
    /// </param>
    public ImapSession(
        Stream stream, IImapAuthenticator authenticator, IMailStore store, X509Certificate2? startTlsCertificate = null)
    {
        _authenticator = authenticator;
        _store = store;
        _startTlsCertificate = startTlsCertificate;
        UseStream(stream);
    }

    /// <inheritdoc cref="ImapServerOptions.LoginTimeout"/>
    public TimeSpan LoginTimeout { get; init; } = new ImapServerOptions().LoginTimeout;

    /// <inheritdoc cref="ImapServerOptions.InactivityTimeout"/>
    public TimeSpan InactivityTimeout { get; init; } = new ImapServerOptions().InactivityTimeout;

    /// <inheritdoc cref="ImapServerOptions.OnError"/>
    public Action<string, Exception> OnError { get; init; } = new ImapServerOptions().OnError;

    /// <summary>
    /// Makes the session read from and write to this stream, with nothing left over from the previous one.
    /// </summary>
    [MemberNotNull(nameof(_stream), nameof(_writer), nameof(_framer))]
    private void UseStream(Stream stream)
    {
        var writer = new StreamWriter(stream) { NewLine = "\r\n", AutoFlush = true };
        _stream = stream;
        _writer = writer;
        _framer = new CommandFramer(PipeReader.Create(stream), () => writer.WriteLineAsync("+ Ready for literal data"));
    }

    /// <summary>
    /// Greets the client and serves its commands until it logs out, disconnects or stays silent for too long.
    /// </summary>
    /// <param name="cancellationToken">The server is stopping: finish the running command, say goodbye and end.</param>
    /// <exception cref="IOException">The connection broke.</exception>
    /// <exception cref="AuthenticationException">The TLS handshake after STARTTLS failed.</exception>
    /// <exception cref="OperationCanceledException">The TLS handshake after STARTTLS took too long.</exception>
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        _stopping = cancellationToken;
        try
        {
            await _writer.WriteLineAsync($"* OK [CAPABILITY {Capabilities}] Mailroom ready");
            await ServeCommandsAsync();

            // Tells the client that the end is intended and the connection was not cut by someone in between.
            if (_tls is not null)
                await _tls.ShutdownAsync();
        }
        finally
        {
            if (_tls is not null)
                await _tls.DisposeAsync();
        }
    }

    /// <summary>
    /// Reads commands and answers them until the client logs out or disconnects.
    /// </summary>
    private async Task ServeCommandsAsync()
    {
        while (_state != SessionState.Logout)
        {
            string? text;
            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(_stopping);
            waiting.CancelAfter(_state == SessionState.NotAuthenticated ? LoginTimeout : InactivityTimeout);
            try
            {
                text = await _framer.ReadCommandAsync(waiting.Token);
            }
            catch (OperationCanceledException)
            {
                await SayGoodbyeAsync();
                return;
            }
            catch (Exception ex) when (ex is LineTooLongException or LiteralTooLargeException)
            {
                await CloseAfterBadInputAsync(ex);
                return;
            }

            // null: the client closed the connection.
            if (text == null)
                return;

            Command command;
            try
            {
                command = CommandParser.Parse(text);
            }
            catch (CommandParseException ex)
            {
                await _writer.WriteLineAsync($"{ex.Tag ?? "*"} BAD {ex.Message}");
                continue;
            }

            switch (command)
            {
                case CapabilityCommand c:
                    await _writer.WriteLineAsync($"* CAPABILITY {Capabilities}");
                    await _writer.WriteLineAsync($"{c.Tag} OK CAPABILITY completed");
                    break;
                case NoopCommand c:
                    await HandleNoopAsync(c);
                    break;
                case IdleCommand c:
                    await HandleIdleAsync(c);
                    break;
                case LogoutCommand c:
                    // RFC 9051 #6.1.3: untagged BYE first, then the tagged OK, then the server closes.
                    await _writer.WriteLineAsync("* BYE Mailroom logging out");
                    await _writer.WriteLineAsync($"{c.Tag} OK LOGOUT completed");
                    _state = SessionState.Logout;
                    break;
                case StartTlsCommand c:
                    await HandleStartTlsAsync(c);
                    break;
                case LoginCommand c:
                    await HandleLoginAsync(c);
                    break;
                case SelectCommand c:
                    await HandleSelectAsync(c);
                    break;
                case UidFetchCommand c:
                    await HandleUidFetchAsync(c);
                    break;
                case UidStoreCommand c:
                    await HandleUidStoreAsync(c);
                    break;
                case CloseCommand c:
                    await HandleCloseAsync(c);
                    break;
                default:
                    // The parser returned a command this switch does not handle: a bug in Mailroom, not in the client.
                    throw new InvalidOperationException($"No handler for {command.GetType().Name}");
            }
        }
    }

    /// <summary>
    /// Ends the session from the server's side: the server is stopping, or the client was silent for too long.
    /// </summary>
    private async Task SayGoodbyeAsync()
    {
        await _writer.WriteLineAsync(_stopping.IsCancellationRequested
            ? "* BYE Server is shutting down"
            : "* BYE Autologout, no command for too long");
        _state = SessionState.Logout;
    }

    /// <summary>
    /// Ends the session after input that is too long. Where it ends is unknown,
    /// so the stream cannot be resynchronized: report and close.
    /// </summary>
    private async Task CloseAfterBadInputAsync(Exception ex)
    {
        await _writer.WriteLineAsync($"* BAD {ex.Message}");
        await _writer.WriteLineAsync("* BYE Closing connection");
        _state = SessionState.Logout;
    }

    /// <summary>
    /// STARTTLS: continues the same conversation over an encrypted stream.
    /// </summary>
    private async Task HandleStartTlsAsync(StartTlsCommand startTls)
    {
        if (_startTlsCertificate is null)
        {
            // RFC 9051 #6.2.1: BAD when TLS is already active, which includes implicit TLS.
            await _writer.WriteLineAsync($"{startTls.Tag} BAD STARTTLS is not available");
            return;
        }

        await _writer.WriteLineAsync($"{startTls.Tag} OK Begin TLS negotiation now");
        _tls = await TlsHandshake.AcceptAsync(_stream, _startTlsCertificate, _stopping);
        _startTlsCertificate = null;

        // RFC 9051 #6.2.1: whatever came in plaintext after STARTTLS must be thrown away. Someone in between could
        // have added it, and it would run as if it had arrived encrypted. It is in the buffer of the old framer,
        // which nobody reads any more.
        UseStream(_tls);
    }

    /// <summary>
    /// LOGIN: asks the authenticator; success moves the session to Authenticated.
    /// </summary>
    private async Task HandleLoginAsync(LoginCommand login)
    {
        // RFC 9051 #9, command-nonauth: valid only in Not Authenticated state.
        if (_state != SessionState.NotAuthenticated)
        {
            await _writer.WriteLineAsync($"{login.Tag} BAD Already logged in");
            return;
        }

        if (_startTlsCertificate is not null)
        {
            // The password has already travelled in the clear; at least do not reward the client for it.
            await _writer.WriteLineAsync($"{login.Tag} NO [PRIVACYREQUIRED] Use STARTTLS first");
            return;
        }

        IImapUser? user;
        try
        {
            user = await _authenticator.AuthenticateAsync(
                DecodeUtf8(login.User), DecodeUtf8(login.Password), CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Foreign code, so anything may come out. The details go to the log, not to the client.
            OnError("Authenticator failed", ex);
            await _writer.WriteLineAsync($"{login.Tag} NO [UNAVAILABLE] Authentication is temporarily unavailable");
            return;
        }

        if (user == null)
        {
            // The same answer for an unknown user and a wrong password: do not reveal which names exist.
            await _writer.WriteLineAsync($"{login.Tag} NO [AUTHENTICATIONFAILED] Authentication failed");
            return;
        }

        _user = user;
        _state = SessionState.Authenticated;
        await _writer.WriteLineAsync($"{login.Tag} OK LOGIN completed");
    }

    /// <summary>
    /// SELECT: opens a mailbox, describes it to the client and moves the session to Selected.
    /// </summary>
    private async Task HandleSelectAsync(SelectCommand select)
    {
        // RFC 9051 #9, command-auth: valid only in Authenticated or Selected state.
        if (_state is not (SessionState.Authenticated or SessionState.Selected))
        {
            await _writer.WriteLineAsync($"{select.Tag} BAD Log in first");
            return;
        }

        // RFC 9051 #6.3.2: the previous mailbox is closed first, even if opening the new one then fails.
        if (_state == SessionState.Selected)
        {
            LeaveMailbox();
            await _writer.WriteLineAsync("* OK [CLOSED] Previous mailbox closed");
        }

        MailboxSnapshot? mailbox;
        try
        {
            // Authenticated state means LOGIN has set _user.
            mailbox = await _store.OpenAsync(_user!, DecodeUtf8(select.Mailbox), CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Foreign code, so anything may come out. The details go to the log, not to the client.
            OnError("Mail store failed", ex);
            await _writer.WriteLineAsync($"{select.Tag} NO [UNAVAILABLE] Mailbox is temporarily unavailable");
            return;
        }

        if (mailbox == null)
        {
            // The name is not echoed: sent as a literal, it may contain CRLF and forge a response line.
            await _writer.WriteLineAsync($"{select.Tag} NO [NONEXISTENT] No such mailbox");
            return;
        }

        _mailbox = mailbox;
        _messages = [.. mailbox.Messages];
        _state = SessionState.Selected;

        string flags = string.Join(' ', SystemFlags);
        await _writer.WriteLineAsync($"* FLAGS ({flags})");
        await _writer.WriteLineAsync($"* OK [PERMANENTFLAGS ({flags})] Flags permitted");
        await _writer.WriteLineAsync($"* {mailbox.Messages.Count} EXISTS");
        // Required by IMAP4rev1 (RFC 3501 #6.3.1), removed in rev2. Mailroom does not track \Recent.
        await _writer.WriteLineAsync("* 0 RECENT");
        // Also IMAP4rev1 only: sequence number of the first unseen message, if there is one.
        int unseen = FindFirstUnseen(mailbox.Messages);
        if (unseen > 0)
            await _writer.WriteLineAsync($"* OK [UNSEEN {unseen}] First unseen message");
        await _writer.WriteLineAsync($"* OK [UIDVALIDITY {mailbox.UidValidity}] UIDs valid");
        await _writer.WriteLineAsync($"* OK [UIDNEXT {mailbox.UidNext}] Predicted next UID");
        await _writer.WriteLineAsync($"{select.Tag} OK [READ-WRITE] SELECT completed");
    }

    /// <summary>
    /// Finds the first message without the \Seen flag.
    /// </summary>
    /// <param name="messages">Messages of the selected mailbox.</param>
    /// <returns>Its sequence number (they start from 1), or 0 when every message is seen.</returns>
    private static int FindFirstUnseen(IReadOnlyList<MessageInfo> messages)
    {
        for (int i = 0; i < messages.Count; i++)
        {
            if (!IsSeen(messages[i]))
                return i + 1;
        }
        return 0;
    }

    /// <summary>
    /// UID FETCH: one untagged response per message, then a single tagged one for the whole command.
    /// </summary>
    private async Task HandleUidFetchAsync(UidFetchCommand fetch)
    {
        if (_mailbox is null)
        {
            await RefuseWithoutMailboxAsync(fetch.Tag);
            return;
        }

        bool needsContent = fetch.Items.Any(item => item is BodyItem);
        // RFC 9051 #6.4.5: BODY[...] marks the message as seen, BODY.PEEK[...] does not.
        bool marksSeen = fetch.Items.Any(item => item is BodyItem { Peek: false });
        bool wantsFlags = fetch.Items.Any(item => item is FlagsItem);

        bool someExpunged = false;

        for (int i = 0; i < _messages.Count; i++)
        {
            MessageInfo message = _messages[i];

            // "*" is the largest UID that exists. UidNext - 1 may belong to a message deleted long ago.
            if (!CheckUid(fetch.Uids, message.Uid, maxUid: _messages[^1].Uid)) continue;

            // Ask the store before writing anything: a failure must not leave half a response behind.
            ReadOnlyMemory<byte>? content = null;
            IReadOnlyList<string>? newFlags = null;
            bool becomesSeen = marksSeen && !IsSeen(message);
            try
            {
                if (needsContent)
                    content = await _store.ReadMessageAsync(
                        _user!, _mailbox.Name, _mailbox.UidValidity, message.Uid, CancellationToken.None);

                // Only after a successful read: a message the client did not get must not become seen.
                if (becomesSeen && content is not null)
                    newFlags = await _store.ChangeFlagsAsync(
                        _user!, _mailbox.Name, _mailbox.UidValidity, message.Uid,
                        FlagChange.Add, [Seen], CancellationToken.None);
            }
            catch (Exception ex)
            {
                // Foreign code, so anything may come out. The details go to the log, not to the client.
                OnError("Mail store failed", ex);
                await _writer.WriteLineAsync($"{fetch.Tag} NO [UNAVAILABLE] Message is temporarily unavailable");
                return;
            }

            // The store returned null: the message is gone.
            if ((needsContent && content is null) || (becomesSeen && newFlags is null))
            {
                someExpunged = true;
                continue;
            }

            if (newFlags is not null)
                _messages[i] = message = message with { Flags = newFlags };

            // The sequence number is the position in this session's view. UID is always included,
            // even when the client did not ask for it (RFC 9051 #6.4.9).
            await _writer.WriteAsync($"* {i + 1} FETCH (UID {message.Uid}");

            foreach (var item in fetch.Items)
            {
                switch (item)
                {
                    case UidItem:
                        // Already written above.
                        break;
                    case FlagsItem:
                        await _writer.WriteAsync($" FLAGS ({string.Join(' ', message.Flags)})");
                        break;
                    case SizeItem:
                        await _writer.WriteAsync($" RFC822.SIZE {message.Size}");
                        break;
                    case BodyItem body:
                        await WriteBodyAsync(body, content!.Value);
                        break;
                    default:
                        throw new InvalidOperationException($"No answer for {item.GetType().Name}");
                }
            }

            // The client did not ask for flags, but BODY[...] has just changed them.
            if (becomesSeen && !wantsFlags)
                await _writer.WriteAsync($" FLAGS ({string.Join(' ', message.Flags)})");

            await _writer.WriteLineAsync(")");
        }

        // RFC 2180 #4.1.2: messages deleted by someone else are left out, and NO tells the client about it.
        await _writer.WriteLineAsync(someExpunged
            ? $"{fetch.Tag} NO [EXPUNGEISSUED] Some messages no longer exist"
            : $"{fetch.Tag} OK UID FETCH completed");
    }

    /// <summary>
    /// UID STORE: changes flags and, unless .SILENT was used, reports the result for every message.
    /// </summary>
    private async Task HandleUidStoreAsync(UidStoreCommand store)
    {
        if (_mailbox is null)
        {
            await RefuseWithoutMailboxAsync(store.Tag);
            return;
        }

        // RFC 9051 #7.1, PERMANENTFLAGS: a flag that is not in that list may be ignored. The response shows the
        // real flags, so the client sees it. Taken from our list, the names also have one spelling and no duplicates.
        string[] flags = [.. SystemFlags.Where(f => store.Flags.Contains(f, StringComparer.OrdinalIgnoreCase))];

        bool someExpunged = false;

        for (int i = 0; i < _messages.Count; i++)
        {
            MessageInfo message = _messages[i];
            if (!CheckUid(store.Uids, message.Uid, maxUid: _messages[^1].Uid)) continue;

            IReadOnlyList<string>? newFlags;
            try
            {
                newFlags = await _store.ChangeFlagsAsync(
                    _user!, _mailbox.Name, _mailbox.UidValidity, message.Uid, store.Change, flags, CancellationToken.None);
            }
            catch (Exception ex)
            {
                // Foreign code, so anything may come out. The details go to the log, not to the client.
                OnError("Mail store failed", ex);
                await _writer.WriteLineAsync($"{store.Tag} NO [UNAVAILABLE] Flags cannot be changed now");
                return;
            }

            if (newFlags is null)
            {
                someExpunged = true;
                continue;
            }

            _messages[i] = message with { Flags = newFlags };
            if (!store.Silent)
                await _writer.WriteLineAsync($"* {i + 1} FETCH (UID {message.Uid} FLAGS ({string.Join(' ', newFlags)}))");
        }

        // RFC 2180 #4.2: NO when some messages are gone, but OK for .SILENT.
        await _writer.WriteLineAsync(someExpunged && !store.Silent
            ? $"{store.Tag} NO [EXPUNGEISSUED] Some messages no longer exist"
            : $"{store.Tag} OK UID STORE completed");
    }

    /// <summary>
    /// CLOSE: removes messages marked \Deleted and moves the session back to Authenticated.
    /// </summary>
    private async Task HandleCloseAsync(CloseCommand close)
    {
        if (_mailbox is null)
        {
            await RefuseWithoutMailboxAsync(close.Tag);
            return;
        }

        try
        {
            await _store.ExpungeAsync(_user!, _mailbox.Name, _mailbox.UidValidity, CancellationToken.None);
        }
        catch (Exception ex)
        {
            OnError("Mail store failed", ex);
            // RFC 9051 #6.4.1 knows no tagged NO for CLOSE, so this is an untagged warning. The mailbox closes anyway;
            // the messages keep \Deleted, and the next CLOSE removes them.
            await _writer.WriteLineAsync("* NO [UNAVAILABLE] Deleted messages could not be removed now");
        }

        LeaveMailbox();
        // No untagged EXPUNGE here: CLOSE removes messages silently.
        await _writer.WriteLineAsync($"{close.Tag} OK CLOSE completed");
    }

    /// <summary>
    /// Moves the session from Selected back to Authenticated.
    /// </summary>
    private void LeaveMailbox()
    {
        _mailbox = null;
        _messages = [];
        _state = SessionState.Authenticated;
    }

    /// <summary>
    /// Answers a command that needs a selected mailbox when there is none.
    /// </summary>
    private Task RefuseWithoutMailboxAsync(string tag) =>
        _writer.WriteLineAsync(_state == SessionState.NotAuthenticated
            ? $"{tag} BAD Log in first"
            : $"{tag} BAD Select mailbox first");

    /// <summary>
    /// Checks for the \Seen flag. Flag names are case-insensitive.
    /// </summary>
    private static bool IsSeen(MessageInfo message) =>
        message.Flags.Contains(Seen, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Writes one BODY[...] item: its name, then the bytes as a literal.
    /// </summary>
    /// <param name="body">What the client asked for.</param>
    /// <param name="content">The whole message.</param>
    private async Task WriteBodyAsync(BodyItem body, ReadOnlyMemory<byte> content)
    {
        string section = "";
        if (body.HeaderFields is not null)
        {
            section = $"HEADER.FIELDS ({string.Join(' ', body.HeaderFields.Select(QuoteIfNeeded))})";
            content = HeaderFilter.Select(content.Span, body.HeaderFields);
        }

        // The response says BODY even when the request said BODY.PEEK.
        await _writer.WriteAsync($" BODY[{section}] {{{content.Length}}}\r\n");
        // Past the writer: it encodes text, and these bytes must arrive unchanged.
        // Safe because AutoFlush leaves nothing in its buffer.
        await _stream.WriteAsync(content);
    }

    /// <summary>
    /// Quotes a header field name if it has characters that mean something in IMAP, such as parentheses.
    /// </summary>
    private static string QuoteIfNeeded(string name) =>
        name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
            ? name
            : $"\"{name.Replace(@"\", @"\\").Replace("\"", "\\\"")}\"";

    /// <summary>
    /// Checks whether the client asked for this message: one matching range is enough.
    /// </summary>
    private static bool CheckUid(IReadOnlyList<UidRange> uids, uint messageUid, uint maxUid)
    {
        foreach (var uidRange in uids)
        {
            if (uidRange.Contains(messageUid, maxUid))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Reads text from the parser as UTF-8. <see cref="CommandFramer"/> turns every byte into one Latin1 char;
    /// this restores the bytes first. Not needed once the parser works on bytes.
    /// </summary>
    /// <param name="latin1">Text with one char per byte.</param>
    /// <returns>The text the client meant.</returns>
    private static string DecodeUtf8(string latin1) =>
        Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(latin1));
}
