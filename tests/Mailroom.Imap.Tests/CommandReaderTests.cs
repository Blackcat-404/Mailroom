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
}
