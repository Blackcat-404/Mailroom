namespace Mailroom.Imap;

/// <summary>
/// Thrown by <see cref="CommandFramer"/> when a command line grows past the limit.
/// </summary>
public class LineTooLongException : Exception
{
    /// <summary>
    /// Creates the exception.
    /// </summary>
    /// <param name="message">Sent to the client.</param>
    public LineTooLongException(string message) : base(message)
    {
    }
}
