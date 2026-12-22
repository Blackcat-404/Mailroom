using System.IO.Pipelines;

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

    private SessionState _state = SessionState.NotAuthenticated;

    public ImapSession(Stream stream)
    {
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
                    // NO = refused, so the state does not change. The real check comes with the authenticator.
                    await _writer.WriteLineAsync($"{c.Tag} NO LOGIN not implemented");
                    break;
                default:
                    // The parser returned a command this switch does not handle: a bug in Mailroom, not in the client.
                    throw new InvalidOperationException($"No handler for {command.GetType().Name}");
            }
        }
    }
}
