using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.Input;

namespace LibFopSLop.Phone;

/// <summary>A picture looked at with the fingers: two apart come closer, one moves it, a double tap does either way.</summary>
internal sealed class ZoomPicture : Control
{
    private readonly TouchGestures _touch = new();
    private readonly FingerZoom _zoom = new();
    private Bitmap _picture;
    private bool _isSecondTap;

    public ZoomPicture(Bitmap picture)
    {
        _picture = picture;
        ClipToBounds = true;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
    }

    /// <summary>It is looked at closer than it was loaded for.</summary>
    public event Action? CameCloser;

    /// <summary>The same with more detail.</summary>
    public void Replace(Bitmap picture)
    {
        _picture = picture;
        _zoom.SetSizes(Bounds.Size, picture.Size);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        // Fingers beside the picture count as well
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        context.DrawImage(_picture, new Rect(_picture.Size), _zoom.Place);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _zoom.SetSizes(finalSize, _picture.Size);
        return finalSize;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _touch.Press(e.Pointer.Id, e.GetPosition(this));
        _isSecondTap = e.ClickCount == 2;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var motion = _touch.Move(e.Pointer.Id, e.GetPosition(this));
        if (motion.Fingers == 0)
        {
            return;
        }

        _zoom.Move(motion.Delta);
        if (motion.Fingers == 2)
        {
            _zoom.ZoomAround(_touch.Centre, motion.Spread);
        }

        Changed();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var tap = _touch.Release(e.Pointer.Id);
        e.Pointer.Capture(null);
        e.Handled = true;
        if (tap is { } point && _isSecondTap)
        {
            _isSecondTap = false;
            _zoom.Toggle(point);
            Changed();
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _touch.Cancel(e.Pointer.Id);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private void Changed()
    {
        InvalidateVisual();
        if (_zoom.IsCloser)
        {
            CameCloser?.Invoke();
        }
    }

    private sealed class Peer(ZoomPicture owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
    }
}
