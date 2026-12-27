using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class TaskbarButtonTests
{
    private static TaskbarState State(int unread = 0, bool? music = null, bool isSignedIn = true) =>
        new(true, unread, isSignedIn, false, false, music, null);

    [Theory]
    [InlineData(0, "", "")]
    [InlineData(1, "1", "1 unread message")]
    [InlineData(9, "9", "9 unread messages")]
    [InlineData(250, "9+", "250 unread messages")]
    public void TheBadgeFitsAndTheDescriptionIsExact(int unread, string badge, string description)
    {
        Assert.Equal(badge, State(unread).BadgeText);
        Assert.Equal(description, State(unread).BadgeDescription);
    }

    [Fact]
    public void TheMusicButtonIsThereOnlyWithMusic()
    {
        Assert.False(State().Describe(TaskbarAction.Music).IsShown);
        Assert.Equal(("Pause the music", true, true), State(music: true).Describe(TaskbarAction.Music));
        Assert.Equal(("Play the music", true, true), State(music: false).Describe(TaskbarAction.Music));
    }

    [Fact]
    public void DoNotDisturbNeedsASession()
    {
        Assert.False(State(isSignedIn: false).Describe(TaskbarAction.DoNotDisturb).IsEnabled);
        Assert.All(Enum.GetValues<TaskbarAction>(), static action => Assert.False(TaskbarState.Nothing.Describe(action).IsShown));
    }

    [Fact]
    public void OnlyClicksOfItsOwnButtonsCount()
    {
        const int Click = 0x1800 << 16;
        Assert.Equal(TaskbarAction.DoNotDisturb, TaskbarButton.ActionOf(Click | (TaskbarButton.FirstId + 2)));
        Assert.Null(TaskbarButton.ActionOf(Click | (TaskbarButton.FirstId + 9)));
        Assert.Null(TaskbarButton.ActionOf(TaskbarButton.FirstId + 2));
    }
}
