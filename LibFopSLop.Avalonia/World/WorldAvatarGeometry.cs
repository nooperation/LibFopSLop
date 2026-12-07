using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Avatar body geometry in avatar-local Second Life coordinates. Material slots are the avatar TextureEntry
    /// face indexes (head baked is 8, upper 9, lower 10, eyes 11, skirt 19, hair 20).
    /// </summary>
    public sealed record WorldAvatarGeometry(
        Vector3[] Positions,
        Vector3[] Normals,
        Vector2[] TextureCoordinates,
        uint[] Indices,
        int[] MaterialSlots)
    {
        public int VertexCount => Positions.Length;

        public int TriangleCount => Indices.Length / 3;

        public static WorldAvatarGeometry Empty { get; } = new([], [], [], [], []);
    }
}
