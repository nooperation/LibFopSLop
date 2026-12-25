using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>A flat face with planar mapping, where it is and how its texture runs over it.</summary>
    /// <param name="Center">The middle of the part, which the texture is measured from.</param>
    /// <param name="Normal">Where the face looks, in the world.</param>
    /// <param name="Across">The direction the texture's S runs in (the binormal of planarProjection, llface.cpp:83).</param>
    /// <param name="Down">The direction the texture's T runs against.</param>
    public readonly record struct PlanarFace(Vector3 Center, Vector3 Normal, Vector3 Across, Vector3 Down);

    /// <summary>The stored placement of a texture on a face; the rotation is in radians.</summary>
    public readonly record struct TexturePlacement(float ScaleS, float ScaleT, float OffsetS, float OffsetT, float Rotation);

    /// <summary>Makes the texture of one planar face go on over others (LLFace::calcAlignedPlanarTE, llface.cpp:968).</summary>
    public static class PlanarAlign
    {
        /// <summary>planarProjection shows two repeats in a metre at scale 1.</summary>
        private const float RepeatsPerMeter = 2f;

        // Cosine of about one degree
        private const float SameWay = 0.9998f;

        // MAX_TES
        private const int MostFaces = 45;

        /// <summary>The placement on <paramref name="to"/> that continues <paramref name="placement"/> of <paramref name="from"/>.</summary>
        public static TexturePlacement Continue(PlanarFace from, TexturePlacement placement, PlanarFace to)
        {
            // How far the texture of one face is turned against that of the other
            var turn = MathF.Atan2(-Vector3.Dot(from.Down, to.Across), Vector3.Dot(from.Across, to.Across));
            var apart = to.Center - from.Center;
            var s = RepeatsPerMeter * Vector3.Dot(from.Across, apart);
            var t = -RepeatsPerMeter * Vector3.Dot(from.Down, apart);
            var (sin, cos) = MathF.SinCos(placement.Rotation);
            return placement with
            {
                // Rotate, scale, then move, as xform does (llface.cpp:728)
                OffsetS = WithoutWholeRepeats(placement.OffsetS + ((s * cos) + (t * sin)) * placement.ScaleS),
                OffsetT = WithoutWholeRepeats(placement.OffsetT + ((t * cos) - (s * sin)) * placement.ScaleT),
                Rotation = placement.Rotation - turn,
            };
        }

        public static bool LookTheSameWay(PlanarFace one, PlanarFace other) => Vector3.Dot(one.Normal, other.Normal) >= SameWay;

        /// <summary>
        /// The flat faces of a part by number. Curved ones have no single plane, so they are left out, as are sculpts.
        /// </summary>
        /// <param name="transform">The size, rotation and place of the part (<see cref="WorldScene.TryGetRenderTransform"/>).</param>
        public static Dictionary<int, PlanarFace> FindFlatFaces(WorldSceneObject part, Matrix4x4 transform)
        {
            var faces = new Dictionary<int, PlanarFace>();
            if (part.Geometry is { SculptMap: not null } || part.Shape is WorldPrimitiveShape.Avatar or WorldPrimitiveShape.Tree or WorldPrimitiveShape.Grass)
            {
                return faces;
            }

            var vertices = new List<WorldVertex>();
            var indices = new List<uint>();
            if (part.Geometry is not null)
            {
                WorldMeshBuilder.AddObjectMesh(vertices, indices, part, Matrix4x4.Identity, 0, MostFaces);
            }
            else
            {
                WorldVolumeMeshBuilder.Add(vertices, indices, part, Matrix4x4.Identity, 0, MostFaces);
            }

            var x = Vector3.Normalize(new Vector3(transform.M11, transform.M12, transform.M13));
            var y = Vector3.Normalize(new Vector3(transform.M21, transform.M22, transform.M23));
            var z = Vector3.Normalize(new Vector3(transform.M31, transform.M32, transform.M33));
            Vector3 ToWorld(Vector3 local) => (x * local.X) + (y * local.Y) + (z * local.Z);

            foreach (var group in vertices.GroupBy(static vertex => vertex.MaterialSlot))
            {
                var first = LocalNormal(group.First());
                if (group.Any(vertex => Vector3.Dot(LocalNormal(vertex), first) < SameWay))
                {
                    continue;
                }

                // The normal of the unsized part, as the mapping itself takes it (WorldMeshBuilder.ApplyPlanarMapping)
                var across = MathF.Abs(first.X) >= 0.5f
                    ? new Vector3(0, first.X < 0 ? -1 : 1, 0)
                    : new Vector3(first.Y > 0 ? -1 : 1, 0, 0);
                faces[group.Key] = new PlanarFace(
                    transform.Translation,
                    Vector3.Normalize(ToWorld(first / part.Scale)),
                    ToWorld(across),
                    ToWorld(Vector3.Cross(across, first)));
            }

            return faces;
        }

        // Meshes are built with Y up
        private static Vector3 LocalNormal(WorldVertex vertex) => Vector3.Normalize(new Vector3(vertex.Normal.X, -vertex.Normal.Z, vertex.Normal.Y));

        private static float WithoutWholeRepeats(float offset) => offset - MathF.Truncate(offset);
    }
}
