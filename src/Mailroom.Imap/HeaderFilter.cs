using System.Text;

namespace Mailroom.Imap;

/// <summary>
/// Cuts the requested header fields out of a message, for BODY[HEADER.FIELDS (...)].
/// </summary>
internal static class HeaderFilter
{
    /// <summary>
    /// Copies the requested fields byte for byte, in the order they have in the message.
    /// </summary>
    /// <param name="message">The whole message.</param>
    /// <param name="names">Field names, compared case-insensitively. Missing fields are skipped.</param>
    /// <returns>The fields and the blank line that ends the header, if the message has one.</returns>
    public static byte[] Select(ReadOnlySpan<byte> message, IReadOnlyList<string> names)
    {
        var result = new List<byte>();
        bool wanted = false;

        while (!message.IsEmpty)
        {
            int newLine = message.IndexOf((byte)'\n');
            ReadOnlySpan<byte> line = newLine < 0 ? message : message[..(newLine + 1)];
            message = message[line.Length..];

            // RFC 9051 #6.4.5.1: the blank line between header and body is part of the answer.
            if (line.SequenceEqual("\r\n"u8) || line.SequenceEqual("\n"u8))
            {
                result.AddRange(line);
                break;
            }

            // A line starting with a space or tab continues the previous field and shares its fate.
            if (line[0] is not ((byte)' ' or (byte)'\t'))
                wanted = IsRequested(line, names);

            if (wanted)
                result.AddRange(line);
        }

        return [.. result];
    }

    /// <summary>
    /// Checks whether the line starts one of the requested fields.
    /// </summary>
    private static bool IsRequested(ReadOnlySpan<byte> line, IReadOnlyList<string> names)
    {
        int colon = line.IndexOf((byte)':');
        if (colon < 0)
            return false;

        // Old messages may have spaces before the colon (RFC 5322 #4.5.8).
        string name = Encoding.Latin1.GetString(line[..colon]).TrimEnd(' ', '\t');
        return names.Contains(name, StringComparer.OrdinalIgnoreCase);
    }
}
