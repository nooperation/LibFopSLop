using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class UnlinkQuestionTests
{
    [Fact]
    public void OnlyLargeObjectsAreAskedAbout()
    {
        Assert.Null(MainViewModel.UnlinkQuestion([5]));
        Assert.Contains("6 parts", MainViewModel.UnlinkQuestion([6]));
        Assert.Contains("2 objects", MainViewModel.UnlinkQuestion([3, 3]));

        // Single prims have nothing to unlink, however many they are
        Assert.Null(MainViewModel.UnlinkQuestion([1, 1, 1, 1, 1, 1, 1]));
        Assert.Null(MainViewModel.UnlinkQuestion([]));
    }
}
