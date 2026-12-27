namespace Mailroom.Imap;

/// <summary>
/// Thrown by <see cref="CommandFramer"/> when the literals of one command announce more data than allowed.
/// </summary>
public class LiteralTooLargeException : Exception
{
    /// <summary>
    /// Creates the exception.
    /// </summary>
    /// <param name="message">Sent to the client.</param>
    public LiteralTooLargeException(string message) : base(message)
    {
    }
}
