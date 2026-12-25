using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class InventoryFileRulesTests
{
    private static readonly Guid s_self = Guid.NewGuid();

    private static InventoryItem Item(int assetType, uint? mask, bool isMaker) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Thing", string.Empty, assetType, null, 0) { OwnerMask = mask, CreatorId = isMaker ? s_self : Guid.NewGuid() };

    [Theory]
    [InlineData(10, 0xC000u, false, true)]
    [InlineData(10, 0x8000u, true, false)]
    [InlineData(7, 0x8000u, false, true)]
    [InlineData(7, 0x6000u, false, false)]
    [InlineData(0, 0xE000u, false, true)]
    [InlineData(0, 0xC000u, true, false)]
    [InlineData(0, null, true, false)]
    [InlineData(1, 0xE000u, true, true)]
    [InlineData(1, 0xE000u, false, false)]
    [InlineData(20, 0xE000u, true, true)]
    [InlineData(20, 0xE000u, false, false)]
    [InlineData(3, 0u, false, true)]
    [InlineData(6, 0xE000u, true, false)]
    public void OnlyWhatTheUserMayCopyIsSaved(int assetType, uint? mask, bool isMaker, bool isSaved)
    {
        Assert.Equal(isSaved, InventoryFileRules.Refusal(Item(assetType, mask, isMaker), s_self) is null);
    }

    [Theory]
    [InlineData("Door script", "Door script")]
    [InlineData("a/b\\c:d*e?\"<>|", "a_b_c_d_e_____")]
    [InlineData("..", "_")]
    [InlineData("  ends with a dot. ", "ends with a dot")]
    [InlineData("nul", "_nul")]
    [InlineData("COM1.settings", "_COM1.settings")]
    [InlineData("console", "console")]
    [InlineData("tab\there", "tab_here")]
    [InlineData("", "_")]
    public void NamesFitWindows(string name, string expected)
    {
        Assert.Equal(expected, InventoryFileRules.SafeName(name));
    }

    [Fact]
    public void LongNamesAreCutBetweenCharacters()
    {
        Assert.Equal(80, InventoryFileRules.SafeName(new string('x', 200)).Length);
        Assert.Equal(new string('x', 79), InventoryFileRules.SafeName(new string('x', 79) + "😀😀"));
    }

    [Fact]
    public void ItemsOfOneNameGetNumbers()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Assert.Equal("New Script.lsl", InventoryFileRules.UniqueName("New Script", ".lsl", taken));
        Assert.Equal("new script (2).lsl", InventoryFileRules.UniqueName("new script", ".lsl", taken));
        Assert.Equal("New Script (3).lsl", InventoryFileRules.UniqueName("New Script", ".lsl", taken));
        Assert.Equal("New Script.txt", InventoryFileRules.UniqueName("New Script", ".txt", taken));
    }

    [Fact]
    public void TheSummaryNamesWhatIsMissing()
    {
        Assert.Equal("Saved 1 item.", InventorySaveViewModel.Summary(1, 0, 0, stopped: false));
        Assert.Equal(
            "Stopped. Saved 5 items. 2 could not be saved, see “not saved.csv”. 1 item is of kinds that were not chosen or cannot be files.",
            InventorySaveViewModel.Summary(5, 2, 1, stopped: true));
    }
}
