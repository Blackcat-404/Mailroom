namespace Mailroom.Imap;

public static class CommandParser
{
    // command (RFC 9051 #9): tag SP (command-any / command-auth /
    //                         command-nonauth / command-select) CRLF
    // Parses one complete command, including its final CRLF.
    public static Command Parse(string text)
    {
        var reader = new CommandReader(text);

        string tag;
        try
        {
            tag = reader.ReadTag();
        }
        catch (FormatException ex)
        {
            throw new CommandParseException(null, ex.Message, ex);
        }

        try
        {
            reader.ExpectSpace();
            string name = reader.ReadAtom();

            // Command names are case-insensitive (RFC 9051 #9, note 1).
            // Invariant culture: plain ToUpper() depends on the system language.
            Command command = name.ToUpperInvariant() switch
            {
                "CAPABILITY" => new CapabilityCommand(tag),
                "NOOP" => new NoopCommand(tag),
                "LOGOUT" => new LogoutCommand(tag),
                "LOGIN" => ParseLogin(tag, reader),
                "SELECT" => ParseSelect(tag, reader),
                _ => throw new FormatException($"Unknown command: {name}"),
            };

            reader.ExpectCrlf();
            return command;
        }
        catch (FormatException ex)
        {
            throw new CommandParseException(tag, ex.Message, ex);
        }
    }

    // login (RFC 9051 #9): "LOGIN" SP userid SP password, both astring.
    private static LoginCommand ParseLogin(string tag, CommandReader reader)
    {
        reader.ExpectSpace();
        string user = reader.ReadAString();
        reader.ExpectSpace();
        string password = reader.ReadAString();
        return new LoginCommand(tag, user, password);
    }

    // select (RFC 9051 #9): "SELECT" SP mailbox.
    private static SelectCommand ParseSelect(string tag, CommandReader reader)
    {
        reader.ExpectSpace();
        return new SelectCommand(tag, ParseMailbox(reader));
    }

    // mailbox (RFC 9051 #9): "INBOX" / astring. INBOX is case-insensitive, other names are kept as they are.
    private static string ParseMailbox(CommandReader reader)
    {
        string name = reader.ReadAString();
        return name.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? "INBOX" : name;
    }
}
