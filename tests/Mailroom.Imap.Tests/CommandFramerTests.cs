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
