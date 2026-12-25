using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// What the repeats of a face become when its object is resized (LLSelectMgr::adjustTexturesByScale, llselectmgr.cpp:3116).
    /// A texture usually grows with the face by itself, but planar mapping counts in half metres; so stretching changes the planar
    /// faces and keeping the size changes the others.
    /// </summary>
    public static class TextureFit
    {
        private const byte PlanarMapping = 1;

        /// <summary>By how much the repeats of a face are to be multiplied; null when they stay.</summary>
        public static Vector2? Ratio(int face, byte mapping, Vector3 before, Vector3 after, bool stretch)
        {
            var planar = mapping == PlanarMapping;
            if (planar != stretch)
            {
                return null;
            }

            var growth = after / before;
            var (s, t) = Axes(face);
            var ratio = new Vector2(growth[s], growth[t]);
            if (planar)
            {
                ratio = Vector2.One / ratio;
            }

            return float.IsFinite(ratio.X) && float.IsFinite(ratio.Y) && ratio is { X: > 0, Y: > 0 } && Vector2.Distance(ratio, Vector2.One) > 0.0001f
                ? ratio
                : null;
        }

        /// <summary>LLPrimitive::getTESTAxes (llprimitive.cpp:1650): the sides of the object a face of a box lies along.</summary>
        public static (int S, int T) Axes(int face) => face switch
        {
            1 or 3 => (0, 2),
            2 or 4 => (1, 2),
            _ => (0, 1),
        };

        public static ObjectSurfaceFace Fit(ObjectSurfaceFace face, Vector2 ratio) => face with { ScaleS = face.ScaleS * ratio.X, ScaleT = face.ScaleT * ratio.Y };

        public static LegacyMaterial Fit(LegacyMaterial material, Vector2 ratio) => material with
        {
            NormalRepeatX = material.NormalRepeatX * ratio.X,
            NormalRepeatY = material.NormalRepeatY * ratio.Y,
            SpecularRepeatX = material.SpecularRepeatX * ratio.X,
            SpecularRepeatY = material.SpecularRepeatY * ratio.Y,
        };

        /// <summary>glTF repeats count from a corner, so the offset moves to keep the middle where it is (llselectmgr.cpp:3247).</summary>
        public static PbrTextureTransform Fit(PbrTextureTransform placement, Vector2 ratio)
        {
            var scale = placement.Scale * ratio;
            var change = (placement.Scale - scale) * 0.5f;
            var (sin, cos) = MathF.SinCos(placement.Rotation);
            var offset = placement.Offset + new Vector2(cos * change.X + sin * change.Y, -sin * change.X + cos * change.Y);
            return placement with { Scale = scale, Offset = new Vector2(offset.X - MathF.Floor(offset.X), offset.Y - MathF.Floor(offset.Y)) };
        }
    }
}
