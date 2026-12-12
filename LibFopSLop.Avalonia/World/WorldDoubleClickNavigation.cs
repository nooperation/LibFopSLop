using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>What a double click does after the walk_to/teleport_to rules are applied.</summary>
    public enum WorldDoubleClickOutcome
    {
        Walk,
        WalkForwardOfSelf,
        Teleport,
        IgnoreSelf,
        IgnoreObjectInteraction,
    }

    /// <summary>
    /// The branch table from LLToolPie::walkToClickedLocation/teleportToClickedLocation
    /// (lltoolpie.cpp:567-689): walking to yourself targets a point 3 m ahead; teleporting to yourself
    /// is ignored; teleporting to an object that has a touch handler or click action is ignored (the
    /// object owns the double click); everything else navigates to the picked point.
    /// </summary>
    public static class WorldDoubleClickNavigation
    {
        // SELF_CLICK_WALK_DISTANCE (lltoolpie.cpp:616).
        public const float SelfClickWalkDistance = 3f;

        public static WorldDoubleClickOutcome Resolve(bool teleport, bool pickedSelf, bool objectHasClickOrTouch)
        {
            if (pickedSelf)
            {
                return teleport ? WorldDoubleClickOutcome.IgnoreSelf : WorldDoubleClickOutcome.WalkForwardOfSelf;
            }

            if (teleport && objectHasClickOrTouch)
            {
                return WorldDoubleClickOutcome.IgnoreObjectInteraction;
            }

            return teleport ? WorldDoubleClickOutcome.Teleport : WorldDoubleClickOutcome.Walk;
        }

        /// <summary>
        /// SELF_CLICK_WALK_DISTANCE along the camera's at-axis from the avatar (lltoolpie.cpp:614-619).
        /// A degenerate axis leaves the avatar position unchanged.
        /// </summary>
        public static Vector3 WalkForwardOfSelf(Vector3 selfPosition, Vector3 atAxis)
        {
            var lengthSquared = atAxis.LengthSquared();
            if (float.IsFinite(lengthSquared) == false || lengthSquared < 0.000001f)
            {
                return selfPosition;
            }

            return selfPosition + Vector3.Normalize(atAxis) * SelfClickWalkDistance;
        }
    }
}
