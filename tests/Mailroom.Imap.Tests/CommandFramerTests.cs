using System.IO.Pipelines;
using System.Text;

namespace Mailroom.Imap.Tests;

public class CommandFramerTests
{
    // How many times the framer asked for a "+" continuation. xUnit creates a new instance
    // of this class for every test, so each test starts from zero.
    private int _continuations;

    private Task CountContinuation()
    {
        _continuations++;
        return Task.CompletedTask;
    }

    // All input at once, then the connection closes.
    private CommandFramer FromText(string text) =>
        new(PipeReader.Create(new MemoryStream(Encoding.Latin1.GetBytes(text))), CountContinuation);

    // Delivers one piece, as TCP does. The test token lets xUnit cancel a hung test.
    private static async Task WriteAsync(Pipe pipe, string piece) =>
        await pipe.Writer.WriteAsync(Encoding.Latin1.GetBytes(piece), TestContext.Current.CancellationToken);

    [Fact]
    public async Task ReturnsCommand_WithCrlf()
    {
        var framer = FromText("a1 NOOP\r\n");
        Assert.Equal("a1 NOOP\r\n", await framer.ReadCommandAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReturnsCommands_OneByOne_WhenTheyArriveTogether()
    {
        var framer = FromText("a1 NOOP\r\na2 LOGOUT\r\n");
        Assert.Equal("a1 NOOP\r\n", await framer.ReadCommandAsync(TestContext.Current.CancellationToken));
        Assert.Equal("a2 LOGOUT\r\n", await framer.ReadCommandAsync(TestContext.Current.CancellationToken));
        Assert.Null(await framer.ReadCommandAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReturnsNull_WhenConnectionIsClosed()
    {
        var framer = FromText("");
        Assert.Null(await framer.ReadCommandAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReturnsNull_WhenConnectionClosesMidLine()
    {
        var framer = FromText("a1 NOO");
        Assert.Null(await framer.ReadCommandAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WaitsForTheRest_WhenCommandArrivesInPieces()
    {
        var pipe = new Pipe();
        var framer = new CommandFramer(pipe.Reader, CountContinuation);

        await WriteAsync(pipe, "a1 NO");
        Task<string?> read = framer.ReadCommandAsync(TestContext.Current.CancellationToken);
        Assert.False(read.IsCompleted);  // no CRLF yet: still waiting

        // CR and LF in different pieces: the split must not hide the line end.
        await WriteAsync(pipe, "OP\r");
        Assert.False(read.IsCompleted);

        await WriteAsync(pipe, "\n");
        Assert.Equal("a1 NOOP\r\n", await read);
    }

    [Fact]
    public async Task ReadsShortCommand_AfterLongLineArrivedInPieces()
    {
        // The long line leaves a large scan offset behind; the next command must start from zero.
        var pipe = new Pipe();
        var framer = new CommandFramer(pipe.Reader, CountContinuation);

        // Write before reading: the framer then scans this piece at once and remembers the offset.
        string longLine = "a1 LOGIN bob " + new string('x', 100);
        await WriteAsync(pipe, longLine);
        Task<string?> read = framer.ReadCommandAsync(TestContext.Current.CancellationToken);
        Assert.False(read.IsCompleted);
        await WriteAsync(pipe, "\r\n");
        Assert.Equal(longLine + "\r\n", await read);

        await WriteAsync(pipe, "a2 NOOP\r\n");
        Assert.Equal("a2 NOOP\r\n", await framer.ReadCommandAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Throws_WhenLineExceedsLimit()
    {
        var framer = FromText(new string('a', 70000));
        await Assert.ThrowsAsync<LineTooLongException>(() => framer.ReadCommandAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadsLineUnderLimit_WhenNextCommandArrivesInTheSameChunk()
    {
        // The limit applies to one line, not to everything buffered: 65000 + 1015 bytes together is fine.
        // No writer threshold: by default a Pipe holds writes over 64 KiB until the reader catches up.
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0));
        var framer = new CommandFramer(pipe.Reader, CountContinuation);

        string first = "a1 LOGIN bob " + new string('x', 65000 - 15) + "\r\n";
        string second = "a2 LOGIN bob " + new string('y', 1000) + "\r\n";
        await WriteAsync(pipe, first + second);

        Assert.Equal(first, await framer.ReadCommandAsync(TestContext.Current.CancellationToken));
        Assert.Equal(second, await framer.ReadCommandAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task BareLf_IsNotALineEnd()
    {
        var framer = FromText("a1 NOOP\na2 NOOP\r\n");
        Assert.Equal("a1 NOOP\na2 NOOP\r\n", await framer.ReadCommandAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MapsEveryByteToOneChar()
    {
        // "ок" in UTF-8 is 4 bytes; Latin1 keeps one char per byte so literal lengths match.
        byte[] bytes = [.. Encoding.ASCII.GetBytes("a1 "), .. Encoding.UTF8.GetBytes("ок"), (byte)'\r', (byte)'\n'];
        var framer = new CommandFramer(PipeReader.Create(new MemoryStream(bytes)), CountContinuation);

        string? text = await framer.ReadCommandAsync(TestContext.Current.CancellationToken);

        Assert.Equal(bytes.Length, text!.Length);
    }

    [Fact]
    public async Task SyncLiteral_RequestsContinuation_AndReadsData()
    {
        var framer = FromText("a1 LOGIN bob {6}\r\nsecret\r\n");

        Assert.Equal("a1 LOGIN bob {6}\r\nsecret\r\n", await framer.ReadCommandAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, _continuations);
    }

    [Fact]
    public async Task NonSyncLiteral_DoesNotRequestContinuation()
    {
        var framer = FromText("a1 LOGIN bob {6+}\r\nsecret\r\n");

        Assert.Equal("a1 LOGIN bob {6+}\r\nsecret\r\n", await framer.ReadCommandAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, _continuations);
    }

    [Fact]
    public async Task ReadsSeveralLiterals_InOneCommand()
    {
        var framer = FromText("a1 LOGIN {3}\r\nbob {6}\r\nsecret\r\n");

        Assert.Equal("a1 LOGIN {3}\r\nbob {6}\r\nsecret\r\n", await framer.ReadCommandAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, _continuations);
    }

    [Fact]
    public async Task CrlfInsideLiteral_DoesNotEndTheCommand()
    {
        var framer = FromText("a1 LOGIN bob {4}\r\na\r\nb\r\na2 NOOP\r\n");

        Assert.Equal("a1 LOGIN bob {4}\r\na\r\nb\r\n", await framer.ReadCommandAsync(TestContext.Current.CancellationToken));
        Assert.Equal("a2 NOOP\r\n", await framer.ReadCommandAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task EmptyLiteral_IsRead()
    {
        var framer = FromText("a1 LOGIN bob {0}\r\n\r\n");
        Assert.Equal("a1 LOGIN bob {0}\r\n\r\n", await framer.ReadCommandAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WaitsForLiteralData_ArrivingInPieces()
    {
        var pipe = new Pipe();
        var framer = new CommandFramer(pipe.Reader, CountContinuation);

        await WriteAsync(pipe, "a1 LOGIN bob {6}\r\n");
        Task<string?> read = framer.ReadCommandAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, _continuations);    // "+" goes out before any data is awaited
        Assert.False(read.IsCompleted);

        await WriteAsync(pipe, "sec");
        Assert.False(read.IsCompleted);     // 3 of 6 bytes

        await WriteAsync(pipe, "ret\r\n");
        Assert.Equal("a1 LOGIN bob {6}\r\nsecret\r\n", await read);
    }

    [Theory]
    [InlineData("a1 LOGIN \"x{y\" bob}\r\n")]   // "{" is not a literal header
    [InlineData("a1 LOGIN bob {6} x}\r\n")]      // header not at the end of the line
    [InlineData("a1 LOGIN bob {}\r\n")]          // no length
    public async Task LineEndingInBrace_IsNotALiteral_WhenHeaderIsInvalid(string input)
    {
        var framer = FromText(input);

        Assert.Equal(input, await framer.ReadCommandAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, _continuations);
    }

    [Fact]
    public async Task Throws_WhenLiteralIsTooLarge_BeforeRequestingContinuation()
    {
        var framer = FromText("a1 LOGIN bob {4000000000}\r\n");

        await Assert.ThrowsAsync<LiteralTooLargeException>(() => framer.ReadCommandAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, _continuations);
    }

    [Fact]
    public async Task Throws_WhenLiteralsTogetherAreTooLarge()
    {
        // Each literal alone is under the limit, their sum is not. Data is never needed: the check comes first.
        var framer = FromText($"a1 LOGIN {{{700_000}}}\r\n{new string('u', 700_000)} {{{700_000}}}\r\n");

        await Assert.ThrowsAsync<LiteralTooLargeException>(() => framer.ReadCommandAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, _continuations);
    }

    [Fact]
    public async Task Throws_WhenLinesOfOneCommandAreTooLong_TogetherWithEmptyLiterals()
    {
        // Each line is short, but empty literals glue them into one huge command.
        var command = new StringBuilder("a1 LOGIN ");
        for (int i = 0; i < 1000; i++)
            command.Append(new string('x', 100)).Append(" {0}\r\n");
        var framer = FromText(command.ToString());

        await Assert.ThrowsAsync<LineTooLongException>(() => framer.ReadCommandAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReturnsNull_WhenConnectionClosesMidLiteral()
    {
        var framer = FromText("a1 LOGIN bob {6}\r\nsec");
        Assert.Null(await framer.ReadCommandAsync(TestContext.Current.CancellationToken));
    }
}
