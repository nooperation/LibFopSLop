using System.Globalization;
using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>One avatar's render-cost figures for the Develop "avatar draw info" text (DV1).</summary>
    public readonly record struct WorldAvatarDrawInfo(uint Complexity, int VisibleTriangles, float SurfaceArea);

    /// <summary>One published scan: the figures plus the limits their colours are measured against.</summary>
    public sealed record WorldAvatarDrawInfoSet(
        IReadOnlyDictionary<Guid, WorldAvatarDrawInfo> Avatars,
        uint MaxComplexity,
        float MaxAttachmentArea);

    /// <summary>
    /// The text LLVOAvatar::idleUpdateDebugInfo puts over each avatar while RENDER_DEBUG_AVATAR_DRAW_INFO is on
    /// (llvoavatar.cpp:11319-11397): complexity and attachment surface area coloured against their limits, the
    /// visibility rank (grey for an impostor) and the visible triangle count. The official EstMaxTris line is
    /// left out: our scene has loaded geometry, not each mesh's per-LOD triangle estimates, so it would only
    /// repeat VisTris. Bold-over-limit is not drawn (the hover-text bitmap has one weight).
    /// </summary>
    public static class WorldAvatarDrawInfoText
    {
        /// <summary>LLHUDText::setFadeDistance(20, 5) for the debug text (llvoavatar.cpp:11333).</summary>
        public const float FadeDistance = 20f;

        public const float FadeRange = 5f;

        private static readonly Vector4 Grey = new(0.5f, 0.5f, 0.5f, 1f);

        public static float Alpha(float distance)
        {
            return distance <= FadeDistance ? 1f : Math.Clamp(1f - ((distance - FadeDistance) / FadeRange), 0f, 1f);
        }

        /// <summary>
        /// Green fading to red as <paramref name="value"/> passes <paramref name="limit"/>; grey when the limit is
        /// zero ("don't care"). The area colour also needs a non-zero complexity limit.
        /// </summary>
        public static Vector4 LimitColor(float value, float limit)
        {
            if (limit <= 0f)
            {
                return Grey;
            }

            var green = 1f - Math.Clamp((value - limit) / limit, 0f, 1f);
            var red = MathF.Min(value / limit, 1f);
            return new Vector4(red, green, 0f, 1f);
        }

        /// <summary>LLStringOps::getReadableNumber (llstring.cpp:1146-1164).</summary>
        public static string ReadableNumber(double value)
        {
            var magnitude = Math.Abs(value);
            return magnitude >= 1e9
                ? (value / 1e9).ToString("0.00", CultureInfo.InvariantCulture) + "B"
                : magnitude >= 1e6
                    ? (value / 1e6).ToString("0.00", CultureInfo.InvariantCulture) + "M"
                    : magnitude >= 1e3
                        ? (value / 1e3).ToString("0.00", CultureInfo.InvariantCulture) + "K"
                        : value.ToString("0.00", CultureInfo.InvariantCulture);
        }

        /// <summary>The lines top to bottom with their colours. <paramref name="rank"/> is -1 when unranked.</summary>
        public static void Lines(
            WorldAvatarDrawInfo info,
            int rank,
            bool impostor,
            uint maxComplexity,
            float maxAttachmentArea,
            List<(string Text, Vector4 Color)> lines)
        {
            lines.Clear();
            lines.Add((
                info.Complexity.ToString(CultureInfo.InvariantCulture) + " Complexity",
                LimitColor(info.Complexity, maxComplexity)));
            var rankColor = impostor ? Grey : Vector4.One;
            lines.Add(((rank < 0 ? "-" : rank.ToString(CultureInfo.InvariantCulture)) + " rank", rankColor));
            lines.Add(("VisTris " + ReadableNumber(info.VisibleTriangles), rankColor));
            lines.Add((
                info.SurfaceArea.ToString("0", CultureInfo.InvariantCulture) + " m^2",
                maxComplexity > 0 ? LimitColor(info.SurfaceArea, maxAttachmentArea) : Grey));
        }
    }
}
