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
        private GrabCursorKind _grabCursorKind = GrabCursorKind.ActiveCenter;
        private bool _grabLockedCursorShown;
        private float _grabLockedAccumulatedX;
        private float _grabLockedAccumulatedY;
        private bool _grabVertical;
        private bool _grabSpin;
        private Vector3 _grabHiddenOffset;
        private Point _grabLastPointer;
        private long _grabLastAutoRotateTimestamp;
        private float _grabAutoRotateRadians;
        private long _grabSuppressedUpdateCount;
        private float _grabPointScreenX;
        private float _grabPointScreenY;
        private bool _grabPointScreenProjected;
        private bool _grabProjectionAvailable;
        private bool _grabProjectionCamera;
        private float _grabProjectionWidth;
        private float _grabProjectionHeight;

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

        /// <summary>
        /// LLToolGrabBase's screen-edge auto-rotation: while a grab is active at the viewport edge,
        /// the agent yaws (following avatar) or the camera orbits at 30°/s.
        /// </summary>
        public sealed record WorldGrabEdgeTurnRequest(float DeltaYaw);

        public event EventHandler<WorldGrabEdgeTurnRequest>? GrabEdgeTurnRequested;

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

        /// <summary>What the last plain click resolved to (Touch, a typed action falling through to touch, or Disabled).</summary>
        public string? LastClickAction { get; private set; }

        /// <summary>
        /// LLToolPie's final_click_action (lltoolpie.cpp:477-497): a typed action on the clicked part wins;
        /// otherwise the linkset root's action applies, and a disabled root disables the linkset unless the
        /// part defines its own action. Touch means "no action"; the click falls through to touch.
        /// </summary>
        /// <summary>
        /// RLV <c>@buy</c>: Buy and Pay click actions are dropped and the object behaves as if it had none, so the hover
        /// cursor is the touch hand or the arrow (lltoolpie.cpp fnRlvCheck sets CLICK_ACTION_NONE).
        /// </summary>
        public static readonly StyledProperty<bool> BuyClickActionsBlockedProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(BuyClickActionsBlocked));

        public bool BuyClickActionsBlocked
        {
            get => GetValue(BuyClickActionsBlockedProperty);
            set => SetValue(BuyClickActionsBlockedProperty, value);
        }

        /// <summary>The click action after RLV: Buy and Pay become no action while <c>@buy</c> holds.</summary>
        internal static ObjectClickAction ApplyBuyBlock(ObjectClickAction action, bool buyBlocked) =>
            buyBlocked && action is ObjectClickAction.Buy or ObjectClickAction.Pay ? ObjectClickAction.Touch : action;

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
        /// (LLToolPie::handleLeftClickPick, lltoolpie.cpp:280-340). User-requested divergence: a plain
        /// left click is touch-only — Disabled consumes the click, everything else falls through to the
        /// grab/touch path. Typed Sit/Pay/Buy/Open/Zoom actions are offered from the right-click menu.
        /// </summary>
        /// <summary>The media click (handleMediaClick runs before click actions); mouselook presses never reach it.</summary>
        private bool TryPerformMediaClick(Point position)
        {
            if (_mouselookMode || MediaFaceClicked is not { } handler)
            {
                return false;
            }

            // The pick is memoized per pointer position, so the click-action and grab picks that follow reuse it.
            if (TryPickForLeftClick(position, out var objectId, out _, out _, out var surface) == false
                || objectId == Guid.Empty
                || surface is not { FaceIndex: >= 0 } face)
            {
                handler(Guid.Empty, -1);
                return false;
            }

            return handler(objectId, face.FaceIndex);
        }

        private bool TryPerformClickAction(Point position)
        {
            LastClickAction = null;
            if (_mouselookMode || Scene is not { } scene)
            {
                // Click actions belong to the pie tool; mouselook clicks go to the grab/touch path.
                return false;
            }

            if (TryPickForLeftClick(position, out var objectId, out _, out var isHud, out _) == false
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
            LastClickAction = action == ObjectClickAction.Touch ? "Touch" : $"{action}->Touch";
            if (action == ObjectClickAction.Disabled)
            {
                // useClickAction's CLICK_ACTION_DISABLED branch consumes the click without touching.
                return true;
            }

            // Touch (0) falls through to the grab/touch path, which is the object's touch on release.
            return false;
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

            if (TryPickForLeftClick(position, out var objectId, out var hit, out var isHud, out var surface) == false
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
            _grabCursorKind = ResolveGrabCursorKind(flags, _mouselookMode);
            _grabLockedCursorShown = false;
            _grabLockedAccumulatedX = 0;
            _grabLockedAccumulatedY = 0;
            _grabLastPointer = position;
            _grabLastAutoRotateTimestamp = Stopwatch.GetTimestamp();
            _grabAutoRotateRadians = 0;
            Interlocked.Exchange(ref _grabSuppressedUpdateCount, 0);
            _grabPointScreenProjected = false;
            _grabPointScreenX = 0;
            _grabPointScreenY = 0;
            _grabHiddenOffset = root.Position - camera.CapturePose().Eye;
            _grabTargetSl = root.Position;
            _objectGrabActive = true;
            if (_grabCursorKind == GrabCursorKind.ActiveCenter && _mouselookMode == false)
            {
                // GRAB_ACTIVE_CENTER: hide the cursor and recenter it so the drag reads raw deltas
                // (lltoolgrab.cpp:257-260,277-286,726). Injected pointer moves bypass the raw path and
                // keep using _grabLastPointer, so it stays at the press point for diagnostics.
                TryLockDragCursor();
            }
            else if (_grabCursorKind == GrabCursorKind.NonPhysical
                && _mouselookMode == false
                && _flycamMode == false)
            {
                // handleHoverNonPhysical sets the hand cursor; movement is sent as a touch grab.
                // Mouselook keeps its hidden cursor.
                Cursor = new Cursor(StandardCursorType.Hand);
            }

            SetSelectedObject(null);
            // LLToolGrabBase::handleObjectHit points the avatar at the picked surface for the drag; the
            // selection clear above already published the CLEAR row.
            PointAtChanged?.Invoke(this, new WorldPointAtRequest(picked.Id, PointAtLocalOffset(picked, hit), Grab: true));
            ObjectGrabStarted?.Invoke(this, new WorldObjectGrabStart(objectId, picked.SimulatorLocalId, root.Id, grabOffset, surface, vertical, spin));
            DiagnosticsHub.Record("pointer", "Object grab started.", new
            {
                objectId,
                rootId = root.Id,
                physics = (flags & ObjectFlags.Physics) != 0,
                handlesTouch = (flags & ObjectFlags.HandlesTouch) != 0,
                canMove = (flags & ObjectFlags.CanMove) != 0,
                cursorKind = _grabCursorKind.ToString(),
                cursorLocked = _dragCursorLocked,
                vertical,
                spin,
                overridden = overrideGrab,
            });
            return true;
        }

        /// <summary>
        /// Third-person grab pointer update. An active centered grab reads raw cursor deltas from the
        /// hidden, recentered cursor (lltoolgrab.cpp:546-547,726); touch/locked grabs use the logical
        /// pointer. A locked grab never sends ObjectGrabUpdate and only shows the locked cursor once the
        /// pointer moves past the 2 px slop, like handleHoverFailed (lltoolgrab.cpp:931-966).
        /// </summary>
        private void UpdateObjectGrab(Point position)
        {
            float dx;
            float dy;
            if (_dragCursorLocked && TryReadLockedDragDelta(out var lockedDeltaX, out var lockedDeltaY))
            {
                dx = lockedDeltaX;
                dy = lockedDeltaY;
            }
            else
            {
                dx = (float)(position.X - _grabLastPointer.X);
                dy = (float)(position.Y - _grabLastPointer.Y);
                _grabLastPointer = position;
            }

            if (_grabCursorKind == GrabCursorKind.Locked)
            {
                UpdateLockedGrabCursor(dx, dy);
                return;
            }

            if (dx != 0 || dy != 0)
            {
                ApplyObjectGrabDelta(dx, dy);
            }
        }

        /// <summary>
        /// GRAB_LOCKED feedback: no updates are transmitted; after the accumulated motion passes the
        /// grab slop the cursor turns into the locked-grab indicator (UI_CURSOR_GRABLOCKED, shown here
        /// with the closest standard cursor).
        /// </summary>
        private void UpdateLockedGrabCursor(float deltaX, float deltaY)
        {
            _grabLockedAccumulatedX += deltaX;
            _grabLockedAccumulatedY += deltaY;
            if (_grabLockedCursorShown
                || _grabLockedAccumulatedX * _grabLockedAccumulatedX + _grabLockedAccumulatedY * _grabLockedAccumulatedY <= 4f)
            {
                return;
            }

            _grabLockedCursorShown = true;
            if (_mouselookMode == false && _flycamMode == false && _dragCursorLocked == false)
            {
                Cursor = new Cursor(StandardCursorType.No);
            }

            DiagnosticsHub.Record("pointer", "Grab locked: no move permission.", new
            {
                kind = _grabCursorKind.ToString(),
                dx = _grabLockedAccumulatedX,
                dy = _grabLockedAccumulatedY,
            });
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

            // LLToolGrabBase::handleHoverActive: project the grab point and auto-rotate when it is
            // inside the left/right width/20 margin; only send ObjectGrabUpdate while the projected
            // point is inside the official vertical band (24 px top, 6 px bottom).
            var now = Stopwatch.GetTimestamp();
            var elapsed = _grabLastAutoRotateTimestamp == 0
                ? 0f
                : (float)Math.Min(0.1, Stopwatch.GetElapsedTime(_grabLastAutoRotateTimestamp, now).TotalSeconds);
            _grabLastAutoRotateTimestamp = now;
            var width = (float)Bounds.Width;
            var height = (float)Bounds.Height;
            var updateAllowed = true;
            _grabPointScreenProjected = false;
            // The last rendered matrix is written by the render path; rebuild it from the live
            // camera when that field has not become visible yet (first input after attaching, or a
            // render-thread publication delay).
            var viewProjection = _renderedViewProjection;
            if (viewProjection is null && Camera is { } projectionCamera && width > 0 && height > 0)
            {
                viewProjection = CreateViewProjection(
                    projectionCamera.CapturePose(),
                    width / height,
                    Math.Max(_lastDrawDistance, 64f) + 64f);
            }

            _grabProjectionCamera = Camera is not null;
            _grabProjectionWidth = width;
            _grabProjectionHeight = height;
            _grabProjectionAvailable = viewProjection is not null;
            if (viewProjection is { } projection
                && width > 0
                && height > 0
                && WorldManipulatorMath.TryProjectToScreen(
                    SecondLifeCoordinates.ToRenderPosition(grabPoint),
                    projection,
                    width,
                    height,
                    out var grabScreen,
                    out _))
            {
                _grabPointScreenProjected = true;
                _grabPointScreenX = grabScreen.X;
                _grabPointScreenY = grabScreen.Y;
                var yawDelta = WorldManipulatorMath.GrabEdgeYawDelta(grabScreen.X, width, elapsed);
                if (yawDelta != 0)
                {
                    _grabAutoRotateRadians += MathF.Abs(yawDelta);
                    if (Camera is { IsFollowingAvatar: true })
                    {
                        GrabEdgeTurnRequested?.Invoke(this, new WorldGrabEdgeTurnRequest(yawDelta));
                    }
                    else
                    {
                        Camera?.Orbit(yawDelta, 0);
                    }
                }

                updateAllowed = WorldManipulatorMath.GrabUpdateAllowed(grabScreen.Y, height);
            }

            if (updateAllowed)
            {
                ObjectGrabMoved?.Invoke(this, new WorldObjectGrabMove(grabPoint));
            }
            else
            {
                Interlocked.Increment(ref _grabSuppressedUpdateCount);
            }
        }

        /// <summary>Leaving the viewport drops the hover feedback so the next control shows its own cursor.</summary>
        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            _lookAtPointerInside = false;
            _grabFailureCursorShown = false;
            if (_hoverCursor != StandardCursorType.Arrow)
            {
                _hoverCursor = StandardCursorType.Arrow;
                if (_mouselookMode == false && _flycamMode == false && _dragCursorLocked == false)
                {
                    Cursor = new Cursor(StandardCursorType.Arrow);
                }
            }

            ClearHoverTarget();
        }

        /// <summary>Ends the grab state and asks the shell to send ObjectDeGrab (and stop a spin).</summary>
        private void EndObjectGrabInteraction()
        {
            if (_objectGrabActive == false)
            {
                return;
            }

            _objectGrabActive = false;
            _mouselookAltGrabSession = false;
            _grabSpin = false;
            _grabVertical = false;
            _grabLockedCursorShown = false;
            _grabLockedAccumulatedX = 0;
            _grabLockedAccumulatedY = 0;
            if (_dragCursorLocked)
            {
                UnlockDragCursor();
            }
            else
            {
                // Restore hover feedback after the non-physical hand or the locked cursor.
                UpdateLookCursor();
            }

            // LLToolGrabBase::stopGrab clears the point-at hint; with our selection already cleared at
            // grab start there is no selected object to fall back to.
            PointAtChanged?.Invoke(this, new WorldPointAtRequest(Guid.Empty, Vector3.Zero, false));
            ObjectGrabEnded?.Invoke(this, EventArgs.Empty);
        }

        private long _lastHoverPickTimestamp;
        private long _hoverPickCount;
        private long _hoverPickTotalTicks;
        private long _hoverPickMaxTicks;

        /// <summary>Diagnostics: hover pick count and UI-thread cost (pick plus cursor resolution).</summary>
        internal object HoverPickDiagnostics => new
        {
            count = _hoverPickCount,
            averageMs = _hoverPickCount == 0 ? 0 : Math.Round(_hoverPickTotalTicks * 1000.0 / Stopwatch.Frequency / _hoverPickCount, 2),
            maxMs = Math.Round(_hoverPickMaxTicks * 1000.0 / Stopwatch.Frequency, 2),
            totalMs = Math.Round(_hoverPickTotalTicks * 1000.0 / Stopwatch.Frequency, 1),
            // Avatar-volume picks answered by the render thread's lock-free snapshot vs the locked fallback.
            avatarSnapshotHits = Interlocked.Read(ref _avatarPickSnapshotHits),
            avatarSnapshotFallbacks = Interlocked.Read(ref _avatarPickSnapshotFallbacks),
        };
        private StandardCursorType _hoverCursor = StandardCursorType.Arrow;
        // Ctrl selects the grab tool even when nothing is under the cursor; LLToolGrab then shows
        // UI_CURSOR_NO until release (handleHoverFailed GRAB_NOOBJECT, lltoolgrab.cpp:933-936).
        private bool _grabFailureCursorShown;
        private Guid _lastHoverObjectId;
        private bool _lastHoverIsLand;
        private bool _lastHoverActive;

        /// <summary>Hovered target for the object/land tooltip; ObjectId is Empty on land.</summary>
        public sealed record WorldHoverChangedRequest(
            Guid ObjectId,
            bool IsLand,
            Vector3 Position,
            bool IsHovering,
            global::Avalonia.Point Pointer);

        /// <summary>Raised on a throttled hover change and when the pointer leaves or hides.</summary>
        public event EventHandler<WorldHoverChangedRequest>? HoverChanged;

        /// <summary>Clears the hover target and tells the shell to hide the tooltip.</summary>
        private void ClearHoverTarget()
        {
            if (_lastHoverActive == false)
            {
                return;
            }

            _lastHoverActive = false;
            _lastHoverObjectId = Guid.Empty;
            _lastHoverIsLand = false;
            HoverChanged?.Invoke(this, new WorldHoverChangedRequest(
                Guid.Empty,
                false,
                default,
                false,
                default));
        }

        private void PublishHoverTarget(Guid objectId, bool isLand, Vector3 position, global::Avalonia.Point pointer)
        {
            var active = objectId != Guid.Empty || isLand;
            if (active == false)
            {
                ClearHoverTarget();
                return;
            }

            if (_lastHoverActive == true
                && _lastHoverObjectId == objectId
                && _lastHoverIsLand == isLand)
            {
                return;
            }

            _lastHoverActive = true;
            _lastHoverObjectId = objectId;
            _lastHoverIsLand = isLand;
            if (DiagnosticsHub.IsEnabled)
            {
                DiagnosticsHub.Record("hover", "Hover target changed.", new
                {
                    objectId,
                    isLand,
                    position = new[] { position.X, position.Y, position.Z },
                });
            }
            HoverChanged?.Invoke(this, new WorldHoverChangedRequest(objectId, isLand, position, true, pointer));
        }

        /// <summary>Which LLToolGrab hover mode the picked object starts.</summary>
        internal enum GrabCursorKind
        {
            /// <summary>GRAB_ACTIVE_CENTER: the object can be moved; hide and recenter the cursor.</summary>
            ActiveCenter,

            /// <summary>GRAB_NONPHYSICAL: a non-physical touchable; show the hand and send touch grabs.</summary>
            NonPhysical,

            /// <summary>GRAB_LOCKED: no move permission (or a character); show the locked cursor on motion.</summary>
            Locked,
        }

        /// <summary>
        /// LLToolGrabBase::handleObjectHit's mode selection (lltoolgrab.cpp:237-286): the physical
        /// branch wins over touch, in mouselook a non-physical non-touchable object is locked, and a
        /// non-physical object with move rights enters the centered grab in third person.
        /// </summary>
        internal static GrabCursorKind ResolveGrabCursorKind(ObjectFlags flags, bool mouselook)
        {
            var physical = (flags & ObjectFlags.Physics) != 0;
            var touchable = (flags & ObjectFlags.HandlesTouch) != 0;
            var movable = (flags & ObjectFlags.CanMove) != 0 && (flags & ObjectFlags.Character) == 0;
            if (physical)
            {
                return movable ? GrabCursorKind.ActiveCenter : GrabCursorKind.Locked;
            }

            if (touchable)
            {
                return GrabCursorKind.NonPhysical;
            }

            return movable && mouselook == false
                ? GrabCursorKind.ActiveCenter
                : GrabCursorKind.Locked;
        }

        /// <summary>The active grab's LLToolGrab mode, for diagnostics (null when no grab runs).</summary>
        public string? GrabCursorKindName => _objectGrabActive ? _grabCursorKind.ToString() : null;

        /// <summary>True while a failed grab press keeps the NO cursor until release.</summary>
        public bool GrabFailureCursorShown => _grabFailureCursorShown;

        /// <summary>
        /// LLToolPie::handleHover's cursor priority: the typed click action first, then physics on the
        /// object or its root (CanMove is deliberately not required), then touch on either. Disabled
        /// actions suppress the touch hand; HUDs are screen-space buttons and show the hand unless
        /// disabled. The full-body avatar path is filtered before this.
        /// </summary>
        internal static StandardCursorType ResolveHoverCursor(
            ObjectClickAction action,
            ObjectFlags flags,
            ObjectFlags rootFlags,
            bool isHud)
        {
            var kind = action switch
            {
                ObjectClickAction.Disabled => StandardCursorType.Arrow,
                ObjectClickAction.Sit or ObjectClickAction.Buy or ObjectClickAction.Open
                    or ObjectClickAction.Zoom or ObjectClickAction.Play or ObjectClickAction.OpenMedia => StandardCursorType.Hand,
                ObjectClickAction.Pay when ((flags | rootFlags) & ObjectFlags.TakesMoney) != 0 => StandardCursorType.Hand,
                _ when (flags & ObjectFlags.Physics) != 0 || (rootFlags & ObjectFlags.Physics) != 0 => StandardCursorType.SizeAll,
                _ when (flags & ObjectFlags.HandlesTouch) != 0 || (rootFlags & ObjectFlags.HandlesTouch) != 0 => StandardCursorType.Hand,
                _ => StandardCursorType.Arrow,
            };
            if (isHud && kind == StandardCursorType.Arrow && action != ObjectClickAction.Disabled)
            {
                kind = StandardCursorType.Hand;
            }

            return kind;
        }

        /// <summary>
        /// The viewer's hover cursor feedback (LLToolPie::handleHover): a touchable or click-action object
        /// shows the hand cursor and a physical movable one the grab cursor. Picks are throttled to 20 Hz;
        /// mouselook/flycam keep their hidden cursor. The same pick feeds the object/land tooltip
        /// (LLToolPie::handleToolTip), which the shell renders.
        /// </summary>
        private void UpdateHoverCursor(Point position)
        {
            if (_mouselookMode || _flycamMode)
            {
                ClearHoverTarget();
                return;
            }

            var now = Stopwatch.GetTimestamp();
            if (_lastHoverPickTimestamp != 0
                && Stopwatch.GetElapsedTime(_lastHoverPickTimestamp, now).TotalSeconds < 0.05)
            {
                return;
            }

            _lastHoverPickTimestamp = now;
            var hoverStart = now;
            var kind = StandardCursorType.Arrow;
            var hoverObjectId = Guid.Empty;
            var hoverIsLand = false;
            var hoverPosition = Vector3.Zero;
            var hovered = false;
            // One world ray with the land included: a pure terrain hit comes back with an empty id, so the
            // former second (terrain) ray over open ground is gone, and land occludes buried objects like
            // the official land-inclusive hover pick. HUDs are tested first, as TryPickAt does.
            var objectId = Guid.Empty;
            var hit = Vector3.Zero;
            var isHud = false;
            var worldPicked = false;
            if (Scene is not null)
            {
                worldPicked = TryPickHoverAt(position, out objectId, out hit, out isHud);
            }

            if (Scene is { } scene
                && worldPicked
                && objectId != Guid.Empty)
            {
                hoverObjectId = objectId;
                hoverPosition = hit;
                hovered = true;
                if (scene.TryGetObject(objectId, out var pickedObject)
                    && pickedObject is not null
                    && pickedObject.Shape != WorldPrimitiveShape.Avatar
                    && (isHud || (pickedObject.AttachmentPoint == 0 && IsSelfAvatarOrAttachment(objectId) == false)))
                {
                    var root = pickedObject;
                    while (root.ParentLocalId != 0
                        && scene.TryGetObjectByLocalId(root.ParentLocalId, out var parent)
                        && parent is not null)
                    {
                        root = parent;
                    }

                    // LLToolPie::handleHover's cursor order: the typed click action first, then
                    // physics on the object or its root (no CanMove gate), then touch on either and
                    // not an avatar. HUDs are screen-space buttons and take the hand cursor.
                    var action = ApplyBuyBlock(
                        ResolveClickAction(
                            pickedObject.ClickAction,
                            root.Id == pickedObject.Id ? ObjectClickAction.Touch : root.ClickAction),
                        BuyClickActionsBlocked);
                    kind = ResolveHoverCursor(action, pickedObject.Flags, root.Flags, isHud);
                    if (kind == StandardCursorType.Hand && ClickPermit is { } permit
                        && permit(objectId, action == ObjectClickAction.Sit) == false)
                    {
                        // A click RLV refuses shows no hand (LLToolPie::handleHover)
                        kind = StandardCursorType.Arrow;
                    }
                }
            }
            else if (worldPicked && isHud == false && IsLandPickPosition(hit))
            {
                hoverIsLand = true;
                hoverPosition = hit;
                hovered = true;
            }

            var hoverTicks = Stopwatch.GetTimestamp() - hoverStart;
            _hoverPickCount++;
            _hoverPickTotalTicks += hoverTicks;
            _hoverPickMaxTicks = Math.Max(_hoverPickMaxTicks, hoverTicks);
            PublishHoverTarget(hovered ? hoverObjectId : Guid.Empty, hovered && hoverIsLand, hoverPosition, position);
            if (_hoverCursor != kind)
            {
                _hoverCursor = kind;
                Cursor = new Cursor(kind);
            }
        }

        private bool TryPickHoverAt(Point position, out Guid objectId, out Vector3 hit, out bool isHud)
        {
            var viewportSize = new Vector2((float)Bounds.Width, (float)Bounds.Height);
            if (viewportSize.X > 0
                && viewportSize.Y > 0
                && TryPickHud(position, viewportSize, out var hudPick) == true)
            {
                objectId = hudPick.ObjectId;
                hit = Vector3.Zero;
                isHud = true;
                return true;
            }

            return TryPickAt(position, includeTerrain: true, out objectId, out hit, out isHud);
        }

        /// <summary>
        /// A terrain pick has no object id; TryPickAt also reports pure-sky misses as false, so a hit
        /// with an empty id is the ground (or water) surface. Bounds-check against the scene's water
        /// and terrain height range to avoid treating a zero-id hit from a HUD as land.
        /// </summary>
        private static bool IsLandPickPosition(Vector3 position)
        {
            return float.IsFinite(position.X) && float.IsFinite(position.Y) && float.IsFinite(position.Z);
        }

        /// <summary>Diagnostics/window-focus hook: ends a grab without a pointer release.</summary>
        public void CancelObjectGrab()
        {
            EndObjectGrabInteraction();
        }
    }
}
