using LibFopSLop.Client;
using LibFopSLop.Jpeg2000;

namespace LibFopSLop.Avalonia.Models
{
    /// <summary>What a face has besides its picture, and whether that picture has an alpha channel.</summary>
    public sealed record FaceMaps(LegacyMaterial? Material, bool HasAlpha)
    {
        // LLMaterial::eDiffuseAlphaMode (llmaterial.h:40)
        public const int ModeNone = 0;
        public const int ModeBlend = 1;
        public const int ModeMask = 2;
        public const int ModeEmissive = 3;

        /// <summary>What the face does without a material.</summary>
        public static int UsualMode(bool hasAlpha) => hasAlpha ? ModeBlend : ModeNone;

        /// <summary>
        /// What to store for the wanted values; null when the face needs no material at all
        /// (LLSelectedTEMaterial::edit, llpanelface.h:430-474). The alpha mode only means something for a picture with alpha: a
        /// picture without gets None, as the official panel does (llpanelface.cpp:1267).
        /// </summary>
        public static LegacyMaterial? ToStore(LegacyMaterial wanted, bool hasAlpha)
        {
            var mode = hasAlpha ? wanted.DiffuseAlphaMode : ModeNone;
            return mode == UsualMode(hasAlpha) && wanted.NormalMap == Guid.Empty && wanted.SpecularMap == Guid.Empty
                ? null
                : wanted with { DiffuseAlphaMode = mode };
        }

        /// <summary>
        /// The older bumpiness and shininess give way to a map of the same kind (LLPanelFace::sendBump and sendShiny,
        /// llpanelface.cpp:586-650).
        /// </summary>
        public static ObjectSurfaceFace Surface(ObjectSurfaceFace face, LegacyMaterial? material)
        {
            const byte Bump = 0x1F;
            const byte Shiny = 0xC0;
            var kept = 0xFF;
            if (material is not null && material.NormalMap != Guid.Empty)
            {
                kept &= ~Bump;
            }

            if (material is not null && material.SpecularMap != Guid.Empty)
            {
                kept &= ~Shiny;
            }

            return face with { BumpShinyFullbright = (byte)(face.BumpShinyFullbright & kept) };
        }

        /// <summary>The region's copy went through rounding to 1/10000.</summary>
        public static bool IsSame(LegacyMaterial? stored, LegacyMaterial? wanted)
        {
            if (stored is null || wanted is null)
            {
                return stored is null && wanted is null;
            }

            return stored.NormalMap == wanted.NormalMap
                && stored.SpecularMap == wanted.SpecularMap
                && stored.DiffuseAlphaMode == wanted.DiffuseAlphaMode
                && stored.AlphaMaskCutoff == wanted.AlphaMaskCutoff
                && stored.SpecularExponent == wanted.SpecularExponent
                && stored.EnvironmentIntensity == wanted.EnvironmentIntensity
                && (stored.SpecularRed, stored.SpecularGreen, stored.SpecularBlue) == (wanted.SpecularRed, wanted.SpecularGreen, wanted.SpecularBlue)
                && Near(stored.NormalRepeatX, wanted.NormalRepeatX) && Near(stored.NormalRepeatY, wanted.NormalRepeatY)
                && Near(stored.NormalOffsetX, wanted.NormalOffsetX) && Near(stored.NormalOffsetY, wanted.NormalOffsetY)
                && Near(stored.NormalRotation, wanted.NormalRotation)
                && Near(stored.SpecularRepeatX, wanted.SpecularRepeatX) && Near(stored.SpecularRepeatY, wanted.SpecularRepeatY)
                && Near(stored.SpecularOffsetX, wanted.SpecularOffsetX) && Near(stored.SpecularOffsetY, wanted.SpecularOffsetY)
                && Near(stored.SpecularRotation, wanted.SpecularRotation);
        }

        private static bool Near(float one, float other) => MathF.Abs(one - other) < 0.0006f;

        /// <summary>
        /// A JPEG2000 picture with two or four channels has alpha. One that cannot be read counts as having it, as in the
        /// official panel (llpanelface.cpp:1246).
        /// </summary>
        public static bool HasAlphaChannel(byte[]? picture)
        {
            return picture is null
                || Jpeg2000Decoder.TryReadInfo(picture, out var info) == false
                || info.Components is 2 or >= 4;
        }
    }
}
