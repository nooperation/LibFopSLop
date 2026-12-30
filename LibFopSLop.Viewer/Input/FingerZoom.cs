using Avalonia;

namespace LibFopSLop.Avalonia.Input;

/// <summary>Where a picture lies that is looked at closer: never smaller than it fits, never with an empty edge it could cover.</summary>
internal sealed class FingerZoom
{
    private const double Closest = 8;
    private const double TapCloser = 2.5;

    private Size _view;
    private Size _picture;
    private double _scale = 1;
    // Of its middle from the middle of the view
    private Vector _offset;

    public bool IsCloser => _scale > 1;

    public Rect Place
    {
        get
        {
            var size = Shown();
            return new Rect(((_view.Width - size.Width) / 2) + _offset.X, ((_view.Height - size.Height) / 2) + _offset.Y, size.Width, size.Height);
        }
    }

    /// <summary>The screen was turned, or the same picture came with more detail.</summary>
    public void SetSizes(Size view, Size picture)
    {
        (_view, _picture) = (view, picture);
        Keep();
    }

    public void Move(Vector delta)
    {
        _offset += delta;
        Keep();
    }

    /// <summary>What is under the point stays there.</summary>
    public void ZoomAround(Point point, double factor)
    {
        var scale = Math.Clamp(_scale * factor, 1, Closest);
        var fromMiddle = point - new Point(_view.Width / 2, _view.Height / 2);
        _offset = fromMiddle - ((fromMiddle - _offset) * (scale / _scale));
        _scale = scale;
        Keep();
    }

    /// <summary>A double tap: closer to that place, or back to all of it.</summary>
    public void Toggle(Point point) => ZoomAround(point, IsCloser ? 1 / Closest : TapCloser);

    private Size Shown()
    {
        if (_picture.Width <= 0 || _picture.Height <= 0)
        {
            return default;
        }

        return _picture * (_scale * Math.Min(_view.Width / _picture.Width, _view.Height / _picture.Height));
    }

    private void Keep()
    {
        var size = Shown();
        var (sideways, upwards) = (Math.Max(0, size.Width - _view.Width) / 2, Math.Max(0, size.Height - _view.Height) / 2);
        _offset = new Vector(Math.Clamp(_offset.X, -sideways, sideways), Math.Clamp(_offset.Y, -upwards, upwards));
    }
}
