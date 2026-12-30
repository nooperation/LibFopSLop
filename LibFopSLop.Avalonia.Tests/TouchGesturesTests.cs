using Avalonia;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class TouchGesturesTests
{
    private readonly TouchGestures _touch = new();

    [Fact]
    public void LiftingAStillFingerTaps()
    {
        _touch.Press(1, new Point(100, 100));
        Assert.Equal(0, _touch.Move(1, new Point(104, 103)).Fingers);
        Assert.Equal(new Point(100, 100), _touch.Release(1));
        Assert.False(_touch.HasFingers);
    }

    [Fact]
    public void ADragNeitherTapsNorJumps()
    {
        _touch.Press(1, new Point(100, 100));
        Assert.Equal(0, _touch.Move(1, new Point(120, 100)).Fingers);
        Assert.Equal(new TouchMotion(1, new Vector(5, -2), 1), _touch.Move(1, new Point(125, 98)));
        Assert.Null(_touch.Hold());
        Assert.Null(_touch.Release(1));
    }

    [Fact]
    public void AHeldFingerDoesNothingMore()
    {
        _touch.Press(1, new Point(100, 100));
        Assert.Equal(new Point(100, 100), _touch.Hold());
        Assert.Equal(0, _touch.Move(1, new Point(200, 100)).Fingers);
        Assert.Null(_touch.Release(1));
        _touch.Press(1, new Point(50, 50));
        Assert.Equal(new Point(50, 50), _touch.Release(1));
    }

    [Fact]
    public void TwoFingersPinchAndDrag()
    {
        _touch.Press(1, new Point(100, 100));
        _touch.Press(2, new Point(200, 100));
        Assert.False(_touch.MayBeTap);
        Assert.Equal(new TouchMotion(2, new Vector(50, 0), 2), _touch.Move(2, new Point(300, 100)));
        Assert.Null(_touch.Release(2));
        // The other goes on by itself, from where it is
        Assert.Equal(new TouchMotion(1, new Vector(0, 10), 1), _touch.Move(1, new Point(100, 110)));
        Assert.Null(_touch.Release(1));
    }

    [Fact]
    public void AThirdFingerIsNotLookedAt()
    {
        _touch.Press(1, new Point(0, 0));
        _touch.Press(2, new Point(100, 0));
        _touch.Press(3, new Point(50, 50));
        Assert.Equal(0, _touch.Move(3, new Point(90, 90)).Fingers);
        Assert.Null(_touch.Release(3));
        Assert.True(_touch.HasFingers);
    }

    [Fact]
    public void AFingerTakenAwayDoesNotTap()
    {
        _touch.Press(1, new Point(0, 0));
        _touch.Cancel(1);
        Assert.Null(_touch.Release(1));
        Assert.False(_touch.HasFingers);
    }

    [Theory]
    [InlineData(0, -0.2, MovementControls.None)]
    [InlineData(0, -1, MovementControls.Forward)]
    [InlineData(0.2, 1, MovementControls.Backward)]
    [InlineData(-1, 0.1, MovementControls.TurnLeft)]
    [InlineData(0.7, -0.7, MovementControls.Forward | MovementControls.TurnRight)]
    public void TheStickHasEightDirections(double x, double y, MovementControls expected)
    {
        Assert.Equal(expected, TouchStick.ControlsFor(new Vector(x, y)));
    }
}
