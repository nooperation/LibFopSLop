using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>The stick to walk with. It holds the same controls as the arrow keys of a computer.</summary>
internal sealed class MoveStick : Control
{
    private const double Radius = 60;
    private static readonly IPen s_edge = new Pen(PhoneStyle.Dark.Quiet, 1.5).ToImmutable();

    private IPointer? _finger;
    private Vector _push;
    private MovementControls _held;

    public MoveStick()
    {
        Width = Height = Radius * 2;
        AutomationProperties.SetName(this, "Walk");
        // The view can go while a finger is on it
        DetachedFromVisualTree += (_, _) => LetGo();
    }

    public event Action<MovementControls>? Pressed;

    public event Action<MovementControls>? Released;

    public override void Render(DrawingContext context)
    {
        var centre = new Point(Radius, Radius);
        context.DrawEllipse(PhoneStyle.OverWorld, s_edge, centre, Radius - 1, Radius - 1);
        context.DrawEllipse(PhoneStyle.Dark.Quiet, null, centre + (_push * Radius * 0.6), 22, 22);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        e.Handled = true;
        if (_finger is null)
        {
            _finger = e.Pointer;
            e.Pointer.Capture(this);
            Push(e.GetPosition(this));
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (ReferenceEquals(e.Pointer, _finger))
        {
            e.Handled = true;
            Push(e.GetPosition(this));
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (ReferenceEquals(e.Pointer, _finger))
        {
            e.Handled = true;
            LetGo();
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (ReferenceEquals(e.Pointer, _finger))
        {
            LetGo();
        }
    }

    /// <summary>Stands still again, also when Android takes the app away from under the finger.</summary>
    public void LetGo()
    {
        _finger = null;
        _push = default;
        Hold(MovementControls.None);
        InvalidateVisual();
    }

    private void Push(Point position)
    {
        var push = new Vector(position.X - Radius, position.Y - Radius) / Radius;
        _push = push.Length > 1 ? push / push.Length : push;
        Hold(TouchStick.ControlsFor(_push));
        InvalidateVisual();
    }

    private void Hold(MovementControls controls)
    {
        var gone = _held & ~controls;
        var added = controls & ~_held;
        _held = controls;
        if (gone != MovementControls.None)
        {
            Released?.Invoke(gone);
        }

        if (added != MovementControls.None)
        {
            Pressed?.Invoke(added);
        }
    }
}
