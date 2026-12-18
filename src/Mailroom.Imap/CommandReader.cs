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

    public string ReadAtom()
    {
        int start = _pos;
        while (_pos < _text.Length && IsAtomChar(_text[_pos]))
            _pos++;

        if (_pos == start)
            throw new FormatException($"Expected ATOM-CHAR at {_pos}");

        return _text[start.._pos];
    }

    public string ReadQuoted()
    {
        throw new NotImplementedException();
    }

    // ATOM-CHAR (RFC 9051 §9): any CHAR (ASCII 1-127) except SP, CTL (0-31, 127)
    // and the atom-specials listed in Specials.
    private static bool IsAtomChar(char c) =>
        c > ' ' && c < 127 && !Specials.Contains(c);
}
