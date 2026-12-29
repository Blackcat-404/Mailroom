namespace Mailroom.Imap.Tests;

public class FetchItemParserTests
{
    private static UidFetchCommand Parse(string arguments) =>
        Assert.IsType<UidFetchCommand>(CommandParser.Parse($"a1 UID FETCH {arguments}\r\n"));

    [Fact]
    public void ParsesUidsAndSimpleItems()
    {
        UidFetchCommand fetch = Parse("1:5,7 (UID FLAGS RFC822.SIZE)");

        Assert.Equal("a1", fetch.Tag);
        Assert.Equal([new UidRange(1, 5), new UidRange(7, 7)], fetch.Uids);
        Assert.Equal([new UidItem(), new FlagsItem(), new SizeItem()], fetch.Items);
    }

    [Fact]
    public void ParsesSingleItem_WithoutParentheses()
    {
        Assert.Equal([new FlagsItem()], Parse("7 FLAGS").Items);
    }

    [Fact]
    public void Names_AreCaseInsensitive()
    {
        var fetch = Assert.IsType<UidFetchCommand>(CommandParser.Parse("a1 uid fetch 7 (flags body.peek[])\r\n"));
        Assert.Equal([new FlagsItem(), new BodyItem(Peek: true, HeaderFields: null)], fetch.Items);
    }

    [Theory]
    [InlineData("7 BODY[]", false)]
    [InlineData("7 BODY.PEEK[]", true)]
    public void ParsesWholeBody(string arguments, bool peek)
    {
        Assert.Equal([new BodyItem(peek, HeaderFields: null)], Parse(arguments).Items);
    }

    // The three requests of Delta Chat (chatmail/core, src/imap.rs and src/imap/session.rs), header lists shortened.
    [Theory]
    [InlineData("1:* (UID RFC822.SIZE BODY.PEEK[HEADER.FIELDS (MESSAGE-ID DATE FROM)])", 3, new[] { "MESSAGE-ID", "DATE", "FROM" })]
    [InlineData("1:* (UID BODY.PEEK[HEADER.FIELDS (MESSAGE-ID)])", 2, new[] { "MESSAGE-ID" })]
    [InlineData("1:* (FLAGS BODY.PEEK[])", 2, null)]
    public void ParsesDeltaChatRequests(string arguments, int itemCount, string[]? headerFields)
    {
        List<FetchItem> items = [.. Parse(arguments).Items];

        Assert.Equal(itemCount, items.Count);
        var body = Assert.IsType<BodyItem>(items[^1]);
        Assert.True(body.Peek);
        Assert.Equal(headerFields, body.HeaderFields);
    }

    [Fact]
    public void HeaderNames_MayBeQuoted()
    {
        var body = Assert.IsType<BodyItem>(Assert.Single(Parse("7 BODY[HEADER.FIELDS (\"Date\" From)]").Items));
        Assert.Equal(["Date", "From"], body.HeaderFields);
    }

    [Theory]
    [InlineData("7")]                                       // no items
    [InlineData("7 ()")]                                    // empty list
    [InlineData("7 (FLAGS")]                                // list not closed
    [InlineData("7 (FLAGS )")]                              // trailing space
    [InlineData("7 FLAGS UID")]                             // two items without parentheses
    [InlineData("(FLAGS)")]                                 // no UIDs
    [InlineData("7 ENVELOPE")]                              // unsupported item
    [InlineData("7 BODY")]                                  // BODY without a section is BODYSTRUCTURE's sibling
    [InlineData("7 BODY[")]
    [InlineData("7 BODY[TEXT]")]                            // unsupported section
    [InlineData("7 BODY[]<0.100>")]                         // unsupported partial fetch
    [InlineData("7 BODY[HEADER.FIELDS]")]
    [InlineData("7 BODY[HEADER.FIELDS ()]")]
    [InlineData("7 BODY[HEADER.FIELDS (DATE)")]
    [InlineData("7 BODY[HEADER.FIELDS (\"\")]")]
    [InlineData("7 BODY[HEADER.FIELDS (\"Da te\")]")]
    [InlineData("7 BODY[HEADER.FIELDS (\"Date:\")]")]
    [InlineData("7 BODY[HEADER.FIELDS ({8}\r\nX\r\n* BYE)]")]   // CRLF smuggled in through a literal
    public void Throws_WhenInvalid(string arguments)
    {
        var ex = Assert.Throws<CommandParseException>(() => CommandParser.Parse($"a1 UID FETCH {arguments}\r\n"));
        Assert.Equal("a1", ex.Tag);
    }

    [Theory]
    [InlineData("a1 UID\r\n")]
    [InlineData("a1 UID NOOP\r\n")]
    public void Throws_WhenUidCommandIsUnknown(string input)
    {
        Assert.Throws<CommandParseException>(() => CommandParser.Parse(input));
    }

    [Fact]
    public void Drops_RepeatedItems()
    {
        var fetch = (UidFetchCommand)CommandParser.Parse(
            "a1 UID FETCH 1 (BODY.PEEK[] UID BODY.PEEK[] UID BODY[] " +
            "BODY.PEEK[HEADER.FIELDS (DATE)] BODY.PEEK[HEADER.FIELDS (date)] BODY.PEEK[HEADER.FIELDS (FROM)])\r\n");
        Assert.Equal(
        [
            new BodyItem(true, null), new UidItem(), new BodyItem(false, null),
            new BodyItem(true, ["DATE"]), new BodyItem(true, ["FROM"]),
        ], fetch.Items);
    }
}
