using System.IO.Pipelines;
using System.Text;

namespace Mailroom.Imap;

/// <summary>
/// The conversation with one client: reads commands, checks whether the state allows them and answers.
/// </summary>
public class ImapSession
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
    /// Sent in the greeting and in the CAPABILITY response; must stay identical in both.
    /// </summary>
    private const string Capabilities = "IMAP4rev1";

    /// <summary>
    /// The flags every mailbox supports, as listed in the answer to SELECT.
    /// </summary>
    private const string SystemFlags = @"\Answered \Flagged \Deleted \Seen \Draft";

    private readonly CommandFramer _framer;
    private readonly Stream _stream;
    private readonly StreamWriter _writer;
    private readonly IImapAuthenticator _authenticator;
    private readonly IMailStore _store;

    private SessionState _state = SessionState.NotAuthenticated;

    /// <summary>
    /// Set by a successful LOGIN: tells the store whose mailbox to open.
    /// </summary>
    private IImapUser? _user;

    /// <summary>
    /// The selected mailbox as this client knows it; null unless the state is Selected.
    /// A message's sequence number is its position here, not in the store.
    /// </summary>
    private MailboxSnapshot? _mailbox;

    /// <summary>
    /// Creates a session; the conversation starts in <see cref="RunAsync"/>.
    /// </summary>
    /// <param name="stream">The connection. Any stream will do, so TLS needs no changes here.</param>
    /// <param name="authenticator">Checks user names and passwords.</param>
    /// <param name="store">Gives access to mail.</param>
    public ImapSession(Stream stream, IImapAuthenticator authenticator, IMailStore store)
    {
        _authenticator = authenticator;
        _store = store;
        _stream = stream;
        _writer = new StreamWriter(stream) { NewLine = "\r\n", AutoFlush = true };
        _framer = new CommandFramer(PipeReader.Create(stream), () => _writer.WriteLineAsync("+ Ready for literal data"));
    }

    /// <summary>
    /// Greets the client and serves its commands until it logs out or disconnects.
    /// </summary>
    /// <exception cref="IOException">The connection broke.</exception>
    public async Task RunAsync()
    {
        await _writer.WriteLineAsync($"* OK [CAPABILITY {Capabilities}] Mailroom ready");

        while (_state != SessionState.Logout)
        {
            string? text;
            try
            {
                text = await _framer.ReadCommandAsync();
            }
            catch (Exception ex) when (ex is LineTooLongException or LiteralTooLargeException)
            {
                // Where this command ends is unknown, so the stream cannot be resynchronized: report and close.
                await _writer.WriteLineAsync($"* BAD {ex.Message}");
                await _writer.WriteLineAsync("* BYE Closing connection");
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
                    await _writer.WriteLineAsync($"{c.Tag} OK NOOP completed");
                    break;
                case LogoutCommand c:
                    // RFC 9051 #6.1.3: untagged BYE first, then the tagged OK, then the server closes.
                    await _writer.WriteLineAsync("* BYE Mailroom logging out");
                    await _writer.WriteLineAsync($"{c.Tag} OK LOGOUT completed");
                    _state = SessionState.Logout;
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
                default:
                    // The parser returned a command this switch does not handle: a bug in Mailroom, not in the client.
                    throw new InvalidOperationException($"No handler for {command.GetType().Name}");
            }
        }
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

        IImapUser? user;
        try
        {
            user = await _authenticator.AuthenticateAsync(
                DecodeUtf8(login.User), DecodeUtf8(login.Password), CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Foreign code, so anything may come out. The details go to the log, not to the client.
            Console.Error.WriteLine($"Authenticator failed: {ex}");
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
            _mailbox = null;
            _state = SessionState.Authenticated;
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
            Console.Error.WriteLine($"Mail store failed: {ex}");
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
        _state = SessionState.Selected;

        await _writer.WriteLineAsync($"* FLAGS ({SystemFlags})");
        await _writer.WriteLineAsync($"* OK [PERMANENTFLAGS ({SystemFlags})] Flags permitted");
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
            // Flag names are case-insensitive.
            if (!messages[i].Flags.Contains(@"\Seen", StringComparer.OrdinalIgnoreCase))
                return i + 1;
        }
        return 0;
    }

    /// <summary>
    /// UID FETCH: one untagged response per message, then a single tagged one for the whole command.
    /// </summary>
    private async Task HandleUidFetchAsync(UidFetchCommand fetch)
    {
        if (_state is not (SessionState.Authenticated or SessionState.Selected))
        {
            await _writer.WriteLineAsync($"{fetch.Tag} BAD Log in first");
            return;
        }

        if (_state == SessionState.Authenticated || _mailbox is null)
        {
            await _writer.WriteLineAsync($"{fetch.Tag} BAD Select mailbox first");
            return;
        }

        bool someExpunged = false;

        for (int i = 0; i < _mailbox.Messages.Count; i++)
        {
            MessageInfo message = _mailbox.Messages[i];

            // "*" is the largest UID that exists. UidNext - 1 may belong to a message deleted long ago.
            if (!CheckUid(fetch.Uids, message.Uid, maxUid: _mailbox.Messages[^1].Uid)) continue;

            // Read before writing anything: a failure must not leave half a response behind.
            ReadOnlyMemory<byte> content = default;
            if (fetch.Items.Any(item => item is BodyItem))
            {
                ReadOnlyMemory<byte>? stored;
                try
                {
                    stored = await _store.ReadMessageAsync(
                        _user!, _mailbox.Name, _mailbox.UidValidity, message.Uid, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    // Foreign code, so anything may come out. The details go to the log, not to the client.
                    Console.Error.WriteLine($"Mail store failed: {ex}");
                    await _writer.WriteLineAsync($"{fetch.Tag} NO [UNAVAILABLE] Message is temporarily unavailable");
                    return;
                }

                if (stored is null)
                {
                    someExpunged = true;
                    continue;
                }
                content = stored.Value;
            }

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
                        // TODO: without PEEK this must also set \Seen; needs flag changes in IMailStore (UID STORE).
                        await WriteBodyAsync(body, content);
                        break;
                    default:
                        throw new InvalidOperationException($"No answer for {item.GetType().Name}");
                }
            }

            await _writer.WriteLineAsync(")");
        }

        // RFC 2180 #4.1.2: messages deleted by someone else are left out, and NO tells the client about it.
        await _writer.WriteLineAsync(someExpunged
            ? $"{fetch.Tag} NO [EXPUNGEISSUED] Some messages no longer exist"
            : $"{fetch.Tag} OK UID FETCH completed");
    }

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
