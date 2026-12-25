using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class CameraPathTextTests
{
    [Fact]
    public void ViewsComeBackAsTheyWere()
    {
        CameraPathPoint[] points =
        [
            new(256123.45, 256200.1, 26.5, Math.PI * 0.75, -0.2, 1, 3),
            new(256130, 256210, 4000, -1, 0.5, 0.5, 12.5),
        ];

        var read = CameraPathText.Read(CameraPathText.Write(points));

        Assert.Equal(points.Length, read.Count);
        foreach (var (before, after) in points.Zip(read))
        {
            Assert.Equal(before.X, after.X, 2);
            Assert.Equal(before.Y, after.Y, 2);
            Assert.Equal(before.Z, after.Z, 2);
            Assert.Equal(before.Yaw, after.Yaw, 3);
            Assert.Equal(before.Pitch, after.Pitch, 3);
            Assert.Equal(before.FieldOfView, after.FieldOfView, 3);
            Assert.Equal(before.Seconds, after.Seconds);
        }
    }

    [Fact]
    public void AViewIsFoundInALineOfChat()
    {
        var read = CameraPathText.Read("hello\r\n[12:01] Some One: camera 1 2 3 facing 90 up 0 angle 60 after 0\r\nbye");

        var point = Assert.Single(read);
        Assert.Equal(Math.PI / 2, point.Yaw, 6);
        Assert.Equal(CameraPathPoint.ShortestSeconds, point.Seconds);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("camera one two three")]
    [InlineData("camera 1 2 3 facing 90 up 0 angle 0 after 3")]
    [InlineData("camera NaN 2 3 facing 90 up 0 angle 60 after 3")]
    [InlineData("camera 1 2 3 facing 90 down 0 angle 60 after 3")]
    public void OtherTextIsNoView(string? text) => Assert.Empty(CameraPathText.Read(text));
}
