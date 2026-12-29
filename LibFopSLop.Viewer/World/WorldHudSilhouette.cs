using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Selection silhouettes for HUD objects (LLSelectMgr::renderSilhouettes in the HUD camera,
    /// llselectmgr.cpp:7316-7330). The HUD pass is orthographic along -z, so an edge is on the silhouette when only one
    /// of the selected triangles uses it (open or hard-shaded edges, such as a box's face borders) or when its two
    /// triangles face opposite ways on screen. Each edge becomes a screen-aligned ribbon in HUD pass space, in the
    /// manipulator vertex format (position xyz, colour rgba).
    /// </summary>
    public static class WorldHudSilhouette
    {
        public const int FloatsPerVertex = 7;

        /// <summary>
        /// Appends the silhouette ribbons of every triangle whose vertices belong to <paramref name="objectIds"/>.
        /// <paramref name="edges"/> is caller-owned scratch reused between rebuilds. Returns the vertex count added.
        /// </summary>
        public static int Append(
            WorldMesh mesh,
            IReadOnlySet<Guid> objectIds,
            float halfWidth,
            Vector4 color,
            List<float> output,
            Dictionary<(uint A, uint B), int> edges)
        {
            ArgumentNullException.ThrowIfNull(mesh);
            ArgumentNullException.ThrowIfNull(objectIds);
            ArgumentNullException.ThrowIfNull(output);
            ArgumentNullException.ThrowIfNull(edges);
            edges.Clear();
            if (objectIds.Count == 0 || halfWidth <= 0f)
            {
                return 0;
            }

            var vertices = mesh.Vertices;
            var indices = mesh.Indices;
            // Value: bit 0 = seen facing +z, bit 1 = seen facing -z, bits 2+ = use count.
            for (var index = 0; index + 2 < indices.Length; index += 3)
            {
                var a = indices[index];
                var b = indices[index + 1];
                var c = indices[index + 2];
                if (a >= vertices.Length || b >= vertices.Length || c >= vertices.Length
                    || objectIds.Contains(vertices[a].ObjectId) == false)
                {
                    continue;
                }

                var pa = vertices[a].Position;
                var pb = vertices[b].Position;
                var pc = vertices[c].Position;
                var facingZ = (pb.X - pa.X) * (pc.Y - pa.Y) - (pb.Y - pa.Y) * (pc.X - pa.X);
                var facing = facingZ >= 0f ? 1 : 2;
                AddEdge(edges, a, b, facing);
                AddEdge(edges, b, c, facing);
                AddEdge(edges, c, a, facing);
            }

            var added = 0;
            foreach (var ((first, second), value) in edges)
            {
                var uses = value >> 2;
                var mixedFacing = (value & 3) == 3;
                if (uses != 1 && mixedFacing == false)
                {
                    continue;
                }

                var start = vertices[first].Position;
                var end = vertices[second].Position;
                var along = new Vector2(end.X - start.X, end.Y - start.Y);
                if (along.LengthSquared() < 1e-14f)
                {
                    // Seen end-on along the view direction: nothing to draw.
                    continue;
                }

                along = Vector2.Normalize(along);
                var side = new Vector3(-along.Y * halfWidth, along.X * halfWidth, 0f);
                AppendVertex(output, start - side, color);
                AppendVertex(output, end - side, color);
                AppendVertex(output, end + side, color);
                AppendVertex(output, start - side, color);
                AppendVertex(output, end + side, color);
                AppendVertex(output, start + side, color);
                added += 6;
            }

            return added;
        }

        private static void AddEdge(Dictionary<(uint A, uint B), int> edges, uint first, uint second, int facing)
        {
            var key = first < second ? (first, second) : (second, first);
            ref var value = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(edges, key, out _);
            value = (value | facing) + 4;
        }

        private static void AppendVertex(List<float> output, Vector3 position, Vector4 color)
        {
            output.Add(position.X);
            output.Add(position.Y);
            output.Add(position.Z);
            output.Add(color.X);
            output.Add(color.Y);
            output.Add(color.Z);
            output.Add(color.W);
        }
    }
}
