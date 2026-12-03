using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ErrorTextTests
{
    [Fact]
    public void StaleLandmarkReasonExplainsTheMissingRegion()
    {
        var text = ErrorText.Describe(new RemoteTeleportException("RemoteTeleportFailed", "no_host"));

        Assert.Contains("Unable to find the destination region", text);
        Assert.Contains("no longer exist", text);
    }

    [Fact]
    public void ReadableTeleportDetailIsPreserved()
    {
        var text = ErrorText.Describe(new RemoteTeleportException(
            "RemoteTeleportFailed",
            "Blocked from Test Region"));

        Assert.Equal("Blocked from Test Region", text);
    }

    [Fact]
    public void MissingLandmarkRegionExplainsTheTimeout()
    {
        var text = ErrorText.Describe(new RegionException("RegionHandleTimeout"));

        Assert.Contains("did not respond", text);
        Assert.Contains("no longer exists", text);
    }
}
