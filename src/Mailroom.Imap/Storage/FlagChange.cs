namespace Mailroom.Imap;

/// <summary>
/// What to do with the given flags.
/// </summary>
public enum FlagChange
{
    /// <summary>
    /// +FLAGS: set the given flags, keep the others.
    /// </summary>
    Add,

    /// <summary>
    /// -FLAGS: clear the given flags, keep the others.
    /// </summary>
    Remove,

    /// <summary>
    /// FLAGS: the message has exactly the given flags afterwards.
    /// </summary>
    Replace
}
