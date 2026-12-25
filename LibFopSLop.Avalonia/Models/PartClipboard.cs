using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Models
{
    /// <summary>LLPanelVolume::onCopyFeatures: the flexible path, physics and material of one part.</summary>
    public sealed record CopiedFeatures(ObjectFlexible? Flexible, ObjectPhysicsChange? Physics, ObjectMaterial? Material);

    /// <summary>LLPanelVolume::onCopyLight: light, projector and reflection probe; null means the part had none.</summary>
    public sealed record CopiedLight(ObjectLight? Light, ObjectLightImage? Projector, ObjectReflectionProbe? Probe)
    {
        /// <summary>The projector's picture may not be copied, so it stayed behind.</summary>
        public bool ProjectorLeftOut { get; init; }
    }

    /// <summary>One face as copied, with the ids the user may not take along marked.</summary>
    public sealed record CopiedFace(ObjectSurfaceFace Surface)
    {
        public bool MayUseTexture { get; init; } = true;

        /// <summary>The normal and specular maps; null when the face has none.</summary>
        public LegacyMaterial? Material { get; init; }

        public bool MayUseNormalMap { get; init; } = true;
        public bool MayUseSpecularMap { get; init; } = true;

        /// <summary>The PBR material; empty when the face has none.</summary>
        public Guid PbrMaterial { get; init; }

        public bool MayUsePbr { get; init; } = true;

        /// <summary>The changes on top of the PBR material, as the document the grid takes.</summary>
        public string? PbrChanges { get; init; }
    }

    /// <summary>
    /// The faces last copied. One face can go onto any face or all of them; several need as many faces
    /// (LLPanelFace::onPasteTexture, llpanelface.cpp:4454-4511).
    /// </summary>
    public sealed record CopiedFaces(IReadOnlyList<CopiedFace> Faces)
    {
        /// <summary>
        /// The copied face for each face of the target, null where nothing changes. <paramref name="onlyFace"/> null means the
        /// whole part. The error says why nothing can be pasted.
        /// </summary>
        public CopiedFace?[] For(int faceCount, int? onlyFace, out string? error)
        {
            error = null;
            var result = new CopiedFace?[faceCount];
            if (onlyFace is { } face)
            {
                if (face < 0 || face >= faceCount)
                {
                    error = $"This part has faces 0 to {faceCount - 1}.";
                }
                else if (Faces.Count != 1)
                {
                    error = $"{Faces.Count} faces were copied. Tick \"Every face\" to paste them, or copy one face.";
                }
                else
                {
                    result[face] = Faces[0];
                }

                return result;
            }

            if (Faces.Count != 1 && Faces.Count != faceCount)
            {
                error = $"{Faces.Count} faces were copied, but this part has {faceCount}. Both need the same number.";
                return result;
            }

            for (var index = 0; index < faceCount; index++)
            {
                result[index] = Faces.Count == 1 ? Faces[0] : Faces[index];
            }

            return result;
        }

        /// <summary>LLPanelFace::onPasteColor: colour, transparency, full bright and glow.</summary>
        public static ObjectSurfaceFace WithColor(ObjectSurfaceFace target, ObjectSurfaceFace source)
        {
            const byte Fullbright = 0x20;
            return target with
            {
                Red = source.Red,
                Green = source.Green,
                Blue = source.Blue,
                Alpha = source.Alpha,
                Glow = source.Glow,
                BumpShinyFullbright = (byte)((target.BumpShinyFullbright & ~Fullbright) | (source.BumpShinyFullbright & Fullbright)),
            };
        }

        /// <summary>
        /// LLPanelFace::onPasteTexture: the picture and how it lies, bumpiness, shininess, full bright and mapping. The media
        /// flag stays, because the page on the face is not copied.
        /// </summary>
        public static ObjectSurfaceFace WithTexture(ObjectSurfaceFace target, CopiedFace source)
        {
            const byte Mapping = 0x06;
            var from = source.Surface;
            return target with
            {
                TextureId = source.MayUseTexture ? from.TextureId : target.TextureId,
                ScaleS = from.ScaleS,
                ScaleT = from.ScaleT,
                OffsetS = from.OffsetS,
                OffsetT = from.OffsetT,
                Rotation = from.Rotation,
                BumpShinyFullbright = from.BumpShinyFullbright,
                MediaFlags = (byte)((target.MediaFlags & ~Mapping) | (from.MediaFlags & Mapping)),
            };
        }

        /// <summary>The normal and specular maps for a face that has <paramref name="current"/>; null takes them away.</summary>
        public static LegacyMaterial? MaterialFor(LegacyMaterial? current, CopiedFace source)
        {
            return source.Material is not { } material
                ? null
                : material with
                {
                    NormalMap = source.MayUseNormalMap ? material.NormalMap : current?.NormalMap ?? Guid.Empty,
                    SpecularMap = source.MayUseSpecularMap ? material.SpecularMap : current?.SpecularMap ?? Guid.Empty,
                };
        }

        /// <summary>How many different things had to stay behind for want of permission.</summary>
        public int LeftOut => Faces
            .SelectMany(static face => new[]
            {
                face.MayUseTexture ? Guid.Empty : face.Surface.TextureId,
                face.MayUseNormalMap ? Guid.Empty : face.Material?.NormalMap ?? Guid.Empty,
                face.MayUseSpecularMap ? Guid.Empty : face.Material?.SpecularMap ?? Guid.Empty,
                face.MayUsePbr ? Guid.Empty : face.PbrMaterial,
            })
            .Where(static id => id != Guid.Empty)
            .Distinct()
            .Count();
    }
}
