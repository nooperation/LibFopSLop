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
        /// Maps HUD space into the renderer's orthographic HUD space. The horizontal axis is scaled by the
        /// viewport aspect so ±0.5 reaches the left and right edges, while ±0.5 vertically reaches top and bottom.
        /// Depth stays in x so nearer HUDs win the depth test.
        /// </summary>
        public static Vector3 ToRenderHudSpace(Vector3 hudSpace, float aspect)
        {
            return new Vector3(-hudSpace.Y * aspect, hudSpace.Z, hudSpace.X);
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
