using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class LoginWorldChoiceTests
{
    [Theory]
    [InlineData(false, false, false, 0)]
    [InlineData(false, true, false, 1)]
    [InlineData(false, true, true, 2)]
    [InlineData(false, false, true, 0)]
    [InlineData(true, false, false, 3)]
    [InlineData(true, true, true, 3)]
    public void TheFormShowsWhatIsSet(bool hudOnly, bool lite, bool ultraLite, int index)
    {
        Assert.Equal(index, new LoginViewModel(new ViewerSettings { WorldHudOnly = hudOnly, WorldLiteMode = lite, WorldUltraLite = ultraLite }).WorldIndex);
    }

    [Fact]
    public void ChatOnlyLeavesLiteModeAsItIs()
    {
        var settings = new ViewerSettings { WorldLiteMode = true };
        var chosen = new List<(bool HudOnly, bool Lite, bool UltraLite)>();
        var login = new LoginViewModel(settings)
        {
            WorldChosen = (hudOnly, lite, ultraLite) =>
            {
                chosen.Add((hudOnly, lite, ultraLite));
                (settings.WorldHudOnly, settings.WorldLiteMode, settings.WorldUltraLite) = (hudOnly, lite, ultraLite);
            },
        };

        login.WorldIndex = 3;
        Assert.True(login.HasWorldHelp);
        // What the list says while its items are replaced
        login.WorldIndex = -1;
        login.WorldIndex = 0;
        login.WorldIndex = 1;
        login.WorldIndex = 1;
        login.WorldIndex = 2;
        login.WorldIndex = 3;
        Assert.Equal([(true, true, false), (false, false, false), (false, true, false), (false, true, true), (true, true, true)], chosen);
    }
}
