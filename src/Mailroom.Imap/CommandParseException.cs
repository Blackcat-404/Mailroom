namespace Mailroom.Imap;

public class CommandParseException : FormatException
{
    public string? Tag { get; }

    public CommandParseException(string? tag, string message, Exception inner) : base(message, inner)
    {
        Tag = tag;
    }
}