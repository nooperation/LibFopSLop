using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    public enum WorldAlphaMode
    {
        Opaque,
        Mask,
        Blend,
    }

    public readonly record struct WorldTextureTransform(Vector2 Scale, Vector2 Offset, float Rotation)
    {
        public static WorldTextureTransform Identity { get; } = new(Vector2.One, Vector2.Zero, 0);
    }

    public sealed record WorldSurfaceMaterial
    {
        public Guid TextureId { get; init; }

        public Vector4 Color { get; init; } = Vector4.One;

        public Vector2 TextureScale { get; init; } = Vector2.One;

        public Vector2 TextureOffset { get; init; }

        public float TextureRotation { get; init; }

        public int TextureCoordinateSet { get; init; }

        public bool Fullbright { get; init; }

        public float Glow { get; init; }

        public byte Shiny { get; init; }

        public byte Bump { get; init; }

        public Guid LegacyMaterialId { get; init; }

        public Guid NormalTextureId { get; init; }

        public WorldTextureTransform? NormalTextureTransform { get; init; }

        public int NormalTextureCoordinateSet { get; init; }

        public float NormalScale { get; init; } = 1;

        public Guid SpecularTextureId { get; init; }

        public Guid PbrMetallicRoughnessTextureId { get; init; }

        public WorldTextureTransform? PbrMetallicRoughnessTextureTransform { get; init; }

        public int PbrMetallicRoughnessTextureCoordinateSet { get; init; }

        public Guid PbrEmissiveTextureId { get; init; }

        public WorldTextureTransform? PbrEmissiveTextureTransform { get; init; }

        public int PbrEmissiveTextureCoordinateSet { get; init; }

        public Guid OcclusionTextureId { get; init; }

        public WorldTextureTransform? OcclusionTextureTransform { get; init; }

        public int OcclusionTextureCoordinateSet { get; init; }

        public float OcclusionStrength { get; init; } = 1;

        public Vector3 SpecularColor { get; init; } = Vector3.One;

        public float SpecularStrength { get; init; }

        public float Metallic { get; init; }

        public float Roughness { get; init; } = 1;

        public Vector3 EmissiveColor { get; init; }

        public WorldAlphaMode AlphaMode { get; init; }

        public float AlphaCutoff { get; init; } = 0.5f;

        public bool DoubleSided { get; init; }

        /// <summary>Marks the region water plane so the shared shader can apply ripple normals and Fresnel reflections.</summary>
        public bool IsWater { get; init; }

        public bool UsesUnsupportedBumpPlaceholder => Bump != 0 && NormalTextureId == Guid.Empty;

        public bool UsesUnsupportedPbrEmissiveTexturePlaceholder => PbrEmissiveTextureId != Guid.Empty;
    }

    /// <summary>A scripted local point light; the colour already includes the scripted intensity.</summary>
    public sealed record WorldLocalLight(Vector3 Color, float Radius, float Cutoff, float Falloff);

    /// <summary>Scripted projector parameters: fov and focus in radians, plus ambient contribution.</summary>
    public sealed record WorldLightImageParameters(Guid TextureId, Vector3 Parameters);

    /// <summary>A scripted spotlight in render coordinates; the beam points along <see cref="Direction"/>.</summary>
    public readonly record struct WorldSpotLight(
        Vector3 Position,
        Vector3 Color,
        Vector3 Direction,
        Guid TextureId,
        Matrix4x4 ProjectorMatrix,
        Matrix4x4 ViewProjectionMatrix,
        float Radius,
        float Cutoff,
        float Falloff,
        float CosineOuter,
        float Focus,
        float Ambiance);

    /// <summary>Scripted reflection-probe parameters; flags are box 0x1, dynamic 0x2 and mirror 0x4.</summary>
    public sealed record WorldReflectionProbeParameters(float Ambiance, float ClipDistance, byte Flags);

    /// <summary>A nearby reflection probe in render coordinates with its scripted influence parameters.</summary>
    public readonly record struct WorldReflectionProbe(
        Vector3 Position,
        float Ambiance,
        float ClipDistance,
        byte Flags,
        Vector3 AxisX,
        Vector3 AxisY,
        Vector3 AxisZ,
        Vector3 Extents)
    {
        public bool IsBox => (Flags & 0x1) != 0;
        public bool IsMirror => (Flags & 0x4) != 0;
    }

    /// <summary>Scripted flexible-path parameters used to bend the rendered volume.</summary>
    public sealed record WorldFlexibleParameters(
        float Tension,
        float AirFriction,
        float Gravity,
        float WindSensitivity,
        Vector3 UserForce,
        int SimulateLod);

    public sealed record WorldTextureAsset(Guid Id, int Width, int Height, byte[] Rgba, bool HasAlpha)
    {
        public long ByteCount => Rgba.LongLength;

        /// <summary>
        /// Reserved for assets that are expensive to re-fetch and are referenced by always-visible geometry,
        /// such as avatar baked textures. Retained textures are evicted only when no unretained candidate exists.
        /// </summary>
        public bool Retain { get; init; }
    }

    public sealed record WorldTerrainMaterial(
        IReadOnlyList<Guid> LegacyTextureIds,
        IReadOnlyList<float> HeightStarts,
        IReadOnlyList<float> HeightRanges)
    {
        public bool PbrAdvertised { get; init; }

        public bool PbrTransformsAdvertised { get; init; }

        public bool UsesUnsupportedPbrPlaceholder => PbrAdvertised;

        public static WorldTerrainMaterial Default { get; } = new(Array.Empty<Guid>(), Array.Empty<float>(), Array.Empty<float>());
    }

    public sealed record WorldDrawBatch(
        int StartIndex,
        int IndexCount,
        WorldSurfaceMaterial Material,
        Vector3 SortCenter,
        bool IsTerrain,
        IReadOnlyList<Guid> TerrainTextureIds,
        IReadOnlyList<float> TerrainHeightStarts,
        IReadOnlyList<float> TerrainHeightRanges)
    {
        public float BoundingRadius { get; init; }
    }
}
