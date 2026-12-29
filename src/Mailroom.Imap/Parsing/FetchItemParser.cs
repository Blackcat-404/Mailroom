namespace Mailroom.Imap;

/// <summary>
/// Parses the item list of FETCH (RFC 9051 #9).
/// Knows only the items Mailroom can answer; any other one is reported as unsupported.
/// </summary>
internal static class FetchItemParser
{
    /// <summary>
    /// fetch-att / "(" fetch-att *(SP fetch-att) ")".
    /// </summary>
    /// <param name="reader">Positioned at the first character of the list.</param>
    /// <returns>The requested items in the client's order, without repetitions.</returns>
    /// <exception cref="FormatException">The list is invalid or contains an unsupported item.</exception>
    public static List<FetchItem> ParseItems(CommandReader reader)
    {
        // A single item may come without parentheses.
        if (!reader.TrySkip('('))
            return [ParseItem(reader)];

        var items = new List<FetchItem> { ParseItem(reader) };
        while (reader.TrySkip(' '))
            items.Add(ParseItem(reader));
        reader.Expect(')');
        // One command has room for thousands of BODY[], and each would send the whole message again.
        return [.. items.Distinct()];
    }

    /// <summary>
    /// fetch-att: one item, e.g. FLAGS or BODY.PEEK[].
    /// </summary>
    private static FetchItem ParseItem(CommandReader reader)
    {
        string name = reader.ReadFetchName();
        return name.ToUpperInvariant() switch
        {
            "UID" => new UidItem(),
            "FLAGS" => new FlagsItem(),
            "RFC822.SIZE" => new SizeItem(),
            "BODY" => ParseSection(reader, peek: false),
            "BODY.PEEK" => ParseSection(reader, peek: true),
            _ => throw new FormatException($"Unsupported fetch item: {name}"),
        };
    }

    /// <summary>
    /// section: "[" "]" or "[" "HEADER.FIELDS" SP header-list "]".
    /// </summary>
    private static BodyItem ParseSection(CommandReader reader, bool peek)
    {
        reader.Expect('[');
        if (reader.TrySkip(']'))
            return new BodyItem(peek, HeaderFields: null);

        string section = reader.ReadFetchName();
        if (!section.Equals("HEADER.FIELDS", StringComparison.OrdinalIgnoreCase))
            throw new FormatException($"Unsupported body section: {section}");

        reader.ExpectSpace();
        List<string> fields = ParseHeaderList(reader);
        reader.Expect(']');
        return new BodyItem(peek, fields);
    }

    /// <summary>
    /// header-list: "(" header-fld-name *(SP header-fld-name) ")".
    /// </summary>
    private static List<string> ParseHeaderList(CommandReader reader)
    {
        reader.Expect('(');
        var names = new List<string> { ParseHeaderName(reader) };
        while (reader.TrySkip(' '))
            names.Add(ParseHeaderName(reader));
        reader.Expect(')');
        return names;
    }

    /// <summary>
    /// header-fld-name: an astring that is also a valid header field name.
    /// </summary>
    private static string ParseHeaderName(CommandReader reader)
    {
        string name = reader.ReadAString();
        // field-name (RFC 5322 #3.6.8): printable ASCII except ":". An astring allows more, CRLF included,
        // and the name is repeated in the response, where a CRLF would forge a response line.
        if (name.Length == 0 || name.Any(c => c is <= ' ' or >= (char)127 or ':'))
            throw new FormatException("Invalid header field name");
        return name;
    }
}
