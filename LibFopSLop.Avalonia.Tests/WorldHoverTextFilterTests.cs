using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldHoverTextFilterTests
{
    private static readonly Guid Prim = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Other = new("22222222-2222-4222-8222-222222222222");

    [Theory]
    [InlineData(true, false, false, false, false)]
    [InlineData(false, true, false, false, true)]
    [InlineData(false, false, true, true, false)]
    [InlineData(false, false, false, true, true)]
    public void LocationRestrictions(bool hideAll, bool hideWorld, bool hideHud, bool worldShown, bool hudShown)
    {
        var filter = new WorldHoverTextFilter(hideAll, hideWorld, hideHud, []);

        Assert.Equal(worldShown, filter.Allows(Prim, false));
        Assert.Equal(hudShown, filter.Allows(Prim, true));
    }

    [Fact]
    public void OnePrimHidesOnlyItsOwnText()
    {
        var filter = new WorldHoverTextFilter(false, false, false, [Prim]);

        Assert.False(filter.Allows(Prim, false));
        Assert.False(filter.Allows(Prim, true));
        Assert.True(filter.Allows(Other, false));
        Assert.False(filter.IsEmpty);
    }

    [Fact]
    public void EmptyWithoutRestrictions()
    {
        Assert.True(new WorldHoverTextFilter(false, false, false, []).IsEmpty);
    }
}
