using System.IO.Pipelines;
using System.Text;

namespace Mailroom.Imap.Tests;

public class CommandFramerTests
{
    // All input at once, then the connection closes.
    private static CommandFramer FromText(string text) =>
        new(PipeReader.Create(new MemoryStream(Encoding.Latin1.GetBytes(text))));

    // Delivers one piece, as TCP does. The test token lets xUnit cancel a hung test.
    private static async Task WriteAsync(Pipe pipe, string piece) =>
        await pipe.Writer.WriteAsync(Encoding.Latin1.GetBytes(piece), TestContext.Current.CancellationToken);

    [Fact]
    public async Task ReturnsCommand_WithCrlf()
    {
        var framer = FromText("a1 NOOP\r\n");
        Assert.Equal("a1 NOOP\r\n", await framer.ReadCommandAsync());
    }

    [Fact]
    public async Task ReturnsCommands_OneByOne_WhenTheyArriveTogether()
    {
        var framer = FromText("a1 NOOP\r\na2 LOGOUT\r\n");
        Assert.Equal("a1 NOOP\r\n", await framer.ReadCommandAsync());
        Assert.Equal("a2 LOGOUT\r\n", await framer.ReadCommandAsync());
        Assert.Null(await framer.ReadCommandAsync());
    }

    [Fact]
    public async Task ReturnsNull_WhenConnectionIsClosed()
    {
        var framer = FromText("");
        Assert.Null(await framer.ReadCommandAsync());
    }

    [Fact]
    public async Task ReturnsNull_WhenConnectionClosesMidLine()
    {
        var framer = FromText("a1 NOO");
        Assert.Null(await framer.ReadCommandAsync());
    }

    [Fact]
    public async Task WaitsForTheRest_WhenCommandArrivesInPieces()
    {
        var pipe = new Pipe();
        var framer = new CommandFramer(pipe.Reader);

        await WriteAsync(pipe, "a1 NO");
        Task<string?> read = framer.ReadCommandAsync();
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
        var framer = new CommandFramer(pipe.Reader);

        // Write before reading: the framer then scans this piece at once and remembers the offset.
        string longLine = "a1 LOGIN bob " + new string('x', 100);
        await WriteAsync(pipe, longLine);
        Task<string?> read = framer.ReadCommandAsync();
        Assert.False(read.IsCompleted);
        await WriteAsync(pipe, "\r\n");
        Assert.Equal(longLine + "\r\n", await read);

        await WriteAsync(pipe, "a2 NOOP\r\n");
        Assert.Equal("a2 NOOP\r\n", await framer.ReadCommandAsync());
    }

    [Fact]
    public async Task Throws_WhenLineExceedsLimit()
    {
        var framer = FromText(new string('a', 70000));
        await Assert.ThrowsAsync<LineTooLongException>(() => framer.ReadCommandAsync());
    }

    [Fact]
    public async Task ReadsLineUnderLimit_WhenNextCommandArrivesInTheSameChunk()
    {
        // The limit applies to one line, not to everything buffered: 65000 + 1015 bytes together is fine.
        // No writer threshold: by default a Pipe holds writes over 64 KiB until the reader catches up.
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0));
        var framer = new CommandFramer(pipe.Reader);

        string first = "a1 LOGIN bob " + new string('x', 65000 - 15) + "\r\n";
        string second = "a2 LOGIN bob " + new string('y', 1000) + "\r\n";
        await WriteAsync(pipe, first + second);

        Assert.Equal(first, await framer.ReadCommandAsync());
        Assert.Equal(second, await framer.ReadCommandAsync());
    }

    [Fact]
    public async Task BareLf_IsNotALineEnd()
    {
        var framer = FromText("a1 NOOP\na2 NOOP\r\n");
        Assert.Equal("a1 NOOP\na2 NOOP\r\n", await framer.ReadCommandAsync());
    }

    [Fact]
    public async Task MapsEveryByteToOneChar()
    {
        // "ок" in UTF-8 is 4 bytes; Latin1 keeps one char per byte so literal lengths match.
        byte[] bytes = [.. Encoding.ASCII.GetBytes("a1 "), .. Encoding.UTF8.GetBytes("ок"), (byte)'\r', (byte)'\n'];
        var framer = new CommandFramer(PipeReader.Create(new MemoryStream(bytes)));

        string? text = await framer.ReadCommandAsync();

        Assert.Equal(bytes.Length, text!.Length);
    }
}
