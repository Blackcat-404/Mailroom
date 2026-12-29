namespace Mailroom.Imap;

/// <summary>
/// When a connection switches to TLS.
/// </summary>
public enum TlsMode
{
    /// <summary>
    /// From the first byte. Preferred (RFC 8314); usually port 993.
    /// </summary>
    Implicit,

    /// <summary>
    /// When the client asks with the STARTTLS command; LOGIN is refused until then. Usually port 143.
    /// </summary>
    StartTls
}
