using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class LoginWorldChoiceTests
{
    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(false, true, 1)]
    [InlineData(true, false, 2)]
    [InlineData(true, true, 2)]
    public void TheFormShowsWhatIsSet(bool hudOnly, bool lite, int index)
    {
        Assert.Equal(index, new LoginViewModel(new ViewerSettings { WorldHudOnly = hudOnly, WorldLiteMode = lite }).WorldIndex);
    }

    [Fact]
    public void ChatOnlyLeavesLiteModeAsItIs()
    {
        var settings = new ViewerSettings { WorldLiteMode = true };
        var chosen = new List<(bool HudOnly, bool Lite)>();
        var login = new LoginViewModel(settings)
        {
            WorldChosen = (hudOnly, lite) =>
            {
                chosen.Add((hudOnly, lite));
                (settings.WorldHudOnly, settings.WorldLiteMode) = (hudOnly, lite);
            },
        };

        login.WorldIndex = 2;
        Assert.True(login.HasWorldHelp);
        // What the list says while its items are replaced
        login.WorldIndex = -1;
        login.WorldIndex = 0;
        login.WorldIndex = 1;
        login.WorldIndex = 1;
        Assert.Equal([(true, true), (false, false), (false, true)], chosen);
    }
}
