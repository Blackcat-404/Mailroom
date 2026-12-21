namespace Mailroom.Imap;

// Thrown by CommandFramer when a command line grows past the limit without a CRLF.
public class LineTooLongException : Exception
{
    public LineTooLongException(string message) : base(message)
    {
    }
}
