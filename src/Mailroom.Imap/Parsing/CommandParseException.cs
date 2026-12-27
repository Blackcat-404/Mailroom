namespace Mailroom.Imap;

/// <summary>
/// Thrown by <see cref="CommandParser"/> when a command is unknown or invalid. Answered with BAD.
/// </summary>
public class CommandParseException : FormatException
{
    /// <summary>
    /// Tag of the failed command, or null when the tag itself could not be read.
    /// </summary>
    public string? Tag { get; }

    /// <summary>
    /// Wraps an error of <see cref="CommandReader"/>, adding the tag it does not know about.
    /// </summary>
    /// <param name="tag">Tag of the failed command, or null when it could not be read.</param>
    /// <param name="message">Sent to the client.</param>
    /// <param name="inner">The original error.</param>
    public CommandParseException(string? tag, string message, Exception inner) : base(message, inner)
    {
        Tag = tag;
    }
}
