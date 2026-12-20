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
    public void ReadAString_Throws_NotSupported_WhenLiteral()
    {
        var reader = new CommandReader("{3}");

        Assert.Throws<NotSupportedException>(() => reader.ReadAString());
    }

    [Theory]
    [InlineData("a1 LOGIN bob secret", "secret")]
    [InlineData("a1 LOGIN \"bob\" \"my secret\"", "my secret")]
    [InlineData("a1 LOGIN bob \"my secret\"", "my secret")]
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
}
