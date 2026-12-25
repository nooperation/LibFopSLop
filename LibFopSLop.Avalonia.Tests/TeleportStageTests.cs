using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class TeleportStageTests
{
    [Theory]
    [InlineData("sending_dest", "Sending to destination.")]
    [InlineData("contacting", "Contacting new region.")]
    [InlineData(" arriving ", "Arriving…")]
    [InlineData("Some region text", "Some region text")]
    public void StageNamesReadAsSentences(string message, string expected)
    {
        Assert.Equal(expected, MainViewModel.DescribeTeleportStage(message));
    }

    [Fact]
    public void ACalledOffTeleportIsNotAFailure()
    {
        Assert.Equal("Teleport cancelled.", ErrorText.Describe(new RemoteTeleportException(RemoteTeleportException.Cancelled, "The teleport was cancelled.")));
    }
}
