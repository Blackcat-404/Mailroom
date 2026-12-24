namespace Mailroom.Imap.Tests;

public class CommandParserTests
{
    [Fact]
    public void Parses_Capability()
    {
        Assert.Equal(new CapabilityCommand("a1"), CommandParser.Parse("a1 CAPABILITY\r\n"));
    }

    [Fact]
    public void Parses_Noop()
    {
        Assert.Equal(new NoopCommand("a1"), CommandParser.Parse("a1 NOOP\r\n"));
    }

    [Fact]
    public void Parses_Logout()
    {
        Assert.Equal(new LogoutCommand("a1"), CommandParser.Parse("a1 LOGOUT\r\n"));
    }

    [Theory]
    [InlineData("a1 noop\r\n")]
    [InlineData("a1 Noop\r\n")]
    [InlineData("a1 nOoP\r\n")]
    public void CommandName_IsCaseInsensitive(string input)
    {
        Assert.Equal(new NoopCommand("a1"), CommandParser.Parse(input));
    }

    [Theory]
    [InlineData("a1 LOGIN bob secret\r\n", "secret")]
    [InlineData("a1 login bob secret\r\n", "secret")]
    [InlineData("a1 LOGIN \"bob\" \"my secret\"\r\n", "my secret")]
    [InlineData("a1 LOGIN bob {9}\r\nmy secret\r\n", "my secret")]
    public void Parses_Login(string input, string expectedPassword)
    {
        var command = CommandParser.Parse(input);

        Assert.Equal(new LoginCommand("a1", "bob", expectedPassword), command);
    }

    [Theory]
    [InlineData("a]1 NOOP\r\n", "a]1")]   // "]" is allowed in a tag
    [InlineData("A0001 NOOP\r\n", "A0001")]
    [InlineData("1.2 NOOP\r\n", "1.2")]
    public void Tag_IsReadByTagRules(string input, string expectedTag)
    {
        Assert.Equal(expectedTag, CommandParser.Parse(input).Tag);
    }

    [Theory]
    [InlineData("")]                           // empty line
    [InlineData("a1 NOOP")]                    // no CRLF
    [InlineData("a1 NOOP\n")]                  // bare LF
    [InlineData("a1 NOOP extra\r\n")]          // garbage after the command
    [InlineData("a1 NOOP\r\nextra")]           // data after CRLF
    [InlineData("a1 FOO\r\n")]                 // unknown command
    [InlineData("a+1 NOOP\r\n")]               // "+" is not allowed in a tag
    [InlineData("a1  NOOP\r\n")]               // two spaces
    [InlineData("a1 LOGIN bob\r\n")]           // missing password
    [InlineData("a1 LOGIN bob secret x\r\n")]  // extra argument
    [InlineData("a1 SELECT\r\n")]              // missing mailbox
    [InlineData("a1 SELECT a b\r\n")]          // extra argument
    public void Throws_WhenInvalid(string input)
    {
        Assert.Throws<CommandParseException>(() => CommandParser.Parse(input));
    }

    [Theory]
    [InlineData("a1 SELECT INBOX\r\n", "INBOX")]
    [InlineData("a1 select inBox\r\n", "INBOX")]              // INBOX in any case
    [InlineData("a1 SELECT \"inbox\"\r\n", "INBOX")]          // also when quoted
    [InlineData("a1 SELECT Drafts\r\n", "Drafts")]           // other names keep their case
    [InlineData("a1 SELECT \"My Folder\"\r\n", "My Folder")]
    [InlineData("a1 SELECT {9}\r\nMy Folder\r\n", "My Folder")]
    public void Parses_Select(string input, string mailbox)
    {
        Assert.Equal(new SelectCommand("a1", mailbox), CommandParser.Parse(input));
    }

    // The session answers "<tag> BAD" when the tag was read, "* BAD" when it was not.
    [Theory]
    [InlineData("a3 FOO\r\n", "a3")]             // unknown command
    [InlineData("a1 NOOP x\r\n", "a1")]          // error after the command name
    [InlineData("a1 LOGIN bob\r\n", "a1")]       // error inside the arguments
    [InlineData("\r\n", null)]                   // no tag at all
    [InlineData("+1 NOOP\r\n", null)]            // tag cannot start with "+"
    public void Exception_CarriesTag_WhenItWasRead(string input, string? expectedTag)
    {
        var ex = Assert.Throws<CommandParseException>(() => CommandParser.Parse(input));
        Assert.Equal(expectedTag, ex.Tag);
    }
}
