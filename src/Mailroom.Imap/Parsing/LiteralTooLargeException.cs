namespace Mailroom.Imap;

// Thrown by CommandFramer when the literals of one command announce more data than allowed.
public class LiteralTooLargeException : Exception
{
    public LiteralTooLargeException(string message) : base(message)
    {
    }
}
