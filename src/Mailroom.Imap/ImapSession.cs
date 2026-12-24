using System.IO.Pipelines;
using System.Text;

namespace Mailroom.Imap;

public class ImapSession
{
    private enum SessionState
    {
        NotAuthenticated,
        Authenticated,
        Selected,
        Logout
    }

    // Sent in the greeting and in the CAPABILITY response; must stay identical in both.
    private const string Capabilities = "IMAP4rev1";

    private readonly CommandFramer _framer;
    private readonly StreamWriter _writer;
    private readonly IImapAuthenticator _authenticator;

    private SessionState _state = SessionState.NotAuthenticated;

    // Set by a successful LOGIN; the mail store will need it to know whose mailbox to open.
    private ImapUser? _user;

    public ImapSession(Stream stream, IImapAuthenticator authenticator)
    {
        _authenticator = authenticator;
        _writer = new StreamWriter(stream) { NewLine = "\r\n", AutoFlush = true };
        _framer = new CommandFramer(PipeReader.Create(stream), () => _writer.WriteLineAsync("+ Ready for literal data"));
    }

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
                default:
                    // The parser returned a command this switch does not handle: a bug in Mailroom, not in the client.
                    throw new InvalidOperationException($"No handler for {command.GetType().Name}");
            }
        }
    }

    private async Task HandleLoginAsync(LoginCommand login)
    {
        // RFC 9051 #9, command-nonauth: valid only in Not Authenticated state.
        if (_state != SessionState.NotAuthenticated)
        {
            await _writer.WriteLineAsync($"{login.Tag} BAD Already logged in");
            return;
        }

        ImapUser? user;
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

    // CommandFramer turns every byte into one Latin1 char; restore the bytes and read them as UTF-8.
    // Not needed once the parser works on bytes.
    private static string DecodeUtf8(string latin1) =>
        Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(latin1));
}
