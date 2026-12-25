using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public class ObjectRemovalWarningTests
{
    private const ObjectFlags Own = ObjectFlags.CanMove | ObjectFlags.CanCopy | ObjectFlags.OwnedByYou;

    [Fact]
    public void AnOwnObjectWithAllRightsNeedsNoWarning()
    {
        Assert.Equal("", ObjectRemovalWarning.ForDeleting([Own]));
        Assert.Equal("", ObjectRemovalWarning.ForTaking([Own, Own]));
        Assert.Equal("Sure?", ObjectRemovalWarning.Above("", "Sure?"));
    }

    [Fact]
    public void DeletingNamesEveryReason()
    {
        Assert.Equal("This object is locked.", ObjectRemovalWarning.ForDeleting([Own & ~ObjectFlags.CanMove]));
        Assert.Equal(
            "This object is locked.\nThis object cannot be copied, so there may be no other.\nThis object is not yours.",
            ObjectRemovalWarning.ForDeleting([ObjectFlags.None]));
        Assert.Equal(
            "1 of the 3 objects is locked.\n2 of the 3 objects cannot be copied, so there may be no others.",
            ObjectRemovalWarning.ForDeleting([Own & ~ObjectFlags.CanMove, Own & ~ObjectFlags.CanCopy, Own & ~ObjectFlags.CanCopy]));
        Assert.Equal("All 2 objects are locked.", ObjectRemovalWarning.ForDeleting([Own & ~ObjectFlags.CanMove, Own & ~ObjectFlags.CanMove]));
    }

    [Fact]
    public void TakingDoesNotMindCopyRightsButNamesTheNextOwner()
    {
        Assert.Equal("", ObjectRemovalWarning.ForTaking([Own & ~ObjectFlags.CanCopy]));
        Assert.StartsWith("This object is not yours. The next owner's permissions", ObjectRemovalWarning.ForTaking([Own & ~ObjectFlags.OwnedByYou]));
    }

    [Fact]
    public void AnUnknownObjectIsNotWarnedAbout()
    {
        Assert.Equal("", ObjectRemovalWarning.ForDeleting([null]));
        Assert.Equal("Locked.\n\nSure?", ObjectRemovalWarning.Above("Locked.", "Sure?"));
    }
}
