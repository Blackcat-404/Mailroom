namespace Mailroom.Imap;

/// <summary>
/// One element of a UID set; a single UID 7 is the range 7:7.
/// Only the bounds are kept: 1:4294967295 is a valid request and must never be expanded into a list.
/// </summary>
/// <param name="First">One bound, or null for "*" (the largest UID in the mailbox).</param>
/// <param name="Last">The other bound, or null for "*". May be smaller than First.</param>
public readonly record struct UidRange(uint? First, uint? Last)
{
    /// <summary>
    /// Checks whether a message belongs to the range. Both bounds are inclusive.
    /// </summary>
    /// <param name="uid">UID of the message.</param>
    /// <param name="maxUid">The largest UID in the mailbox, used for "*".</param>
    /// <returns>True when the UID is in the range.</returns>
    public bool Contains(uint uid, uint maxUid)
    {
        uint first = First ?? maxUid;
        uint last = Last ?? maxUid;

        // RFC 9051 #9, seq-range: the order of the bounds does not matter, 4:2 equals 2:4.
        // Hence 14:* with 13 as the largest UID is 13:14 and matches 13. The RFC requires exactly that.
        return uid >= Math.Min(first, last) && uid <= Math.Max(first, last);
    }
}
