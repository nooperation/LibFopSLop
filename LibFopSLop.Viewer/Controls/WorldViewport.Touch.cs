using Avalonia;
using Avalonia.Input;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Fingers on the world. One finger turns, two orbit the camera and zoom, a tap is a click, and holding a finger still
    /// opens the menu of what is under it. The official viewer has no touch interface to follow.
    /// </summary>
    public partial class WorldViewport
    {
        // Half a turn takes about the width of a phone
        private const float TouchRadiansPerPixel = 0.0075f;
        private static readonly TimeSpan s_doubleTapTime = TimeSpan.FromMilliseconds(350);

        private readonly TouchGestures _touch = new();
        private DispatcherTimer? _touchHold;
        private bool _touchSteers;
        private Point _lastTap;
        private long _lastTapTime;

        /// <summary>Whether fingers have gestures of their own. Off, they act as a mouse does.</summary>
        internal bool UsesTouchGestures { get; set; }

        private bool IsTouch(PointerEventArgs e) => UsesTouchGestures && e.Pointer.Type == PointerType.Touch;

        private void PressFinger(PointerPressedEventArgs e)
        {
            // Takes the keyboard off the screen too
            Focus();
            e.Pointer.Capture(this);
            e.Handled = true;
            _touch.Press(e.Pointer.Id, e.GetPosition(this));
            _touchHold ??= new DispatcherTimer(TouchGestures.HoldTime, DispatcherPriority.Input, OnTouchHeld);
            _touchHold.Stop();
            if (_touch.MayBeTap)
            {
                _touchHold.Start();
            }
            else
            {
                EndTouchSteering();
            }
        }

        private void MoveFinger(PointerEventArgs e)
        {
            e.Handled = true;
            var motion = _touch.Move(e.Pointer.Id, e.GetPosition(this));
            if (motion.Fingers == 0 || Camera is not { } camera)
            {
                return;
            }

            var yaw = (float)motion.Delta.X * TouchRadiansPerPixel;
            var pitch = (float)motion.Delta.Y * TouchRadiansPerPixel;
            if (_mouselookMode)
            {
                // What is seen follows the finger, where a mouse moves the look
                MouselookLookRequested?.Invoke(this, new WorldMouselookLookRequest(-(float)motion.Delta.X, -(float)motion.Delta.Y));
            }
            else if (motion.Fingers == 1 && camera.IsFollowingAvatar && IsSelfSeated?.Invoke() != true)
            {
                _touchSteers = true;
                CameraSteerRequested?.Invoke(this, new WorldCameraSteerRequest(yaw));
                camera.Orbit(0, pitch);
            }
            else
            {
                camera.Orbit(-yaw, pitch);
                // Never into the first person: there is no way back with fingers
                if (motion.Spread != 1)
                {
                    camera.WheelZoom((float)(Math.Log2(motion.Spread) * 4));
                }
            }

            RequestNextFrameRendering();
        }

        private void LiftFinger(PointerReleasedEventArgs e)
        {
            e.Handled = true;
            var tap = _touch.Release(e.Pointer.Id);
            e.Pointer.Capture(null);
            _touchHold?.Stop();
            if (_touch.HasFingers == false)
            {
                EndTouchSteering();
            }

            if (tap is { } position)
            {
                Tap(position);
            }
        }

        private void LoseFinger(IPointer pointer)
        {
            _touch.Cancel(pointer.Id);
            if (_touch.HasFingers == false)
            {
                _touchHold?.Stop();
                EndTouchSteering();
            }
        }

        private void Tap(Point position)
        {
            var now = Environment.TickCount64;
            var isSecond = now - _lastTapTime < s_doubleTapTime.TotalMilliseconds
                && Math.Abs(position.X - _lastTap.X) + Math.Abs(position.Y - _lastTap.Y) < TouchGestures.Slop * 3;
            _lastTap = position;
            _lastTapTime = isSecond ? 0 : now;
            DiagnosticsHub.Record("pointer", "Tap.", new { x = Math.Round(position.X, 1), y = Math.Round(position.Y, 1), isSecond });
            if (TryHandleScriptErrorIconClick(position) || (isSecond && TryHandleDoubleClickNavigation(position, KeyModifiers.None)))
            {
                return;
            }

            BeginPointerInteraction(position, "left", KeyModifiers.None);
            HandlePointerRelease(MouseButton.Left, position);
            RequestNextFrameRendering();
        }

        private void OnTouchHeld(object? sender, EventArgs e)
        {
            _touchHold?.Stop();
            if (_touch.Hold() is { } position)
            {
                DiagnosticsHub.Record("pointer", "Finger held.", new { x = Math.Round(position.X, 1), y = Math.Round(position.Y, 1) });
                BeginPointerInteraction(position, "right", KeyModifiers.None);
                RequestNextFrameRendering();
            }
        }

        private void EndTouchSteering()
        {
            if (_touchSteers)
            {
                _touchSteers = false;
                CameraSteerEnded?.Invoke(this, EventArgs.Empty);
            }
        }
    }
}
