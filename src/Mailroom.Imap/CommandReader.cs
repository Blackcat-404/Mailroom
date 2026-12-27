using System.Text;

namespace Mailroom.Imap;

public class CommandReader
{
    private const string Specials = "(){%*\"\\]";

    private readonly string _text;
    private int _pos;

    public CommandReader(string text) => _text = text;

    public void ExpectSpace()
    {
        if (_pos >= _text.Length || _text[_pos] != ' ')
            throw new FormatException($"Expected space at {_pos}");
        _pos++;
    }

    // End of a command: CRLF, and nothing may follow it.
    public void ExpectCrlf()
    {
        if (_pos + 1 >= _text.Length || _text[_pos] != '\r' || _text[_pos + 1] != '\n')
            throw new FormatException($"Expected CRLF at {_pos}");
        _pos += 2;

        if (_pos != _text.Length)
            throw new FormatException($"Unexpected data after CRLF at {_pos}");
    }

    // tag (RFC 9051 #9): 1*<any ASTRING-CHAR except "+">.
    public string ReadTag()
    {
        int start = _pos;
        while (_pos < _text.Length && IsAStringChar(_text[_pos]) && _text[_pos] != '+')
            _pos++;

        if (_pos == start)
            throw new FormatException($"Expected tag at {_pos}");

        return _text[start.._pos];
    }

    public string ReadAtom()
    {
        int start = _pos;
        while (_pos < _text.Length && IsAtomChar(_text[_pos]))
            _pos++;

        if (_pos == start)
            throw new FormatException($"Expected ATOM-CHAR at {_pos}");

        return _text[start.._pos];
    }

    // quoted (RFC 9051 #9): DQUOTE *QUOTED-CHAR DQUOTE.
    // Inside, a backslash may only escape a quote or a backslash: \" and \\.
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

    // astring (RFC 9051 #9): 1*ASTRING-CHAR / string, where string = quoted / literal.
    // The first character decides which form the client sent.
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

    // literal (RFC 9051 #9): "{" number64 ["+"] "}" CRLF *CHAR8.
    // The "+" continuation for {N} is the framer's job, not the parser's:
    // by the time the parser runs, the whole command has arrived.
    // N counts octets; the framer decodes bytes as Latin1 (one char per byte), so chars match.
    public string ReadLiteral()
    {
        (long length, _) = ReadLiteralHeader();

        if (length > _text.Length - _pos)
            throw new FormatException($"Literal needs {length} chars, only {_text.Length - _pos} left");

        string value = _text.Substring(_pos, (int)length);
        _pos += (int)length;
        return value;
    }

    // The part of a literal before its data: "{" number64 ["+"] "}" CRLF.
    // Shared by ReadLiteral and CommandFramer, which sees the header before the data arrives.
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

    // sequence-set (RFC 9051 #9): ranges and single values separated by commas, e.g. 1:5,7,10:*.
    // "$" (the result of the last SEARCH) is not supported, because SEARCH is not.
    public List<UidRange> ReadUidSet()
    {
        var ranges = new List<UidRange> { ReadUidRange() };
        while (TrySkip(','))
            ranges.Add(ReadUidRange());
        return ranges;
    }

    private UidRange ReadUidRange()
    {
        uint? first = ReadUidOrStar();
        uint? last = TrySkip(':') ? ReadUidOrStar() : first;
        return new UidRange(first, last);
    }

    // seq-number (RFC 9051 #9): nz-number / "*". Returns null for "*".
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

    // A FETCH item or section name: letters, digits and dots. ReadAtom does not fit here:
    // "[" is an ATOM-CHAR, so it would swallow BODY.PEEK[HEADER.FIELDS as one atom.
    public string ReadFetchName()
    {
        int start = _pos;
        while (_pos < _text.Length && (char.IsAsciiLetterOrDigit(_text[_pos]) || _text[_pos] == '.'))
            _pos++;

        if (_pos == start)
            throw new FormatException($"Expected fetch item at {_pos}");
        return _text[start.._pos];
    }

    public void Expect(char expected)
    {
        if (!TrySkip(expected))
            throw new FormatException($"Expected '{expected}' at {_pos}");
    }

    // Steps past the character if it comes next; otherwise stays where it is.
    public bool TrySkip(char expected)
    {
        if (_pos >= _text.Length || _text[_pos] != expected)
            return false;
        _pos++;
        return true;
    }

    // ATOM-CHAR (RFC 9051 #9): any CHAR (ASCII 1-127) except SP, CTL (0-31, 127)
    // and the atom-specials listed in Specials.
    private static bool IsAtomChar(char c) =>
        c > ' ' && c < 127 && !Specials.Contains(c);

    // ASTRING-CHAR (RFC 9051 #9): ATOM-CHAR / resp-specials, i.e. "]" is also allowed.
    private static bool IsAStringChar(char c) =>
        IsAtomChar(c) || c == ']';
}
