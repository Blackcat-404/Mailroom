namespace Mailroom.Imap.Tests;

public class CommandReaderTests
{
    [Theory]
    [InlineData("a1 LOGIN bob", "a1")]
    [InlineData("a1\tLOGIN", "a1")]
    [InlineData("LOGOUT", "LOGOUT")]
    [InlineData("a1(x)", "a1")]
    [InlineData("bob@example.org x", "bob@example.org")]
    [InlineData("BODY.PEEK[HEADER.FIELDS (From)]", "BODY.PEEK[HEADER.FIELDS")]
    public void ReadAtom_ReturnsAtom(string input, string expected)
    {
        var reader = new CommandReader(input);

        Assert.Equal(expected, reader.ReadAtom());
    }

    [Theory]
    [InlineData(" LOGIN")]
    [InlineData("\"bob\"")]
    [InlineData("")]
    [InlineData("ок")]
    [InlineData("€")]
    public void ReadAtom_Throws_WhenNoAtomChar(string input)
    {
        var reader = new CommandReader(input);

        Assert.Throws<FormatException>(() => reader.ReadAtom());
    }

    [Fact]
    public void ReadAtom_ReadsAtomsSeparatedBySpaces()
    {
        var reader = new CommandReader("a1 LOGIN bob");

        string tag = reader.ReadAtom();
        reader.ExpectSpace();
        string command = reader.ReadAtom();
        reader.ExpectSpace();
        string user = reader.ReadAtom();

        Assert.Equal("a1", tag);
        Assert.Equal("LOGIN", command);
        Assert.Equal("bob", user);
    }

    [Fact]
    public void ReadAtom_Throws_AtEndOfText()
    {
        var reader = new CommandReader("a1");
        reader.ReadAtom();

        Assert.Throws<FormatException>(() => reader.ReadAtom());
    }

    [Fact]
    public void ReadAtom_Throws_WhenAtomIsEmptyInTheMiddle()
    {
        var reader = new CommandReader("a1  LOGIN");
        reader.ReadAtom();
        reader.ExpectSpace();

        Assert.Throws<FormatException>(() => reader.ReadAtom());
    }

    [Fact]
    public void ExpectSpace_Throws_WhenNoSpace()
    {
        var reader = new CommandReader("a1LOGIN");

        Assert.Throws<FormatException>(() => reader.ExpectSpace());
    }

    [Fact]
    public void ExpectSpace_Throws_AtEndOfText()
    {
        var reader = new CommandReader("a1");
        reader.ReadAtom();

        Assert.Throws<FormatException>(() => reader.ExpectSpace());
    }

    [Theory]
    [InlineData("\"my secret\"", "my secret")]
    [InlineData("\"\"", "")]
    [InlineData("\"ок\"", "ок")]
    [InlineData("\"say \\\"hi\\\"\"", "say \"hi\"")]   // "say \"hi\""  -> say "hi"
    [InlineData("\"C:\\\\dir\"", "C:\\dir")]           // "C:\\dir"     -> C:\dir
    [InlineData("\"\\\\\"", "\\")]                     // "\\"          -> \
    [InlineData("\"\\\"\"", "\"")]                     // "\""          -> "
    public void ReadQuoted_ReturnsContent(string input, string expected)
    {
        var reader = new CommandReader(input);

        string value = reader.ReadQuoted();

        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("bob")]
    [InlineData("")]
    [InlineData("\"my secret")]
    [InlineData("\"a\r\nb\"")]
    [InlineData("\"a\nb\"")]
    [InlineData("\"a\\b\"")]    // "a\b"   backslash before a non-special
    [InlineData("\"abc\\")]     // "abc\   backslash at the end of text
    [InlineData("\"abc\\\"")]   // "abc\"  escaped quote, so no closing quote
    public void ReadQuoted_Throws_WhenInvalid(string input)
    {
        var reader = new CommandReader(input);

        Assert.Throws<FormatException>(() => reader.ReadQuoted());
    }

    [Fact]
    public void ReadQuoted_MovesPastClosingQuote()
    {
        var reader = new CommandReader("\"bob\" x");

        string value = reader.ReadQuoted();
        reader.ExpectSpace();
        string next = reader.ReadAtom();

        Assert.Equal("bob", value);
        Assert.Equal("x", next);
    }

    [Theory]
    [InlineData("bob secret", "bob")]
    [InlineData("\"my secret\"", "my secret")]
    [InlineData("\"say \\\"hi\\\"\"", "say \"hi\"")]   // "say \"hi\""  -> say "hi"
    [InlineData("folder] x", "folder]")]               // ] is allowed in astring, not in atom
    [InlineData("]abc", "]abc")]
    public void ReadAString_ReturnsAString(string input, string expected)
    {
        var reader = new CommandReader(input);

        string astring = reader.ReadAString();

        Assert.Equal(expected, astring);
    }

    [Theory]
    [InlineData(" bob")]
    [InlineData("(bob)")]
    [InlineData("")]
    public void ReadAString_Throws_WhenInvalid(string input)
    {
        var reader = new CommandReader(input);

        Assert.Throws<FormatException>(() => reader.ReadAString());
    }

    [Fact]
    public void ReadAString_ReadsLiteral()
    {
        var reader = new CommandReader("{3}\r\nbob");

        Assert.Equal("bob", reader.ReadAString());
    }

    [Theory]
    [InlineData("{3}\r\nbob", "bob")]
    [InlineData("{0}\r\n", "")]
    [InlineData("{5}\r\na\r\nbc", "a\r\nbc")]    // CRLF inside a literal is fine
    [InlineData("{4}\r\na\"b\\", "a\"b\\")]      // no escaping inside a literal
    [InlineData("{3+}\r\nbob", "bob")]           // non-synchronizing literal
    public void ReadLiteral_ReturnsContent(string input, string expected)
    {
        var reader = new CommandReader(input);

        string value = reader.ReadLiteral();

        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("bob")]                          // no "{"
    [InlineData("")]
    [InlineData("{}\r\nbob")]                    // no digits
    [InlineData("{x}\r\nbob")]                   // not a digit
    [InlineData("{3\r\nbob")]                    // no "}"
    [InlineData("{3")]                           // text ends inside the length
    [InlineData("{3}bob")]                       // no CRLF
    [InlineData("{3}\nbob")]                     // bare LF
    [InlineData("{3}\r")]                        // text ends inside CRLF
    [InlineData("{5}\r\nbob")]                   // fewer chars than declared
    [InlineData("{99999999999999999999}\r\n")]   // does not fit in a long
    public void ReadLiteral_Throws_WhenInvalid(string input)
    {
        var reader = new CommandReader(input);

        Assert.Throws<FormatException>(() => reader.ReadLiteral());
    }

    [Theory]
    [InlineData("{6}\r\n", 6, false)]
    [InlineData("{6+}\r\n", 6, true)]
    [InlineData("{0}\r\n", 0, false)]
    [InlineData("{4000000000}\r\n", 4000000000, false)]   // no data needed: only the header is read
    public void ReadLiteralHeader_ReturnsLengthAndForm(string input, long length, bool nonSync)
    {
        var reader = new CommandReader(input);
        Assert.Equal((length, nonSync), reader.ReadLiteralHeader());
    }

    [Theory]
    [InlineData("x{6}\r\n")]     // reads from the current position, does not search
    [InlineData("{6}")]          // no CRLF
    [InlineData("{6} \r\n")]     // something between "}" and CRLF
    [InlineData("{+}\r\n")]      // no digits
    public void ReadLiteralHeader_Throws_WhenInvalid(string input)
    {
        var reader = new CommandReader(input);
        Assert.Throws<FormatException>(() => reader.ReadLiteralHeader());
    }

    [Fact]
    public void ReadLiteral_MovesPastContent()
    {
        var reader = new CommandReader("{9}\r\nmy secret x");

        string value = reader.ReadLiteral();
        reader.ExpectSpace();
        string next = reader.ReadAtom();

        Assert.Equal("my secret", value);
        Assert.Equal("x", next);
    }

    [Theory]
    [InlineData("a1 LOGIN bob secret", "secret")]
    [InlineData("a1 LOGIN \"bob\" \"my secret\"", "my secret")]
    [InlineData("a1 LOGIN bob \"my secret\"", "my secret")]
    [InlineData("a1 LOGIN bob {9}\r\nmy secret", "my secret")]
    public void ReadsLogin_InAnyStringForm(string input, string expectedPassword)
    {
        var reader = new CommandReader(input);

        string tag = reader.ReadAtom();
        reader.ExpectSpace();
        string command = reader.ReadAtom();
        reader.ExpectSpace();
        string user = reader.ReadAString();
        reader.ExpectSpace();
        string password = reader.ReadAString();

        Assert.Equal("a1", tag);
        Assert.Equal("LOGIN", command);
        Assert.Equal("bob", user);
        Assert.Equal(expectedPassword, password);
    }

    // null stands for "*".
    public static TheoryData<string, UidRange[]> UidSets => new()
    {
        { "7", [new(7, 7)] },
        { "1:5", [new(1, 5)] },
        { "4:2", [new(4, 2)] },     // order is kept, Contains deals with it
        { "*", [new(null, null)] },
        { "10:*", [new(10, null)] },
        { "*:4", [new(null, 4)] },
        { "4294967295", [new(uint.MaxValue, uint.MaxValue)] },
        { "1:5,7,10:*", [new(1, 5), new(7, 7), new(10, null)] },
    };

    [Theory]
    [MemberData(nameof(UidSets))]
    public void ReadUidSet_ReturnsRanges(string input, UidRange[] expected)
    {
        Assert.Equal(expected, new CommandReader(input).ReadUidSet());
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]            // UIDs start from 1
    [InlineData("07")]           // no leading zeros
    [InlineData("4294967296")]   // does not fit into 32 bits
    [InlineData("1:")]
    [InlineData(":5")]
    [InlineData("1,")]
    [InlineData(",1")]
    [InlineData("1,,2")]
    [InlineData("$")]
    public void ReadUidSet_Throws_WhenInvalid(string input)
    {
        Assert.Throws<FormatException>(() => new CommandReader(input).ReadUidSet());
    }

    [Fact]
    public void ReadUidSet_StopsAfterTheSet()
    {
        var reader = new CommandReader("1:5,7 FLAGS");
        reader.ReadUidSet();
        reader.ExpectSpace();
        Assert.Equal("FLAGS", reader.ReadAtom());
    }
}
