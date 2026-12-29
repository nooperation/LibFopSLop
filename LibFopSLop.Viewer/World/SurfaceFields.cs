using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// What the Texture tab shows for the packed values of a face, in the official units: offsets -1 to 1, rotation in
    /// degrees, glow 0 to 1, transparency in percent (LLPrimitive::packTEMessage, llprimitive.cpp:1248-1250;
    /// panel_tools_texture.xml).
    /// </summary>
    public static class SurfaceFields
    {
        private const float OffsetPack = 0x7FFF;
        private const float RotationPack = 0x8000;

        public static float Offset(short packed) => Math.Clamp(packed / OffsetPack, -1f, 1f);

        public static short PackOffset(float offset) => (short)MathF.Round(Math.Clamp(offset, -1f, 1f) * OffsetPack);

        public static float RotationDegrees(short packed) => packed / RotationPack * 360f;

        /// <summary>A full turn is no turn (the fmod in packTEMessage).</summary>
        public static short PackRotation(float degrees)
            => (short)Math.Clamp(MathF.Round(degrees % 360f / 360f * RotationPack), short.MinValue, short.MaxValue);

        public static float Glow(byte packed) => packed / 255f;

        public static byte PackGlow(float glow) => (byte)MathF.Round(Math.Clamp(glow, 0f, 1f) * 255f);

        public static float TransparencyPercent(byte alpha) => (255 - alpha) / 2.55f;

        public static byte PackTransparency(float percent) => (byte)(255 - (int)MathF.Round(Math.Clamp(percent, 0f, 100f) * 2.55f));

        /// <summary>The sides of the part a face's texture runs along (LLPrimitive::getTESTAxes, llprimitive.cpp:1650).</summary>
        public static (float S, float T) FaceSize(int face, Vector3 scale) => face switch
        {
            1 or 3 => (scale.X, scale.Z),
            2 or 4 => (scale.Y, scale.Z),
            _ => (scale.X, scale.Y),
        };

        /// <summary>The larger of the two directions, as the official panel shows it (llpanelface.cpp:5682-5684).</summary>
        public static float RepeatsPerMeter(int face, Vector3 scale, float repeatsS, float repeatsT)
        {
            var (s, t) = FaceSize(face, scale);
            return s <= 0 || t <= 0 ? 0 : MathF.Max(repeatsS / s, repeatsT / t);
        }
    }
}
