using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>The Object Weights floater's render section and display weight for a selection.</summary>
    /// <param name="Lod">The roots' shared volume LOD 0-3, or -1 when they differ (the floater's "multiple_lods").</param>
    /// <param name="MeshLodsPartial">A mesh part counted only its loaded LOD in the per-LOD rows.</param>
    public sealed record WorldObjectRenderInfo(
        int Roots,
        int Parts,
        int Lod,
        int TrianglesShown,
        long PixelArea,
        int HighTriangles,
        int MediumTriangles,
        int LowTriangles,
        int LowestTriangles,
        uint DisplayWeight,
        bool MeshLodsPartial,
        bool LodBreakdownTruncated);

    /// <summary>
    /// Render-side numbers for <c>LLFloaterObjectWeights::refreshDataFromSelection</c> (llfloaterobjectweights.cpp:300-390):
    /// per root the volume LOD, triangles shown and pixel area, per part the triangles at every LOD
    /// (<c>recursiveGetLODTriangleCount</c>, llviewerobject.cpp:4210-4229, and <c>LLVOVolume::getLODTriangleCount</c>,
    /// llvovolume.cpp:4458-4486), and the display weight (<c>getSelectedObjectRenderCost</c>). Runs once per selection
    /// refresh, never per frame; prim LOD counts reuse the shared shape templates.
    /// </summary>
    public static class WorldObjectWeights
    {
        /// <summary>Parts beyond this many skip the per-LOD prim rebuilds (the rows then cover the first ones).</summary>
        public const int MaxLodBreakdownParts = 512;

        private const int DefaultSculptTriangles = 31 * 2 * 31;

        public static WorldObjectRenderInfo Compute(
            WorldSceneSnapshot snapshot,
            IReadOnlyCollection<Guid> rootIds,
            Vector3 cameraPosition,
            float fieldOfView,
            int screenWidth,
            int screenHeight,
            float volumeLodFactor)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            ArgumentNullException.ThrowIfNull(rootIds);
            var wanted = rootIds as HashSet<Guid> ?? [.. rootIds];
            var roots = new List<WorldSceneObject>(wanted.Count);
            var children = new Dictionary<uint, List<WorldSceneObject>>();
            foreach (var worldObject in snapshot.Objects)
            {
                if (wanted.Contains(worldObject.Id))
                {
                    roots.Add(worldObject);
                }

                if (worldObject.ParentLocalId != 0)
                {
                    if (children.TryGetValue(worldObject.ParentLocalId, out var list) == false)
                    {
                        children[worldObject.ParentLocalId] = list = [];
                    }

                    list.Add(worldObject);
                }
            }

            // Parts with the world position their volume LOD is measured from. Linksets are one level deep;
            // a child's position is relative to its root.
            var parts = new List<(WorldSceneObject Part, Vector3 WorldPosition)>();
            var lod = int.MinValue;
            var pixelArea = 0.0;
            var screenArea = (double)Math.Max(0, screenWidth) * Math.Max(0, screenHeight);
            var pixelMeterRatio = screenHeight / (2.0 * Math.Tan(Math.Max(0.01f, fieldOfView) * 0.5));
            foreach (var root in roots)
            {
                var rootLod = WorldMeshBuilder.SelectVolumeLod(root, cameraPosition, volumeLodFactor);
                lod = lod == int.MinValue ? rootLod : lod == rootLod ? lod : -1;
                pixelArea += PixelArea(root, cameraPosition, pixelMeterRatio, screenArea);
                parts.Add((root, root.Position));
                if (children.TryGetValue(root.LocalId, out var rootChildren))
                {
                    foreach (var child in rootChildren)
                    {
                        // Seated avatars are children of the seat but not part of the linkset.
                        if (child.Shape != WorldPrimitiveShape.Avatar)
                        {
                            parts.Add((child, root.Position + Vector3.Transform(child.Position, root.Rotation)));
                        }
                    }
                }
            }

            // Upstream recursiveGetLODTriangleCount assigns (not adds) per root, so a multi-root selection shows the last
            // root's rows; these sum every root, matching the summed triangles shown.
            Span<int> lodTriangles = stackalloc int[4];
            Span<int> partTriangles = stackalloc int[4];
            var trianglesShown = 0;
            var meshPartial = false;
            var vertices = new List<WorldVertex>();
            var indices = new List<uint>();
            for (var index = 0; index < parts.Count; index++)
            {
                var (part, worldPosition) = parts[index];
                partTriangles.Clear();
                int shownLevel;
                if (part.GeometryAssetId != Guid.Empty)
                {
                    // Only the loaded mesh LOD is decoded; the official loads every LOD to count it.
                    shownLevel = part.GeometryLod is >= 0 and <= 3 ? part.GeometryLod : 0;
                    partTriangles[shownLevel] = part.Geometry is { Indices.Length: > 0 } meshGeometry ? meshGeometry.Indices.Length / 3 : 0;
                    meshPartial = true;
                }
                else if (part.Geometry?.SculptMap is not null || part.Shape is WorldPrimitiveShape.Tree or WorldPrimitiveShape.Grass)
                {
                    // Default sculpts are a constant 32x32 patch (llvovolume.cpp:4481-4483); foliage is not a volume.
                    shownLevel = 3;
                    partTriangles.Fill(part.Geometry?.SculptMap is not null ? DefaultSculptTriangles : WorldAvatarComplexityEstimator.TriangleCount(part));
                }
                else
                {
                    // Prims: the shared shape template at each detail (as refVolume(params, lod)); past the cap only the
                    // shown level is built.
                    shownLevel = WorldMeshBuilder.SelectVolumeLod(part, cameraPosition, worldPosition, volumeLodFactor);
                    for (var level = 0; level < 4; level++)
                    {
                        if (index >= MaxLodBreakdownParts && level != shownLevel)
                        {
                            continue;
                        }

                        vertices.Clear();
                        indices.Clear();
                        WorldVolumeMeshBuilder.Add(vertices, indices, part, Matrix4x4.Identity, 0, 8, null, WorldMeshBuilder.PrimDetailForLod(level));
                        partTriangles[level] = indices.Count / 3;
                    }
                }

                trianglesShown += partTriangles[shownLevel];
                if (index < MaxLodBreakdownParts)
                {
                    for (var level = 0; level < 4; level++)
                    {
                        lodTriangles[level] += partTriangles[level];
                    }
                }
            }

            return new WorldObjectRenderInfo(
                roots.Count,
                parts.Count,
                lod == int.MinValue ? -1 : lod,
                trianglesShown,
                (long)Math.Min(pixelArea, 10_000_000),
                lodTriangles[3],
                lodTriangles[2],
                lodTriangles[1],
                lodTriangles[0],
                WorldAvatarComplexityEstimator.EstimateObjects(parts.ConvertAll(entry => entry.Part), snapshot.Textures),
                meshPartial,
                parts.Count > MaxLodBreakdownParts);
        }

        /// <summary>
        /// LLViewerObject::setPixelAreaAndAngle (llviewerobject.cpp:3916-3958): (pixels per metre × max scale) × (pixels per
        /// metre × mid scale) at the range from the camera less half the min scale, capped at the screen area. Volumes refine
        /// this per face upstream; the object-level estimate is what the floater sums here.
        /// </summary>
        internal static double PixelArea(WorldSceneObject root, Vector3 cameraPosition, double pixelMeterRatio, double screenArea)
        {
            var scale = Vector3.Abs(root.Scale);
            var max = MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z));
            var min = MathF.Min(scale.X, MathF.Min(scale.Y, scale.Z));
            var mid = scale.X + scale.Y + scale.Z - max - min;
            var range = Vector3.Distance(cameraPosition, root.Position) - (min * 0.5f);
            if (range < 0.001f)
            {
                return screenArea;
            }

            var pixelsPerMeter = pixelMeterRatio / range;
            return Math.Min(pixelsPerMeter * max * pixelsPerMeter * mid, screenArea);
        }
    }
}
