using System.Numerics;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class LinkTargetTests
{
    private const string Id = "1e74751f-3c45-44a1-8726-cf424b3c0403";

    [Theory]
    [InlineData("secondlife://Dore/128/64/30")]
    [InlineData("secondlife:///app/teleport/Dore/128/64/30")]
    [InlineData("secondlife:///app/worldmap/Dore/128/64/30")]
    [InlineData("https://maps.secondlife.com/secondlife/Dore/128/64/30")]
    public void APlace(string link)
    {
        var target = LinkTarget.Of(link);
        Assert.Equal(new LinkedPlace("Dore", new Vector3(128, 64, 30)), target?.Place);
    }

    [Theory]
    [InlineData("about")]
    [InlineData("pay")]
    [InlineData("requestfriend")]
    public void APersonWhateverTheLinkWantsDone(string what)
    {
        Assert.Equal(new LinkTarget(null, Guid.Parse(Id), false), LinkTarget.Of($"secondlife:///app/agent/{Id}/{what}"));
    }

    [Fact]
    public void AGroup()
    {
        Assert.Equal(new LinkTarget(null, Guid.Parse(Id), true), LinkTarget.Of($"secondlife:///app/group/{Id}/about"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://example.com/")]
    [InlineData("secondlife:///app/agent/not-an-id/about")]
    [InlineData("secondlife:///app/agent/00000000-0000-0000-0000-000000000000/about")]
    [InlineData("secondlife:///app/wear_folder/?folder_name=x")]
    [InlineData("secondlife:///app/chat/0/hello")]
    [InlineData("file:///etc/hosts")]
    public void NothingElse(string? link)
    {
        Assert.Null(LinkTarget.Of(link));
    }
}
