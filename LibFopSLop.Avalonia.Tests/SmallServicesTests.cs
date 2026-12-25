using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SmallServicesTests
{
    [Theory]
    [InlineData(60, 20, false, 60)]
    [InlineData(60, 20, true, 20)]
    [InlineData(0, 20, true, 20)]
    [InlineData(15, 20, true, 15)]
    [InlineData(60, 0, true, 60)]
    public void ABatteryCapOnlyEverLowersTheFrameRate(int usual, int onBattery, bool isOnBattery, int expected)
    {
        Assert.Equal(expected, PowerSource.FrameRateCap(usual, onBattery, isOnBattery));
    }

    [Theory]
    [InlineData("plain", "\"plain\"")]
    [InlineData("a \"b\", c", "\"a \"\"b\"\", c\"")]
    [InlineData("=HYPERLINK(1)", "\"'=HYPERLINK(1)\"")]
    [InlineData("", "\"\"")]
    public void ACsvFieldIsQuotedAndNeverAFormula(string value, string expected)
    {
        Assert.Equal(expected, CsvText.Field(value));
    }

    [Fact]
    public void TheInventoryListHasPathsAndCountsUnreadFolders()
    {
        var root = new InventoryFolder(Guid.NewGuid(), Guid.Empty, "My Inventory", 8, 1);
        var child = new InventoryFolder(Guid.NewGuid(), root.Id, "Hats", -1, 1);
        var ownParent = Guid.NewGuid();
        var unread = new InventoryFolder(ownParent, ownParent, "Later", -1, 1);
        var item = new InventoryItem(Guid.NewGuid(), child.Id, "Top hat", string.Empty, 6, 6, 0) { OwnerMask = 0x8000 };
        var writer = new StringWriter();

        var result = InventoryListFile.Write(writer, [child, unread, root], folder => folder == child.Id ? [item] : folder == root.Id ? [] : null);

        Assert.Equal((1, 1), result);
        var lines = writer.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("\"My Inventory/Hats\",\"Top hat\",", lines[1], StringComparison.Ordinal);
        Assert.Contains("\"yes\",\"no\",\"no\"", lines[1], StringComparison.Ordinal);
        Assert.EndsWith($"\"{item.Id:D}\"", lines[1], StringComparison.Ordinal);
    }
}
