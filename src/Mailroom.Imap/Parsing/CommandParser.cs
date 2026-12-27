namespace Mailroom.Imap;

/// <summary>
/// Turns the text of a command into a <see cref="Command"/> object. Follows the grammar in RFC 9051 #9.
/// </summary>
public static class CommandParser
{
    /// <summary>
    /// Parses one complete command: tag SP command CRLF.
    /// </summary>
    /// <param name="text">The command including its final CRLF, as returned by <see cref="CommandFramer"/>.</param>
    /// <returns>The command, with its arguments.</returns>
    /// <exception cref="CommandParseException">The command is unknown or invalid. Carries the tag if it was read.</exception>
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
                "UID" => ParseUid(tag, reader),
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

    /// <summary>
    /// login: "LOGIN" SP userid SP password, both astring.
    /// </summary>
    private static LoginCommand ParseLogin(string tag, CommandReader reader)
    {
        reader.ExpectSpace();
        string user = reader.ReadAString();
        reader.ExpectSpace();
        string password = reader.ReadAString();
        return new LoginCommand(tag, user, password);
    }

    /// <summary>
    /// select: "SELECT" SP mailbox.
    /// </summary>
    private static SelectCommand ParseSelect(string tag, CommandReader reader)
    {
        reader.ExpectSpace();
        return new SelectCommand(tag, ParseMailbox(reader));
    }

    /// <summary>
    /// uid: "UID" SP followed by a command that takes UIDs instead of sequence numbers.
    /// </summary>
    private static UidFetchCommand ParseUid(string tag, CommandReader reader)
    {
        reader.ExpectSpace();
        string name = reader.ReadAtom();
        return name.ToUpperInvariant() switch
        {
            "FETCH" => ParseUidFetch(tag, reader),
            _ => throw new FormatException($"Unknown command: UID {name}"),
        };
    }

    /// <summary>
    /// The arguments of UID FETCH: SP sequence-set SP items.
    /// </summary>
    private static UidFetchCommand ParseUidFetch(string tag, CommandReader reader)
    {
        reader.ExpectSpace();
        List<UidRange> uids = reader.ReadUidSet();
        reader.ExpectSpace();
        return new UidFetchCommand(tag, uids, FetchItemParser.ParseItems(reader));
    }

    /// <summary>
    /// mailbox: "INBOX" / astring. INBOX is case-insensitive, other names are kept as they are.
    /// </summary>
    private static string ParseMailbox(CommandReader reader)
    {
        string name = reader.ReadAString();
        return name.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? "INBOX" : name;
    }
}
