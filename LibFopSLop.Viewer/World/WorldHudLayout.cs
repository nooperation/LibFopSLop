using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Screen-space placement for the eight HUD attachment points. Values come from the official
    /// <c>avatar_lad.xml</c>: HUD space is x toward the screen (depth), y horizontal with +left, and z vertical with +up.
    /// All HUD points hang from the virtual <c>mScreen</c> joint; the individual point offsets place a HUD at center,
    /// edge or corner of the viewport.
    /// </summary>
    public static class WorldHudLayout
    {
        public const byte Center2 = 31;
        public const byte TopRight = 32;
        public const byte Top = 33;
        public const byte TopLeft = 34;
        public const byte Center = 35;
        public const byte BottomLeft = 36;
        public const byte Bottom = 37;
        public const byte BottomRight = 38;

        public static bool IsHudPoint(byte attachmentPoint)
        {
            return attachmentPoint is >= Center2 and <= BottomRight;
        }

        /// <summary>The HUD-space offset of an attachment point (x depth, y horizontal +left, z vertical +up).</summary>
        public static Vector3 GetPointPosition(byte attachmentPoint)
        {
            return attachmentPoint switch
            {
                TopRight => new Vector3(0, -0.5f, 0.5f),
                Top => new Vector3(0, 0, 0.5f),
                TopLeft => new Vector3(0, 0.5f, 0.5f),
                BottomLeft => new Vector3(0, 0.5f, -0.5f),
                Bottom => new Vector3(0, 0, -0.5f),
                BottomRight => new Vector3(0, -0.5f, -0.5f),
                _ => Vector3.Zero,
            };
        }

        /// <summary>
        /// Maps a HUD attachment-point anchor into the renderer's orthographic HUD space. The horizontal
        /// anchor axis is scaled by the viewport aspect so ±0.5 reaches the left and right edges, while ±0.5
        /// vertically reaches top and bottom. HUD element geometry and local offsets must NOT use this
        /// mapping: they stay in uniform HUD units (one unit = viewport height) or wide windows stretch them.
        /// </summary>
        public static Vector3 ToRenderHudSpace(Vector3 hudSpace, float aspect)
        {
            return new Vector3(-hudSpace.Y * aspect, hudSpace.Z, hudSpace.X);
        }

        /// <summary>
        /// Maps a HUD offset (x into the screen, y left, z up) into the build manipulator's HUD space, an
        /// SL-convention frame whose render position is (right, up, toward the viewer) in viewport heights:
        /// HUD x -> +Y, HUD y -> -X, HUD z -> +Z, a quarter turn about Z.
        /// </summary>
        public static Quaternion ManipulatorRotation { get; } = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f);

        /// <summary>
        /// The attachment frame of a HUD point in manipulator HUD space. Like the HUD pass, only the point anchor
        /// spreads to the viewport edges with the aspect; the root's own offset stays in uniform HUD units. Depth
        /// is HUD x itself, with no near-plane shift.
        /// </summary>
        public static WorldRigidPose ManipulatorFrame(byte attachmentPoint, float aspect)
        {
            var point = GetPointPosition(attachmentPoint);
            return new WorldRigidPose(new Vector3(-aspect * point.Y, point.X, point.Z), ManipulatorRotation);
        }

        /// <summary>
        /// True when a HUD batch's bounding sphere overlaps the orthographic viewport. The HUD pass
        /// maps x to ±aspect/2 and y to ±0.5; batches entirely outside that range can be skipped
        /// without affecting anything on screen (large worn HUD linksets contain many such prims).
        /// A non-positive aspect means the viewport size is not known yet, so nothing is culled.
        /// </summary>
        public static bool IsBatchVisible(Vector3 center, float radius, float aspect)
        {
            if (float.IsFinite(aspect) == false || aspect <= 0 || float.IsFinite(radius) == false)
            {
                return true;
            }

            var halfWidth = aspect * 0.5f;
            return center.X + radius >= -halfWidth
                && center.X - radius <= halfWidth
                && center.Y + radius >= -0.5f
                && center.Y - radius <= 0.5f;
        }

        /// <summary>HUD attachment point names in the order used by inventory menus.</summary>
        public static IReadOnlyList<(byte Point, string Name)> Points { get; } =
        [
            (Center2, "HUD Center 2"),
            (TopRight, "HUD Top Right"),
            (Top, "HUD Top"),
            (TopLeft, "HUD Top Left"),
            (Center, "HUD Center"),
            (BottomLeft, "HUD Bottom Left"),
            (Bottom, "HUD Bottom"),
            (BottomRight, "HUD Bottom Right"),
        ];
    }
}
