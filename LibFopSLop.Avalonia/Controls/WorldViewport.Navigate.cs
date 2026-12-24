using System.Numerics;
using Avalonia;
using Avalonia.Input;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Double-click navigation: the official viewer binds CLICK_DOUBLELEFT to <c>walk_to</c>
    /// (client autopilot to the clicked point) or <c>teleport_to</c> (local teleport) from the Move
    /// preferences tab (llfloaterpreference.cpp:2024-2041). The default is no action, so a double click
    /// behaves like two normal clicks until the feature is enabled.
    /// </summary>
    public sealed partial class WorldViewport
    {
        /// <summary>Double-click action: 0 no action, 1 walk to the clicked point, 2 teleport to it.</summary>
        public static readonly StyledProperty<int> DoubleClickActionProperty =
            AvaloniaProperty.Register<WorldViewport, int>(nameof(DoubleClickAction));

        public int DoubleClickAction
        {
            get => GetValue(DoubleClickActionProperty);
            set => SetValue(DoubleClickActionProperty, value);
        }

        /// <summary>A double click asked to navigate to a world point; the position is region-local SL space.</summary>
        public sealed record WorldNavigateRequest(Vector3 Position, bool Teleport);

        public event EventHandler<WorldNavigateRequest>? WorldNavigateRequested;

        /// <summary>
        /// Handles the second click of a double click when walk/teleport is configured. Returns true when
        /// the click is consumed. Like the official double_click_sp branch, once the binding exists the
        /// second click never falls through to grab/touch/click actions, even when the target declines
        /// the navigation (HUD, self teleport, a script-grabbed button, a touchable object). It also picks
        /// from the crosshair in mouselook, where there is no hover pick (lltoolpie.cpp:579-595).
        /// </summary>
        private bool TryHandleDoubleClickNavigation(Point position, KeyModifiers modifiers)
        {
            var mode = DoubleClickAction;
            if (mode is not (1 or 2) || (modifiers & (KeyModifiers.Alt | KeyModifiers.Control)) != 0)
            {
                return false;
            }

            if (ScriptLeftButtonGrabbed?.Invoke(_mouselookMode) == true)
            {
                // A script-grabbed button turns left clicks into controls; it keeps the double click too.
                return false;
            }

            var pickPosition = _mouselookMode
                ? new Point(Bounds.Width / 2, Bounds.Height / 2)
                : position;
            if (TryPickAt(pickPosition, includeTerrain: true, out var objectId, out var hit, out var isHud) == false
                || isHud)
            {
                // HUD prims are screen-space UI, not world navigation; the official walk_to restores the
                // saved pick and returns false for them (lltoolpie.cpp:597-604).
                return false;
            }

            var teleport = mode == 2;
            var pickedSelf = objectId != Guid.Empty && IsSelfAvatarOrAttachment(objectId);
            var hasInteraction = teleport
                && pickedSelf == false
                && objectId != Guid.Empty
                && ObjectHasClickOrTouchHandler(objectId);
            var target = SecondLifeCoordinates.ToSecondLifePosition(hit);
            switch (WorldDoubleClickNavigation.Resolve(teleport, pickedSelf, hasInteraction))
            {
                case WorldDoubleClickOutcome.IgnoreSelf:
                    // "Don't teleport to self, teleporting to other avatars is fine" (lltoolpie.cpp:666-670).
                    LastClickAction = "TeleportToIgnored";
                    DiagnosticsHub.Record("pointer", "Double-click teleport ignored: target is self.", new { objectId });
                    return true;
                case WorldDoubleClickOutcome.IgnoreObjectInteraction:
                    // teleport_to only fires on land or plain objects: an object with a touch handler
                    // or click action owns the double click (lltoolpie.cpp:672-688).
                    LastClickAction = "TeleportToIgnored";
                    DiagnosticsHub.Record("pointer", "Double-click teleport ignored: the object has an interaction.", new { objectId });
                    return true;
                case WorldDoubleClickOutcome.WalkForwardOfSelf:
                    // A walk click on our own body targets a point 3 m along the camera's at-axis
                    // (lltoolpie.cpp:614-619) instead of our feet.
                    if (Camera?.CapturePose() is { } pose)
                    {
                        target = WorldDoubleClickNavigation.WalkForwardOfSelf(target, pose.Focus - pose.Eye);
                    }

                    break;
            }

            LastClickAction = teleport ? "TeleportTo" : "WalkTo";
            if (teleport == false)
            {
                // walkToClickedLocation shows the destination blob for the first 3 s (lltoolpie.cpp:626-631);
                // teleport_to only shows the 0.25 s context-menu spiral, which this viewer does not render.
                ShowNavigateMarker(target);
            }
            DiagnosticsHub.Record("pointer", teleport
                ? "Double-click teleport requested."
                : "Double-click walk requested.", new
            {
                objectId = objectId == Guid.Empty ? (Guid?)null : objectId,
                target = new[] { target.X, target.Y, target.Z },
                mouselook = _mouselookMode,
            });
            WorldNavigateRequested?.Invoke(this, new WorldNavigateRequest(target, teleport));
            return true;
        }

        /// <summary>
        /// final_click_action has a touch handler or click action on the part or its root, so the official
        /// teleport_to leaves the double click to the object (lltoolpie.cpp:672-688).
        /// </summary>
        private bool ObjectHasClickOrTouchHandler(Guid objectId)
        {
            if (Scene is not { } scene || scene.TryGetObject(objectId, out var picked) == false || picked is null)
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

            var action = ApplyBuyBlock(
                ResolveClickAction(
                    picked.ClickAction,
                    root.Id == picked.Id ? ObjectClickAction.Touch : root.ClickAction),
                BuyClickActionsBlocked);
            if (action is ObjectClickAction.Disabled or ObjectClickAction.Ignore)
            {
                return true;
            }

            var handlesTouch = (picked.Flags & ObjectFlags.HandlesTouch) != 0
                || (root.Flags & ObjectFlags.HandlesTouch) != 0;
            return action != ObjectClickAction.Touch || handlesTouch;
        }
    }
}
