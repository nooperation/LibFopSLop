using System.Diagnostics;
using System.Numerics;
using Avalonia;
using Avalonia.Input;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Controls
{
    public sealed partial class WorldViewport
    {
        // GRAB_SENSITIVITY_X/Y (lltoolgrab.cpp:477-478) and MAX_OBJECT_Z (xform.h:33).
        private const float GrabSensitivity = 0.0075f;
        private const float MaxObjectZ = 4096f;

        private bool _objectGrabActive;
        private bool _grabVertical;
        private bool _grabSpin;
        private Vector3 _grabHiddenOffset;
        private Point _grabLastPointer;

        /// <summary>
        /// The viewer's EnableGrab setting: when true, a plain left click on a physical or touch-handling
        /// object grabs it, and Ctrl+left grabs any object (LLToolPie::getOverrideTool, DEFAULT_GRAB_MASK).
        /// </summary>
        public bool ObjectGrabEnabled { get; set; } = true;

        /// <summary>
        /// The region handle the viewport scene frame belongs to; grabs are limited to objects in it so
        /// GrabPosition stays in the target region's frame (neighbouring regions render at an offset).
        /// Zero allows every object (offline fixtures).
        /// </summary>
        public ulong ActiveRegionHandle { get; set; }

        public bool ObjectGrabActive => _objectGrabActive;

        /// <summary>A grab began: the clicked part, its linkset root, the root-frame offset and the pick surface.</summary>
        public sealed record WorldObjectGrabStart(
            Guid ObjectId,
            uint LocalId,
            Guid RootId,
            Vector3 GrabOffset,
            WorldObjectContextSurface? Surface,
            bool Vertical,
            bool Spin);

        /// <summary>One pointer update; the region-space point the grabbed root is dragged toward.</summary>
        public sealed record WorldObjectGrabMove(Vector3 GrabPosition);

        /// <summary>Spin-tool pointer delta in logical pixels and the camera left axis to pitch around.</summary>
        public sealed record WorldObjectSpinDelta(float DeltaX, float DeltaY, Vector3 PitchAxis);

        public event EventHandler<WorldObjectGrabStart>? ObjectGrabStarted;
        public event EventHandler<WorldObjectGrabMove>? ObjectGrabMoved;
        public event EventHandler<WorldObjectSpinDelta>? ObjectSpinDeltaRequested;
        public event EventHandler? ObjectGrabEnded;

        /// <summary>Why the last grab attempt did not start (null after a successful grab); diagnostics only.</summary>
        public string? LastGrabRejection { get; private set; }

        /// <summary>
        /// Answers whether the self avatar is seated. The viewer runs a Sit click action only when not
        /// already sitting; an already-seated click falls through to touch.
        /// </summary>
        public Func<bool>? IsSelfSeated { get; set; }

        /// <summary>A plain click ran an object's click action (Sit/Pay/Zoom; Touch is the grab path).</summary>
        public sealed record WorldObjectClickActionRequest(Guid ObjectId, ObjectClickAction Action, Vector3 FocusPosition);

        public event EventHandler<WorldObjectClickActionRequest>? ObjectClickActionRequested;

        /// <summary>What the last plain click resolved to (Sit, Pay, Zoom, Disabled, or a fell-through marker).</summary>
        public string? LastClickAction { get; private set; }

        /// <summary>
        /// LLToolPie's final_click_action (lltoolpie.cpp:477-497): a typed action on the clicked part wins;
        /// otherwise the linkset root's action applies, and a disabled root disables the linkset unless the
        /// part defines its own action. Touch means "no action"; the click falls through to touch.
        /// </summary>
        public static ObjectClickAction ResolveClickAction(ObjectClickAction objectAction, ObjectClickAction parentAction)
        {
            if (parentAction == ObjectClickAction.Disabled || objectAction != ObjectClickAction.Touch)
            {
                return objectAction;
            }

            return parentAction;
        }

        /// <summary>
        /// Runs the viewer's plain-left-click object action before the grab/touch path
        /// (LLToolPie::handleLeftClickPick, lltoolpie.cpp:280-340): Sit sits unless already seated, Pay opens
        /// the pay flow when the object takes money, Zoom focuses the camera, and Disabled consumes the
        /// click. Touch and the unimplemented Buy/Open/Play/OpenMedia actions fall through.
        /// </summary>
        private bool TryPerformClickAction(Point position)
        {
            LastClickAction = null;
            if (_mouselookMode || Scene is not { } scene)
            {
                // Click actions belong to the pie tool; mouselook clicks go to the grab/touch path.
                return false;
            }

            if (TryPickAt(position, includeTerrain: false, out var objectId, out var hit, out var isHud, out _) == false
                || objectId == Guid.Empty
                || isHud)
            {
                return false;
            }

            if (scene.TryGetObject(objectId, out var picked) == false
                || picked is null
                || picked.Shape == WorldPrimitiveShape.Avatar
                || picked.AttachmentPoint != 0
                || IsSelfAvatarOrAttachment(objectId))
            {
                return false;
            }

            var root = picked;
            while (root.ParentLocalId != 0
                && scene.TryGetObjectByLocalId(root.ParentLocalId, out var parent)
                && parent is not null)
            {
                root = parent;
            }

            var action = ResolveClickAction(
                picked.ClickAction,
                root.Id == picked.Id ? ObjectClickAction.Touch : root.ClickAction);
            if (action is not (ObjectClickAction.Sit or ObjectClickAction.Pay or ObjectClickAction.Zoom
                or ObjectClickAction.Buy or ObjectClickAction.Open or ObjectClickAction.Disabled))
            {
                // Touch (0) and the unimplemented Play/OpenMedia media actions fall through to
                // grab/touch. Open is handled: the official consumes the click even when the object
                // cannot be opened (lltoolpie.cpp:345-356).
                return false;
            }

            LastClickAction = action.ToString();
            if (action == ObjectClickAction.Disabled)
            {
                // useClickAction's CLICK_ACTION_DISABLED branch consumes the click without touching.
                return true;
            }

            if (action == ObjectClickAction.Sit && IsSelfSeated?.Invoke() == true)
            {
                // Already seated: the viewer refuses to sit again and falls through to touch
                // (lltoolpie.cpp:315-322).
                LastClickAction = "SitFellThrough";
                return false;
            }

            if (action == ObjectClickAction.Pay
                && (picked.Flags & ObjectFlags.TakesMoney) == 0
                && (root.Flags & ObjectFlags.TakesMoney) == 0)
            {
                // A Pay object that does not take money falls through to touch (lltoolpie.cpp:325-340).
                LastClickAction = "PayFellThrough";
                return false;
            }

            var focus = SecondLifeCoordinates.ToSecondLifePosition(hit);
            DiagnosticsHub.Record("pointer", "Click action requested.", new
            {
                objectId,
                action = action.ToString(),
                focus = new[] { focus.X, focus.Y, focus.Z },
            });
            ObjectClickActionRequested?.Invoke(this, new WorldObjectClickActionRequest(objectId, action, focus));
            return true;
        }

        /// <summary>
        /// Starts the viewer grab tool on the object under <paramref name="position"/>. A plain press grabs
        /// only physical or touch-handling objects; <paramref name="overrideGrab"/> (Ctrl) grabs anything,
        /// with Ctrl+Shift selecting the spin mode and Ctrl alone starting a vertical drag, matching
        /// LLToolPie::handleLeftClickPick and LLToolGrabBase::handleObjectHit (lltoolpie.cpp:400-417,
        /// lltoolgrab.cpp:216-310).
        /// </summary>
        private bool TryBeginObjectGrab(Point position, KeyModifiers modifiers, bool overrideGrab)
        {
            bool Reject(string reason)
            {
                LastGrabRejection = reason;
                return false;
            }

            if (ObjectGrabEnabled == false)
            {
                return Reject("disabled");
            }

            if (_objectGrabActive)
            {
                return Reject("busy");
            }

            if (Scene is not { } scene || Camera is not { } camera)
            {
                return Reject("unavailable");
            }

            if (TryPickAt(position, includeTerrain: false, out var objectId, out var hit, out var isHud, out var surface) == false
                || objectId == Guid.Empty)
            {
                return Reject("no-pick");
            }

            if (isHud)
            {
                return Reject("hud");
            }

            if (scene.TryGetObject(objectId, out var picked) == false || picked is null)
            {
                return Reject("unknown-object");
            }

            if (picked.Shape == WorldPrimitiveShape.Avatar)
            {
                return Reject("avatar");
            }

            if (picked.AttachmentPoint != 0 || IsSelfAvatarOrAttachment(objectId))
            {
                return Reject("attachment");
            }

            var flags = picked.Flags;
            var grabbed = overrideGrab || (flags & (ObjectFlags.Physics | ObjectFlags.HandlesTouch)) != 0;
            if (grabbed == false)
            {
                return Reject("not-grabbable");
            }

            // GrabPosition is region-local to the object's region; a neighbour's rendered position is
            // shifted into this scene frame, so only same-region grabs keep the wire position correct.
            if (ActiveRegionHandle != 0 && picked.RegionHandle != 0 && picked.RegionHandle != ActiveRegionHandle)
            {
                return Reject("other-region");
            }

            var root = picked;
            while (root.ParentLocalId != 0
                && scene.TryGetObjectByLocalId(root.ParentLocalId, out var parent)
                && parent is not null)
            {
                root = parent;
            }

            if (root.ParentLocalId != 0)
            {
                return Reject("root-missing");
            }

            var shift = (modifiers & KeyModifiers.Shift) != 0;
            var vertical = overrideGrab && shift == false;
            var spin = overrideGrab && shift;
            var partWorld = picked.ParentLocalId == 0
                ? picked.Position
                : root.Position + Vector3.Transform(picked.Position, root.Rotation);
            var grabOffset = Vector3.Transform(
                root.Position - partWorld,
                Quaternion.Conjugate(Quaternion.Normalize(root.Rotation)));

            LastGrabRejection = null;
            _grabVertical = vertical;
            _grabSpin = spin;
            _grabLastPointer = position;
            _grabHiddenOffset = root.Position - camera.CapturePose().Eye;
            _grabTargetSl = root.Position;
            _objectGrabActive = true;
            SetSelectedObject(null);
            // LLToolGrabBase::handleObjectHit points the avatar at the picked surface for the drag; the
            // selection clear above already published the CLEAR row.
            PointAtChanged?.Invoke(this, new WorldPointAtRequest(picked.Id, PointAtLocalOffset(picked, hit), Grab: true));
            ObjectGrabStarted?.Invoke(this, new WorldObjectGrabStart(objectId, picked.LocalId, root.Id, grabOffset, surface, vertical, spin));
            DiagnosticsHub.Record("pointer", "Object grab started.", new
            {
                objectId,
                rootId = root.Id,
                physics = (flags & ObjectFlags.Physics) != 0,
                handlesTouch = (flags & ObjectFlags.HandlesTouch) != 0,
                canMove = (flags & ObjectFlags.CanMove) != 0,
                vertical,
                spin,
                overridden = overrideGrab,
            });
            return true;
        }

        /// <summary>Third-person grab pointer update: deltas from the logical pointer position.</summary>
        private void UpdateObjectGrab(Point position)
        {
            var dx = (float)(position.X - _grabLastPointer.X);
            var dy = (float)(position.Y - _grabLastPointer.Y);
            _grabLastPointer = position;
            if (dx != 0 || dy != 0)
            {
                ApplyObjectGrabDelta(dx, dy);
            }
        }

        /// <summary>
        /// The viewer's grab-plane math (LLToolGrabBase::handleHoverActive / handleHoverNonPhysical,
        /// lltoolgrab.cpp:596-668,838-876): horizontal drags move along the camera-left and
        /// toward-camera axes, vertical drags along the camera-up axis, spin drags rotate instead.
        /// The hidden offset is measured from the camera, and the sent point is clamped to land height.
        /// </summary>
        private void ApplyObjectGrabDelta(float dx, float dy)
        {
            if (Camera is not { } camera)
            {
                return;
            }

            var pose = camera.CapturePose();
            var forward = pose.Focus - pose.Eye;
            if (forward.LengthSquared() < 0.000001f)
            {
                return;
            }

            forward = Vector3.Normalize(forward);
            // LLViewerCamera::getLeftAxis is up x at (LLCoordFrame::lookDir, llcoordframe.cpp:614-632).
            var left = Vector3.Cross(pose.Up, forward);
            if (left.LengthSquared() < 0.000001f)
            {
                left = Vector3.Cross(Vector3.UnitZ, forward);
            }

            left = Vector3.Normalize(left);
            if (_grabSpin)
            {
                ObjectSpinDeltaRequested?.Invoke(this, new WorldObjectSpinDelta(dx, dy, left));
                return;
            }

            var xPart = new Vector3(left.X, left.Y, 0);
            if (xPart.LengthSquared() < 0.000001f)
            {
                // Looking straight down: the camera left axis is vertical; fall back to screen right.
                xPart = new Vector3(forward.Y, -forward.X, 0);
            }

            if (xPart.LengthSquared() < 0.000001f)
            {
                return;
            }

            xPart = Vector3.Normalize(xPart);
            Vector3 yPart;
            if (_grabVertical)
            {
                yPart = Vector3.Normalize(pose.Up);
            }
            else
            {
                // "Drag toward camera": x_part % z_axis, horizontal (lltoolgrab.cpp:611-616).
                yPart = Vector3.Cross(xPart, Vector3.UnitZ);
                yPart.Z = 0;
                yPart = yPart.LengthSquared() < 0.000001f ? Vector3.UnitY : Vector3.Normalize(yPart);
            }

            _grabHiddenOffset += (xPart * (-dx * GrabSensitivity)) + (yPart * (dy * GrabSensitivity));
            var grabPoint = pose.Eye + _grabHiddenOffset;
            if (Scene is { } scene && scene.TryGetLandHeight(grabPoint.X, grabPoint.Y, out var landHeight) && grabPoint.Z < landHeight)
            {
                // Don't let the grabbed center go underground (lltoolgrab.cpp:648-659).
                grabPoint.Z = landHeight;
            }

            if (grabPoint.Z > MaxObjectZ)
            {
                grabPoint.Z = MaxObjectZ;
            }

            _grabTargetSl = grabPoint;
            ObjectGrabMoved?.Invoke(this, new WorldObjectGrabMove(grabPoint));
        }

        /// <summary>Leaving the viewport drops the hover feedback so the next control shows its own cursor.</summary>
        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            if (_hoverCursor != StandardCursorType.Arrow)
            {
                _hoverCursor = StandardCursorType.Arrow;
                if (_mouselookMode == false && _flycamMode == false)
                {
                    Cursor = new Cursor(StandardCursorType.Arrow);
                }
            }
        }

        /// <summary>Ends the grab state and asks the shell to send ObjectDeGrab (and stop a spin).</summary>
        private void EndObjectGrabInteraction()
        {
            if (_objectGrabActive == false)
            {
                return;
            }

            _objectGrabActive = false;
            _grabSpin = false;
            _grabVertical = false;
            // LLToolGrabBase::stopGrab clears the point-at hint; with our selection already cleared at
            // grab start there is no selected object to fall back to.
            PointAtChanged?.Invoke(this, new WorldPointAtRequest(Guid.Empty, Vector3.Zero, false));
            ObjectGrabEnded?.Invoke(this, EventArgs.Empty);
        }

        private long _lastHoverPickTimestamp;
        private StandardCursorType _hoverCursor = StandardCursorType.Arrow;

        /// <summary>
        /// The viewer's hover cursor feedback (LLToolPie::handleHover): a touchable or click-action object
        /// shows the hand cursor and a physical movable one the grab cursor. Picks are throttled to 20 Hz;
        /// mouselook/flycam keep their hidden cursor.
        /// </summary>
        private void UpdateHoverCursor(Point position)
        {
            if (_mouselookMode || _flycamMode)
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            if (_lastHoverPickTimestamp != 0
                && Stopwatch.GetElapsedTime(_lastHoverPickTimestamp, now).TotalSeconds < 0.05)
            {
                return;
            }

            _lastHoverPickTimestamp = now;
            var kind = StandardCursorType.Arrow;
            if (Scene is { } scene
                && TryPickAt(position, includeTerrain: false, out var objectId, out _, out var isHud, out _)
                && objectId != Guid.Empty
                && isHud == false
                && scene.TryGetObject(objectId, out var pickedObject)
                && pickedObject is not null
                && pickedObject.Shape != WorldPrimitiveShape.Avatar
                && pickedObject.AttachmentPoint == 0
                && IsSelfAvatarOrAttachment(objectId) == false)
            {
                var root = pickedObject;
                while (root.ParentLocalId != 0
                    && scene.TryGetObjectByLocalId(root.ParentLocalId, out var parent)
                    && parent is not null)
                {
                    root = parent;
                }

                var action = ResolveClickAction(
                    pickedObject.ClickAction,
                    root.Id == pickedObject.Id ? ObjectClickAction.Touch : root.ClickAction);
                if (action is ObjectClickAction.Sit or ObjectClickAction.Pay or ObjectClickAction.Buy or ObjectClickAction.Open
                    or ObjectClickAction.Play or ObjectClickAction.OpenMedia
                    || (pickedObject.Flags & ObjectFlags.HandlesTouch) != 0)
                {
                    kind = StandardCursorType.Hand;
                }
                else if ((pickedObject.Flags & ObjectFlags.Physics) != 0 && (pickedObject.Flags & ObjectFlags.CanMove) != 0)
                {
                    kind = StandardCursorType.SizeAll;
                }
            }

            if (_hoverCursor != kind)
            {
                _hoverCursor = kind;
                Cursor = new Cursor(kind);
            }
        }

        /// <summary>Diagnostics/window-focus hook: ends a grab without a pointer release.</summary>
        public void CancelObjectGrab()
        {
            EndObjectGrabInteraction();
        }
    }
}
