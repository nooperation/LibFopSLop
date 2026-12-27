using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class GroupTagPlaceTests
{
    private static readonly Guid s_account = Guid.NewGuid();
    private static readonly Guid s_club = Guid.NewGuid();
    private static readonly Guid s_work = Guid.NewGuid();
    private static readonly Guid s_usual = Guid.NewGuid();

    [Fact]
    public void TheParcelGoesBeforeItsRegion()
    {
        var region = new GroupTagPlace(s_account, s_work, "Work", "Ahern", null);
        var parcel = new GroupTagPlace(s_account, s_club, "Club", "Ahern", "The Club");
        GroupTagPlace[] places = [parcel, region, new(Guid.NewGuid(), s_usual, "Other", "Dore", null)];
        Assert.Same(parcel, GroupTagPlace.Find(places, s_account, "ahern", "the club"));
        Assert.Same(region, GroupTagPlace.Find(places, s_account, "Ahern", "Another"));
        Assert.Null(GroupTagPlace.Find(places, s_account, "Dore", "The Club"));
    }

    [Fact]
    public void TheTagFromBeforeComesBack()
    {
        var club = new GroupTagPlace(s_account, s_club, "Club", "Ahern", "The Club");
        var work = new GroupTagPlace(s_account, s_work, "Work", "Dore", null);
        var (loan, activate) = GroupTagLoan.Arrive(null, club, s_usual);
        Assert.Equal(s_club, activate);

        // From one such place to another
        (loan, activate) = GroupTagLoan.Arrive(loan, work, s_club);
        Assert.Equal(s_work, activate);
        Assert.Equal(new GroupTagLoan(s_work, s_usual), loan);

        (loan, activate) = GroupTagLoan.Arrive(loan, null, s_work);
        Assert.Equal(s_usual, activate);
        Assert.Null(loan);
    }

    [Fact]
    public void ATagTheUserChoseMeanwhileStays()
    {
        Assert.Equal((null, null), GroupTagLoan.Arrive(new GroupTagLoan(s_club, s_usual), null, s_work));
    }

    [Fact]
    public void NoTagIsATagToo()
    {
        var bare = new GroupTagPlace(s_account, Guid.Empty, "No tag", "Ahern", null);
        var (loan, activate) = GroupTagLoan.Arrive(null, bare, s_usual);
        Assert.Equal(Guid.Empty, activate);
        Assert.Equal((null, (Guid?)s_usual), GroupTagLoan.Arrive(loan, null, Guid.Empty));
        Assert.Equal((null, null), GroupTagLoan.Arrive(null, bare, Guid.Empty));
    }
}
