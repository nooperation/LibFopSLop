using System.Numerics;
using System.Text.Json;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class CameraPathTests
{
    private static CameraPathPoint At(double x, double y = 0, double yaw = 0, double seconds = 2) => new(x, y, 20, yaw, 0, 1, seconds);

    [Fact]
    public void GoesThroughEveryPlaceAtItsTime()
    {
        CameraPathPoint[] points = [At(0), At(10, 5, 1, seconds: 2), At(30, 5, 2, seconds: 4), At(30, 40, 3, seconds: 3)];
        var path = new CameraPath(points, isLoop: false);
        Assert.Equal(9, path.Duration, 6);
        foreach (var (index, seconds) in new[] { (0, 0d), (1, 2d), (2, 6d), (3, 9d) })
        {
            var place = path.At(seconds);
            Assert.Equal(points[index].X, place.X, 6);
            Assert.Equal(points[index].Y, place.Y, 6);
            Assert.Equal(points[index].Yaw, place.Yaw, 6);
        }

        Assert.False(path.IsOver(8.9));
        Assert.True(path.IsOver(9));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NeverJumps(bool isLoop)
    {
        var path = new CameraPath([At(0), At(10, 5, 3), At(30, 5, -3, seconds: 4), At(10, 40, -1.5, seconds: 8)], isLoop);
        var before = path.At(0);
        for (var seconds = 0.01; seconds < path.Duration * 2; seconds += 0.01)
        {
            var now = path.At(seconds);
            Assert.InRange(Math.Abs(now.X - before.X) + Math.Abs(now.Y - before.Y), 0, 0.5);
            Assert.InRange(Math.Abs(Math.IEEERemainder(now.Yaw - before.Yaw, Math.Tau)), 0, 0.1);
            before = now;
        }
    }

    [Fact]
    public void TurnsTheShorterWay()
    {
        var path = new CameraPath([At(0, yaw: 3), At(0, yaw: -3)], isLoop: false);
        Assert.Equal(Math.PI, Math.Abs(path.At(1).Yaw), 6);
    }

    [Fact]
    public void StandsStillBetweenTwoEqualPlaces()
    {
        var path = new CameraPath([At(0), At(10), At(10), At(20)], isLoop: false);
        for (var seconds = 2d; seconds <= 4; seconds += 0.1)
        {
            Assert.Equal(10, path.At(seconds).X, 6);
        }
    }

    [Fact]
    public void OnePlaceIsHeld()
    {
        var path = new CameraPath([At(7)], isLoop: true);
        Assert.False(path.IsOver(1000));
        Assert.Equal(7, path.At(1000).X);
    }

    [Fact]
    public void SuggestsACalmTime()
    {
        Assert.Equal(10, At(30).SuggestSeconds(At(0)));
        Assert.Equal(1, At(0.1).SuggestSeconds(At(0)));
        Assert.Equal(4.5, At(0, yaw: Math.PI).SuggestSeconds(At(0)));
    }

    [Fact]
    public void TheCameraFollowsAndGivesTheViewBack()
    {
        var camera = new WorldCamera();
        camera.Advance(1);
        var ended = 0;
        camera.PathEnded += () => ended++;
        var before = camera.CapturePose();
        var angle = camera.CaptureFieldOfView();
        camera.StartPath(new CameraPath([At(1010, 2010), At(1020, 2010)], isLoop: false), (1000, 2000));
        Assert.Equal(new Vector3(10, 10, 20), camera.CapturePose().Eye);
        Assert.Equal(1f, camera.CaptureFieldOfView(), 0.001f);

        // Neither the mouse nor the keys move it meanwhile
        camera.FlycamLook(100, 100);
        camera.ApplyFlycamInput(WorldFlycamInput.Forward, 0.1f);
        camera.Advance(1);
        Assert.Equal(15f, camera.CapturePose().Eye.X, 0.001f);
        Assert.Equal(1, camera.PathProgress!.Value.Seconds, 3);
        Assert.Equal(0, ended);

        camera.Advance(1.5f);
        Assert.Equal(1, ended);
        Assert.Null(camera.PathProgress);
        Assert.False(camera.Flycam);
        Assert.Equal(before.Eye, camera.CapturePose().Eye);
        Assert.Equal(angle, camera.CaptureFieldOfView());
    }

    [Fact]
    public void TheFreeCameraStaysFreeAfterwards()
    {
        var camera = new WorldCamera();
        camera.EnterFlycam();
        camera.StartPath(new CameraPath([At(10), At(20)], isLoop: false), (0, 0));
        camera.StopPath();
        Assert.True(camera.Flycam);
        camera.StartPath(new CameraPath([At(10), At(20)], isLoop: false), (0, 0));
        camera.ExitFlycam();
        Assert.False(camera.Flycam);
        Assert.Null(camera.PathProgress);
    }

    [Fact]
    public void KeptPathsSurviveTheSettingsFile()
    {
        var path = new SavedCameraPath("Tour", "Ahern", true, [At(1), At(2)]);
        var read = JsonSerializer.Deserialize<SavedCameraPath>(JsonSerializer.Serialize(path))!;
        Assert.True(read.IsUsable());
        Assert.Equal(path.Points, read.Points);
        Assert.False(new SavedCameraPath("Bad", "", false, [At(double.NaN)]).IsUsable());
        Assert.False(new SavedCameraPath("Bad", "", false, []).IsUsable());
    }

    [Theory]
    [InlineData("((brb", "((brb))")]
    [InlineData("((brb)", "((brb))")]
    [InlineData("((brb))", "((brb))")]
    [InlineData("[[one moment", "[[one moment]]")]
    [InlineData("/me ((waves", "/me ((waves))")]
    [InlineData("see ((this", "see ((this")]
    [InlineData("(brb", "(brb")]
    public void ClosesOutOfCharacterBrackets(string line, string sent)
    {
        Assert.Equal(sent, ChatBrackets.Close(line));
    }
}
