using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Text;

namespace Mailroom.Imap;

/// <summary>
/// Cuts the incoming byte stream into complete commands for <see cref="CommandParser"/>.
/// A command is one or more lines; a line ending in a literal header {N} is
/// followed by N bytes of data and then the rest of the command.
/// </summary>
public class CommandFramer
{
    /// <summary>
    /// RFC 7162 #4 asks clients to keep command lines near 8192 octets; this leaves ample room.
    /// Counts all lines of one command, literals excluded. Guards memory against endless lines.
    /// </summary>
    private const int MaxLineLength = 65536;

    /// <summary>
    /// Total of all literal data in one command. Checked before the "+" continuation,
    /// so a client announcing {4000000000} never gets to send it.
    /// </summary>
    private const long MaxLiteralSize = 1024 * 1024;

    private readonly PipeReader _reader;

    /// <summary>
    /// Asks the client to send the data of a synchronizing literal {N}. What to send is the session's business.
    /// </summary>
    private readonly Func<Task> _requestContinuation;

    /// <summary>
    /// How many bytes at the start of the buffer are already known to contain no CRLF.
    /// </summary>
    private long _scanned;

    /// <summary>
    /// Creates a framer for one connection.
    /// </summary>
    /// <param name="reader">Bytes coming from the client.</param>
    /// <param name="requestContinuation">Called when the client waits for permission to send a literal; must send the "+" response.</param>
    public CommandFramer(PipeReader reader, Func<Task> requestContinuation)
    {
        _reader = reader;
        _requestContinuation = requestContinuation;
    }

    /// <summary>
    /// Reads the next command, waiting for the client as long as needed.
    /// </summary>
    /// <param name="cancellationToken">Stops waiting. The command may have been read in part, so do not read again.</param>
    /// <returns>The command including its final CRLF, or null when the client has closed the connection.</returns>
    /// <exception cref="LineTooLongException">The lines of the command exceed the limit.</exception>
    /// <exception cref="LiteralTooLargeException">The literals of the command announce more data than allowed.</exception>
    public async Task<string?> ReadCommandAsync(CancellationToken cancellationToken = default)
    {
        var command = new StringBuilder();
        long lineBytes = 0;
        long literalBytes = 0;

        while (true)
        {
            string? line = await ReadLineAsync(MaxLineLength - lineBytes, cancellationToken);
            if (line == null)
                return null;

            lineBytes += line.Length;
            if (lineBytes > MaxLineLength)
                throw new LineTooLongException($"Command line exceeds {MaxLineLength} bytes");
            command.Append(line);

            if (!TryGetLiteralLength(line, out long length, out bool nonSync))
                return command.ToString();

            // Compared this way round, so a huge N cannot overflow the sum.
            if (length > MaxLiteralSize - literalBytes)
                throw new LiteralTooLargeException($"Literals exceed {MaxLiteralSize} bytes");
            literalBytes += length;

            // {N+} (non-synchronizing): the client sends the data without waiting for us.
            if (!nonSync)
                await _requestContinuation();

            string? literal = await ReadLiteralAsync(length, cancellationToken);
            if (literal == null)
                return null;
            command.Append(literal);
        }
    }

    /// <summary>
    /// Reads one line that is not a command: the DONE that ends IDLE. Unlike <see cref="ReadCommandAsync"/>
    /// it does not look for literals, so it never asks for a continuation.
    /// </summary>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>The line with its CRLF, or null when the client has closed the connection.</returns>
    /// <exception cref="LineTooLongException">The line exceeds the limit.</exception>
    public Task<string?> ReadLineAsync(CancellationToken cancellationToken = default) =>
        ReadLineAsync(MaxLineLength, cancellationToken);

    /// <summary>
    /// Reads up to and including the next CRLF.
    /// </summary>
    /// <param name="limit">How many bytes this line may take: what earlier lines of the same command have left.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>The line with its CRLF, or null when the client has closed the connection.</returns>
    /// <exception cref="LineTooLongException">The line grows past the limit and still has no CRLF.</exception>
    private async Task<string?> ReadLineAsync(long limit, CancellationToken cancellationToken)
    {
        while (true)
        {
            ReadResult result = await _reader.ReadAsync(cancellationToken);
            ReadOnlySequence<byte> buffer = result.Buffer;

            if (TryReadLine(buffer, _scanned, out string? line, out SequencePosition afterLine))
            {
                // The line is copied into a string, so the buffer may be released now.
                _reader.AdvanceTo(afterLine);
                // The buffer now starts with bytes nobody has scanned yet.
                _scanned = 0;
                return line;
            }

            // No CRLF, so the whole buffer is the unfinished line.
            if (buffer.Length > limit)
                throw new LineTooLongException($"Command line exceeds {MaxLineLength} bytes");

            // Keep the last byte for the next search: it may be a CR whose LF arrives in the next piece.
            _scanned = Math.Max(0, buffer.Length - 1);

            // No CRLF yet: nothing consumed, everything examined, so the next ReadAsync waits for more bytes.
            _reader.AdvanceTo(buffer.Start, buffer.End);

            // The client has closed the connection; whatever is left is an incomplete line.
            if (result.IsCompleted)
                return null;
        }
    }

    /// <summary>
    /// Reads the data of a literal: exactly the given number of bytes, CRLFs included.
    /// </summary>
    /// <param name="length">The N from the literal header.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>The data, or null when the client has closed the connection.</returns>
    private async Task<string?> ReadLiteralAsync(long length, CancellationToken cancellationToken)
    {
        if (length == 0)
            return "";

        while (true)
        {
            ReadResult result = await _reader.ReadAsync(cancellationToken);
            ReadOnlySequence<byte> buffer = result.Buffer;

            if (buffer.Length >= length)
            {
                ReadOnlySequence<byte> data = buffer.Slice(0, length);
                string literal = Encoding.Latin1.GetString(data);
                _reader.AdvanceTo(data.End);
                return literal;
            }

            // Not all data yet: keep it and wait for more.
            _reader.AdvanceTo(buffer.Start, buffer.End);

            if (result.IsCompleted)
                return null;
        }
    }

    /// <summary>
    /// Finds the first CRLF in the buffer.
    /// Separate from the async methods because SequenceReader is a ref struct and does not mix with await.
    /// </summary>
    /// <param name="buffer">Everything received and not yet consumed.</param>
    /// <param name="scanned">How many bytes at the start are known to contain no CRLF; the search skips them.</param>
    /// <param name="line">The bytes up to and including the CRLF, one char per byte.</param>
    /// <param name="afterLine">The position right after the CRLF.</param>
    /// <returns>True when a whole line was found.</returns>
    private static bool TryReadLine(ReadOnlySequence<byte> buffer, long scanned, [NotNullWhen(true)] out string? line, out SequencePosition afterLine)
    {
        var reader = new SequenceReader<byte>(buffer);
        reader.Advance(scanned);
        if (!reader.TryReadTo(out ReadOnlySequence<byte> _, "\r\n"u8))
        {
            line = null;
            afterLine = default;
            return false;
        }

        afterLine = reader.Position;
        // Latin1 maps every byte to exactly one char, so a literal's octet count {N}
        // equals its char count in the parser. Non-ASCII text is garbled until the parser works on bytes.
        line = Encoding.Latin1.GetString(buffer.Slice(buffer.Start, afterLine));
        return true;
    }

    /// <summary>
    /// Checks whether the line ends with a literal header {N} or {N+}. Its "{" is the last one
    /// in the line: only digits, "+", "}" and CRLF may follow it.
    /// </summary>
    /// <param name="line">A line with its CRLF.</param>
    /// <param name="length">The N from the header.</param>
    /// <param name="nonSync">True for {N+}: the client sends the data without waiting for "+".</param>
    /// <returns>True when the line ends with a literal header.</returns>
    private static bool TryGetLiteralLength(string line, out long length, out bool nonSync)
    {
        length = 0;
        nonSync = false;

        // Cheap filter: almost every command fails here. Ordinal, because the default comparison is culture-sensitive.
        if (!line.EndsWith("}\r\n", StringComparison.Ordinal))
            return false;

        int start = line.LastIndexOf('{');
        if (start < 0)
            return false;

        try
        {
            (length, nonSync) = new CommandReader(line[start..]).ReadLiteralHeader();
            return true;
        }
        catch (FormatException)
        {
            // Not a literal header after all. The parser will report the error with the command's tag.
            return false;
        }
    }
}
