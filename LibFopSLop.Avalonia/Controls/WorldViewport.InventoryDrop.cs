using System.Diagnostics;
using System.Numerics;
using Avalonia;
using Avalonia.Input;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Inventory rows dragged from the inventory window onto the world view (IN5, LLToolDragAndDrop::dragOrDrop3D,
    /// lltooldraganddrop.cpp:796-933). The viewport only picks; the shell decides acceptance and performs the drop.
    /// </summary>
    public sealed partial class WorldViewport
    {
        // A drag over the world fires DragOver on every pointer move; a scene pick costs a few milliseconds, so
        // repeated events reuse the last answer while the pointer and modifiers stay put or for a short interval.
        private const double DragPickIntervalSeconds = 0.05;
        private const double DragPickMovePixels = 3;

        private WorldInventoryDragPick? _lastDragPick;
        private Point _lastDragPickPoint;
        private long _lastDragPickTimestamp;
        private bool? _lastDragAccepted;

        /// <summary>Asked on drag-over: true copies, false moves, null refuses (the shell runs InventoryWorldDrop.Plan).</summary>
        public Func<WorldInventoryDragPick, bool?>? InventoryDragEvaluator { get; set; }

        public event EventHandler<WorldInventoryDragPick>? InventoryDropped;

        /// <summary>
        /// What is under an inventory drag: an object (HUD or world, with its face), an avatar (the picked id is the
        /// avatar or one of its attachments), or land. Hit and Camera are scene positions.
        /// </summary>
        public sealed record WorldInventoryDragPick(
            Guid ObjectId,
            int Face,
            bool IsHud,
            bool IsLand,
            Vector3 Hit,
            Vector3 Camera,
            KeyModifiers Modifiers);

        private void WireInventoryDrop()
        {
            DragDrop.SetAllowDrop(this, true);
            AddHandler(DragDrop.DragOverEvent, OnInventoryDragOver);
            AddHandler(DragDrop.DragLeaveEvent, (_, _) => ResetInventoryDragPick());
            AddHandler(DragDrop.DropEvent, OnInventoryDrop);
        }

        private void OnInventoryDragOver(object? sender, DragEventArgs e)
        {
            if (e.DataTransfer.Contains(DataFormat.File))
            {
                // The main window takes files
                return;
            }

            if (InventoryDragEvaluator is not { } evaluate)
            {
                e.DragEffects = DragDropEffects.None;
                return;
            }

            var point = e.GetPosition(this);
            var now = Stopwatch.GetTimestamp();
            var reuse = _lastDragPick is { } last
                && last.Modifiers == e.KeyModifiers
                && (Math.Abs(point.X - _lastDragPickPoint.X) < DragPickMovePixels && Math.Abs(point.Y - _lastDragPickPoint.Y) < DragPickMovePixels
                    || Stopwatch.GetElapsedTime(_lastDragPickTimestamp, now).TotalSeconds < DragPickIntervalSeconds);
            if (reuse == false)
            {
                _lastDragPick = PickForInventoryDrop(point, e.KeyModifiers);
                _lastDragPickPoint = point;
                _lastDragPickTimestamp = now;
                _lastDragAccepted = _lastDragPick is { } pick ? evaluate(pick) : null;
            }

            e.DragEffects = _lastDragAccepted switch
            {
                true => DragDropEffects.Copy,
                false => DragDropEffects.Move,
                null => DragDropEffects.None,
            };
            e.Handled = true;
        }

        private void OnInventoryDrop(object? sender, DragEventArgs e)
        {
            if (e.DataTransfer.Contains(DataFormat.File))
            {
                return;
            }

            // The drop always picks again at the release point so it acts on what is under the pointer now.
            var pick = PickForInventoryDrop(e.GetPosition(this), e.KeyModifiers);
            ResetInventoryDragPick();
            if (pick is null || InventoryDragEvaluator?.Invoke(pick) is null)
            {
                e.DragEffects = DragDropEffects.None;
                return;
            }

            e.Handled = true;
            InventoryDropped?.Invoke(this, pick);
        }

        private void ResetInventoryDragPick()
        {
            _lastDragPick = null;
            _lastDragAccepted = null;
        }

        /// <summary>Diagnostics (IN5): the drag pick a drop at this viewport point would use.</summary>
        internal WorldInventoryDragPick? PickForInventoryDrop(Point point, KeyModifiers modifiers)
        {
            EnsureUiThread();
            var camera = Camera?.CapturePose().Eye ?? Vector3.Zero;
            var viewportSize = new Vector2((float)Bounds.Width, (float)Bounds.Height);
            if (viewportSize.X <= 0 || viewportSize.Y <= 0)
            {
                return null;
            }

            if (TryPickHud(point, viewportSize, out var hudPick))
            {
                return new WorldInventoryDragPick(hudPick.ObjectId, hudPick.FaceIndex, IsHud: true, IsLand: false, Vector3.Zero, camera, modifiers);
            }

            if (TryPickAt(point, includeTerrain: true, out var objectId, out var hit, out _, out var surface) == false)
            {
                return null;
            }

            // A terrain hit has no object id (TryPickHoverAt's land convention).
            var land = objectId == Guid.Empty;
            if (land && IsLandPickPosition(hit) == false)
            {
                return null;
            }

            // TryPickAt reports render-space hits (Y up); the drop works in Second Life region space like the camera.
            return new WorldInventoryDragPick(objectId, surface?.FaceIndex ?? -1, IsHud: false, land, SecondLifeCoordinates.ToSecondLifePosition(hit), camera, modifiers);
        }
    }
}
