using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Avatar body geometry in avatar-local Second Life coordinates. Material slots are the avatar TextureEntry
    /// face indexes (head baked is 8, upper 9, lower 10, eyes 11, skirt 19, hair 20).
    /// </summary>
    /// <remarks>
    /// Bind-pose geometry also carries <see cref="SkinJoints"/>/<see cref="SkinWeights"/> indexing <see cref="Palette"/>:
    /// the positions are morphed but not posed, and the renderer skins them on the GPU with the palette evaluated for the
    /// current skeleton pose, the way LLViewerJointMesh renders through avatarSkinV.glsl.
    /// </remarks>
    public sealed record WorldAvatarGeometry(
        Vector3[] Positions,
        Vector3[] Normals,
        Vector2[] TextureCoordinates,
        uint[] Indices,
        int[] MaterialSlots)
    {
        public int VertexCount => Positions.Length;

        public int TriangleCount => Indices.Length / 3;

        public Vector4[]? SkinJoints { get; init; }

        public Vector4[]? SkinWeights { get; init; }

        public IReadOnlyList<WorldAvatarPaletteEntry>? Palette { get; init; }

        public bool IsBindPose => SkinJoints is not null && SkinWeights is not null && Palette is not null;

        public static WorldAvatarGeometry Empty { get; } = new([], [], [], [], []);
    }

    /// <summary>
    /// One body palette matrix: the skin joint matrix of <see cref="BoneIndex"/> (with its pivot, as LLViewerJointMesh
    /// builds it), or <see cref="Local"/> times that joint's world matrix for rigid parts such as the eyeballs.
    /// </summary>
    public readonly record struct WorldAvatarPaletteEntry(int BoneIndex, Matrix4x4? Local);
}
