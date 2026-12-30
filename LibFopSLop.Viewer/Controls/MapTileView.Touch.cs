using Avalonia;
using Avalonia.Input;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>Fingers on the map: one or two move it, two apart or together zoom around the place between them, a tap chooses.</summary>
    public sealed partial class MapTileView
    {
        private readonly TouchGestures _touch = new();
        private readonly PinchSteps _pinch = new();

        private void OnTouchPressed(PointerPressedEventArgs e)
        {
            _touch.Press(e.Pointer.Id, e.GetPosition(this));
            _pinch.Reset();
            e.Pointer.Capture(this);
            e.Handled = true;
        }

        private void OnTouchMoved(PointerEventArgs e)
        {
            var point = e.GetPosition(this);
            var motion = _touch.Move(e.Pointer.Id, point);
            e.Handled = true;
            if (motion.Fingers == 0)
            {
                return;
            }

            MoveBy(point - motion.Delta, point);
            Panned?.Invoke(this, EventArgs.Empty);
            var step = motion.Fingers == 2 ? _pinch.Add(motion.Spread) : 0;
            if (step != 0)
            {
                ZoomAround(_touch.Centre, isCloser: step > 0);
            }
        }

        private void OnTouchReleased(PointerReleasedEventArgs e)
        {
            _pinch.Reset();
            var tap = _touch.Release(e.Pointer.Id);
            e.Pointer.Capture(null);
            e.Handled = true;
            if (tap is { } point && ToRegion(point) is { RegionX: >= 0, RegionY: >= 0 } place)
            {
                RegionClicked?.Invoke(this, new MapRegionClickedEventArgs(place.RegionX, place.RegionY));
            }
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            _touch.Cancel(e.Pointer.Id);
        }

        /// <summary>Moves the map so that what was under one point is under another.</summary>
        private void MoveBy(Point from, Point to)
        {
            var (fromX, fromY) = ToRegion(from);
            var (toX, toY) = ToRegion(to);
            CenterRegionX = MapTileMath.ClampRegionCoordinate(CenterRegionX + fromX - toX);
            CenterRegionY = MapTileMath.ClampRegionCoordinate(CenterRegionY + fromY - toY);
        }

        private void ZoomAround(Point point, bool isCloser)
        {
            var (regionX, regionY) = ToRegion(point);
            if (AllowZoomGestures)
            {
                Zoom = MapTileMath.ClampZoom(Zoom + (isCloser ? -1 : 1));
            }
            else
            {
                DetailZoomRequested?.Invoke(this, isCloser);
            }

            var (newX, newY) = ToRegion(point);
            CenterRegionX = MapTileMath.ClampRegionCoordinate(CenterRegionX + regionX - newX);
            CenterRegionY = MapTileMath.ClampRegionCoordinate(CenterRegionY + regionY - newY);
        }
    }
}
