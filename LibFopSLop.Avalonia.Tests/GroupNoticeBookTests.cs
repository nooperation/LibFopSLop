using LibFopSLop.Avalonia.Services;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Tests;

public sealed class GroupNoticeBookTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    private static GroupNoticeSummary Notice(string subject, string sender, double hoursAgo) =>
        new(Guid.NewGuid(), Now.AddHours(-hoursAgo), sender, subject, false, 0);

    [Fact]
    public void NoticesOfAllGroupsStandInOneListByTime()
    {
        var (dance, shop) = (Guid.NewGuid(), Guid.NewGuid());
        var book = new GroupNoticeBook();
        book.Set(dance, "Dance Club", [Notice("Live tonight", "Ann Resident", 1), Notice("Old party", "Ann Resident", 60)]);
        book.Set(shop, "Shop", [Notice("Sale", "Bob Resident", 5)]);
        Assert.Equal(["Live tonight", "Sale", "Old party"], book.Find(string.Empty, null).Select(static entry => entry.Subject));
        Assert.Equal(["Live tonight", "Sale"], book.Find(string.Empty, Now.AddDays(-1)).Select(static entry => entry.Subject));
        Assert.Equal((2, 3), (book.Groups, book.Count));

        // Each word may be in the subject, the sender or the group
        Assert.Equal(["Old party"], book.Find("dance PARTY", null).Select(static entry => entry.Subject));
        Assert.Equal(["Sale"], book.Find("bob", null).Select(static entry => entry.Subject));
        Assert.Empty(book.Find("dance sale", null));
    }

    [Fact]
    public void ASecondAnswerReplacesTheFirstAndAnEmptyOneCounts()
    {
        var group = Guid.NewGuid();
        var book = new GroupNoticeBook();
        book.Set(group, "Shop", [Notice("Sale", "Bob", 5)]);
        book.Set(group, "Shop", [new GroupNoticeSummary(Guid.Empty, Now, string.Empty, string.Empty, false, 0)]);
        Assert.True(book.Has(group));
        Assert.Equal((1, 0), (book.Groups, book.Count));
    }
}
