namespace Mailroom.Imap;

// One element of a UID set: "7" is 7:7, null stands for "*" (the largest UID in the mailbox).
// Only the bounds are kept: 1:4294967295 is a valid request and must never be expanded into a list.
public readonly record struct UidRange(uint? First, uint? Last)
{
    public bool Contains(uint uid, uint maxUid)
    {
        uint first = First ?? maxUid;
        uint last = Last ?? maxUid;

        // RFC 9051 #9, seq-range: the order of the bounds does not matter, 4:2 equals 2:4.
        // Hence 14:* with 13 as the largest UID is 13:14 and matches 13. The RFC requires exactly that.
        return uid >= Math.Min(first, last) && uid <= Math.Max(first, last);
    }
}
