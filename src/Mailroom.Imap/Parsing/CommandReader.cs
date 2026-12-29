using System.Text;

namespace Mailroom.Imap;

/// <summary>
/// Reads the small pieces of a command: atoms, strings, numbers. Keeps a position in the text;
/// every method reads from it and moves past what it has read.
/// Methods throw <see cref="FormatException"/> when the text does not match.
/// </summary>
public class CommandReader
{
    /// <summary>
    /// Characters that may not appear in an atom (atom-specials, RFC 9051 #9), besides space and control characters.
    /// </summary>
    private const string Specials = "(){%*\"\\]";

    private readonly string _text;

    /// <summary>
    /// Index of the next character to read.
    /// </summary>
    private int _pos;

    /// <summary>
    /// Creates a reader positioned at the start of the text.
    /// </summary>
    /// <param name="text">A command as returned by <see cref="CommandFramer"/>: one char per byte.</param>
    public CommandReader(string text) => _text = text;

    /// <summary>
    /// Steps past one space.
    /// </summary>
    /// <exception cref="FormatException">The next character is not a space.</exception>
    public void ExpectSpace()
    {
        if (_pos >= _text.Length || _text[_pos] != ' ')
            throw new FormatException($"Expected space at {_pos}");
        _pos++;
    }

    /// <summary>
    /// Steps past the CRLF that ends the command. Nothing may follow it.
    /// </summary>
    /// <exception cref="FormatException">There is no CRLF, or something follows it.</exception>
    public void ExpectCrlf()
    {
        if (_pos + 1 >= _text.Length || _text[_pos] != '\r' || _text[_pos + 1] != '\n')
            throw new FormatException($"Expected CRLF at {_pos}");
        _pos += 2;

        if (_pos != _text.Length)
            throw new FormatException($"Unexpected data after CRLF at {_pos}");
    }

    /// <summary>
    /// Reads a tag (RFC 9051 #9): one or more ASTRING-CHAR except "+".
    /// </summary>
    /// <exception cref="FormatException">There is no tag at this position.</exception>
    public string ReadTag()
    {
        int start = _pos;
        while (_pos < _text.Length && IsAStringChar(_text[_pos]) && _text[_pos] != '+')
            _pos++;

        if (_pos == start)
            throw new FormatException($"Expected tag at {_pos}");

        return _text[start.._pos];
    }

    /// <summary>
    /// Reads an atom (RFC 9051 #9): one or more ATOM-CHAR.
    /// </summary>
    /// <exception cref="FormatException">There is no atom at this position.</exception>
    public string ReadAtom()
    {
        int start = _pos;
        while (_pos < _text.Length && IsAtomChar(_text[_pos]))
            _pos++;

        if (_pos == start)
            throw new FormatException($"Expected ATOM-CHAR at {_pos}");

        return _text[start.._pos];
    }

    /// <summary>
    /// Reads a quoted string (RFC 9051 #9): DQUOTE *QUOTED-CHAR DQUOTE.
    /// Inside, a backslash may only escape a quote or a backslash: \" and \\.
    /// </summary>
    /// <returns>The content without the quotes, escapes resolved.</returns>
    /// <exception cref="FormatException">The string is not closed, or contains CR, LF or an invalid escape.</exception>
    public string ReadQuoted()
    {
        if (_pos >= _text.Length || _text[_pos] != '"')
            throw new FormatException($"Expected opening quote at {_pos}");
        _pos++; // step past the opening quote

        var value = new StringBuilder();

        while (_pos < _text.Length)
        {
            char c = _text[_pos];

            if (c == '"')
            {
                _pos++; // step past the closing quote
                return value.ToString();
            }

            if (c is '\r' or '\n')
                throw new FormatException($"CR or LF inside quoted string at {_pos}");

            if (c == '\\')
            {
                // The escaped character must exist and be one of the quoted-specials.
                if (_pos + 1 >= _text.Length || _text[_pos + 1] is not ('"' or '\\'))
                    throw new FormatException($"Invalid escape at {_pos}");

                value.Append(_text[_pos + 1]);
                _pos += 2; // skip the backslash and the escaped character
                continue;
            }

            value.Append(c);
            _pos++;
        }

        throw new FormatException("Expected closing quote");
    }

    /// <summary>
    /// Reads an astring (RFC 9051 #9): plain characters, a quoted string or a literal.
    /// The first character decides which form the client sent.
    /// </summary>
    /// <returns>The value; the caller does not see which form was used.</returns>
    /// <exception cref="FormatException">None of the three forms starts here, or the string is invalid.</exception>
    public string ReadAString()
    {
        if (_pos >= _text.Length)
            throw new FormatException($"Expected AString at {_pos}");

        if (_text[_pos] == '"')
            return ReadQuoted();
        else if (IsAStringChar(_text[_pos]))
        {
            int start = _pos;
            while (_pos < _text.Length && IsAStringChar(_text[_pos]))
                _pos++;

            return _text[start.._pos];
        }
        else if (_text[_pos] == '{')
            return ReadLiteral();

        throw new FormatException($"Unexpected character at {_pos}");
    }

    /// <summary>
    /// Reads a literal with its data (RFC 9051 #9): "{" number64 ["+"] "}" CRLF *CHAR8.
    /// The "+" continuation is the framer's job: by the time the parser runs, the whole command has arrived.
    /// N counts octets; the framer decodes bytes as Latin1 (one char per byte), so chars match.
    /// </summary>
    /// <returns>The data.</returns>
    /// <exception cref="FormatException">The header is invalid, or there is less data than it announces.</exception>
    public string ReadLiteral()
    {
        (long length, _) = ReadLiteralHeader();

        if (length > _text.Length - _pos)
            throw new FormatException($"Literal needs {length} chars, only {_text.Length - _pos} left");

        string value = _text.Substring(_pos, (int)length);
        _pos += (int)length;
        return value;
    }

    /// <summary>
    /// Reads the part of a literal before its data: "{" number64 ["+"] "}" CRLF.
    /// Shared by <see cref="ReadLiteral"/> and <see cref="CommandFramer"/>, which sees the header before the data arrives.
    /// </summary>
    /// <returns>The announced length, and whether the form was {N+} (non-synchronizing).</returns>
    /// <exception cref="FormatException">There is no valid header at this position.</exception>
    public (long Length, bool NonSync) ReadLiteralHeader()
    {
        if (_pos >= _text.Length || _text[_pos] != '{')
            throw new FormatException($"Expected '{{' at {_pos}");
        _pos++; // step past "{"

        int digitsStart = _pos;
        while (_pos < _text.Length && char.IsAsciiDigit(_text[_pos]))
            _pos++;

        if (_pos == digitsStart)
            throw new FormatException($"Expected literal length at {_pos}");

        if (!long.TryParse(_text[digitsStart.._pos], out long length))
            throw new FormatException($"Literal length is too large at {digitsStart}");

        bool nonSync = false;
        if (_pos < _text.Length && _text[_pos] == '+')
        {
            nonSync = true;
            _pos++; // non-synchronizing literal
        }

        if (_pos >= _text.Length || _text[_pos] != '}')
            throw new FormatException($"Expected '}}' at {_pos}");
        _pos++; // step past "}"

        if (_pos + 1 >= _text.Length || _text[_pos] != '\r' || _text[_pos + 1] != '\n')
            throw new FormatException($"Expected CRLF at {_pos}");
        _pos += 2; // step past CRLF

        return (length, nonSync);
    }

    /// <summary>
    /// Reads a sequence-set (RFC 9051 #9): ranges and single values separated by commas, e.g. 1:5,7,10:*.
    /// "$" (the result of the last SEARCH) is not supported, because SEARCH is not.
    /// </summary>
    /// <returns>The ranges in the order the client sent them.</returns>
    /// <exception cref="FormatException">The set is invalid.</exception>
    public List<UidRange> ReadUidSet()
    {
        var ranges = new List<UidRange> { ReadUidRange() };
        while (TrySkip(','))
            ranges.Add(ReadUidRange());
        return ranges;
    }

    /// <summary>
    /// Reads one element of a UID set: 7, * or 1:5.
    /// </summary>
    private UidRange ReadUidRange()
    {
        uint? first = ReadUidOrStar();
        uint? last = TrySkip(':') ? ReadUidOrStar() : first;
        return new UidRange(first, last);
    }

    /// <summary>
    /// Reads a seq-number (RFC 9051 #9): nz-number / "*".
    /// </summary>
    /// <returns>The number, or null for "*".</returns>
    private uint? ReadUidOrStar()
    {
        if (TrySkip('*'))
            return null;

        int start = _pos;
        while (_pos < _text.Length && char.IsAsciiDigit(_text[_pos]))
            _pos++;

        // nz-number: 32 bits, no leading zero, which also rules out 0 itself.
        if (_pos == start || _text[start] == '0' || !uint.TryParse(_text[start.._pos], out uint uid))
            throw new FormatException($"Expected UID at {start}");
        return uid;
    }

    /// <summary>
    /// Reads a FETCH item or section name: letters, digits and dots. <see cref="ReadAtom"/> does not fit here:
    /// "[" is an ATOM-CHAR, so it would swallow BODY.PEEK[HEADER.FIELDS as one atom.
    /// </summary>
    /// <exception cref="FormatException">There is no name at this position.</exception>
    public string ReadFetchName()
    {
        int start = _pos;
        while (_pos < _text.Length && (char.IsAsciiLetterOrDigit(_text[_pos]) || _text[_pos] == '.'))
            _pos++;

        if (_pos == start)
            throw new FormatException($"Expected fetch item at {_pos}");
        return _text[start.._pos];
    }

    /// <summary>
    /// Reads the flags of STORE (RFC 9051 #9): "(" [flag *(SP flag)] ")", or at least one flag without parentheses.
    /// </summary>
    /// <returns>The flags in the client's order; empty for "()".</returns>
    /// <exception cref="FormatException">The list is invalid.</exception>
    public List<string> ReadFlags()
    {
        bool inParentheses = TrySkip('(');
        // "FLAGS ()" is valid and clears all flags.
        if (inParentheses && TrySkip(')'))
            return [];

        var flags = new List<string> { ReadFlag() };
        while (TrySkip(' '))
            flags.Add(ReadFlag());

        if (inParentheses)
            Expect(')');
        return flags;
    }

    /// <summary>
    /// Reads one flag: \Seen or a keyword such as $Junk. The backslash is not an ATOM-CHAR, so it is read separately.
    /// </summary>
    private string ReadFlag() =>
        TrySkip('\\') ? '\\' + ReadAtom() : ReadAtom();

    /// <summary>
    /// Steps past the given character.
    /// </summary>
    /// <param name="expected">The character that must come next.</param>
    /// <exception cref="FormatException">Another character comes next.</exception>
    public void Expect(char expected)
    {
        if (!TrySkip(expected))
            throw new FormatException($"Expected '{expected}' at {_pos}");
    }

    /// <summary>
    /// Steps past the given character if it comes next; otherwise stays where it is.
    /// </summary>
    /// <param name="expected">The character to look for.</param>
    /// <returns>True when the character was there.</returns>
    public bool TrySkip(char expected)
    {
        if (_pos >= _text.Length || _text[_pos] != expected)
            return false;
        _pos++;
        return true;
    }

    /// <summary>
    /// ATOM-CHAR (RFC 9051 #9): any CHAR (ASCII 1-127) except SP, CTL (0-31, 127)
    /// and the atom-specials listed in <see cref="Specials"/>.
    /// </summary>
    private static bool IsAtomChar(char c) =>
        c > ' ' && c < 127 && !Specials.Contains(c);

    /// <summary>
    /// ASTRING-CHAR (RFC 9051 #9): ATOM-CHAR / resp-specials, i.e. "]" is also allowed.
    /// </summary>
    private static bool IsAStringChar(char c) =>
        IsAtomChar(c) || c == ']';
}
