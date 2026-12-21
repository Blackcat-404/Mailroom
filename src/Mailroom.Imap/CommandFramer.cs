using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Text;

namespace Mailroom.Imap;

// Cuts the incoming byte stream into complete commands for CommandParser.
public class CommandFramer
{
    private readonly PipeReader _reader;

    public CommandFramer(PipeReader reader) => _reader = reader;

    // Returns one command including its final CRLF, or null when the client has closed the connection.
    public async Task<string?> ReadCommandAsync()
    {
        while (true)
        {
            ReadResult result = await _reader.ReadAsync();
            ReadOnlySequence<byte> buffer = result.Buffer;

            if (TryReadLine(buffer, out string? line, out SequencePosition afterLine))
            {
                // The line is copied into a string, so the buffer may be released now.
                _reader.AdvanceTo(afterLine);
                return line;
            }

            // No CRLF yet: nothing consumed, everything examined, so the next ReadAsync waits for more bytes.
            _reader.AdvanceTo(buffer.Start, buffer.End);

            // The client has closed the connection; whatever is left is an incomplete line.
            if (result.IsCompleted)
                return null;
        }
    }

    // Finds the first CRLF and returns everything up to and including it.
    // Separate from ReadCommandAsync because SequenceReader is a ref struct and does not mix with await.
    private static bool TryReadLine(ReadOnlySequence<byte> buffer, [NotNullWhen(true)] out string? line, out SequencePosition afterLine)
    {
        var reader = new SequenceReader<byte>(buffer);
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
}
