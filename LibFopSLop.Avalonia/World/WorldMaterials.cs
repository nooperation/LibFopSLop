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

        public bool UsesUnsupportedBumpPlaceholder => Bump != 0 && NormalTextureId == Guid.Empty;

        public bool UsesUnsupportedPbrEmissiveTexturePlaceholder => PbrEmissiveTextureId != Guid.Empty;
    }

    public sealed record WorldTextureAsset(Guid Id, int Width, int Height, byte[] Rgba, bool HasAlpha)
    {
        public long ByteCount => Rgba.LongLength;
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
