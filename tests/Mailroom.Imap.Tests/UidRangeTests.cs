namespace Mailroom.Imap.Tests;

public class UidRangeTests
{
    // Checks UIDs 1 to 15 and returns those in the range; the mailbox's largest UID is 13.
    private static uint[] Matches(uint? first, uint? last)
    {
        var range = new UidRange(first, last);
        return [.. Enumerable.Range(1, 15).Select(i => (uint)i).Where(uid => range.Contains(uid, maxUid: 13))];
    }

    [Fact]
    public void SingleUid_MatchesOnlyItself() => Assert.Equal([7u], Matches(7, 7));

    [Fact]
    public void Bounds_AreInclusive() => Assert.Equal([2u, 3u, 4u], Matches(2, 4));

    [Fact]
    public void Bounds_MayBeSwapped() => Assert.Equal([2u, 3u, 4u], Matches(4, 2));

    [Fact]
    public void Star_IsTheLargestUid() => Assert.Equal([13u], Matches(null, null));

    [Fact]
    public void RangeToStar_EndsAtTheLargestUid() => Assert.Equal([11u, 12u, 13u], Matches(11, null));

    // Looks like a mistake, but the RFC requires it: 14:* still includes the last message.
    [Fact]
    public void RangeToStar_IncludesTheLastMessage_WhenItStartsAboveIt() => Assert.Equal([13u, 14u], Matches(14, null));
}
