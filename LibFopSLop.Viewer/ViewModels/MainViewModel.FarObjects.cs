using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What is known of the objects beyond the draw distance (diagnostics <c>/cells?far=1</c>).</summary>
    public sealed partial class MainViewModel
    {
        private static readonly float[] s_farBands = [48f, 64f, 128f, 256f, 512f, float.MaxValue];
        private static readonly float[] s_farRadii = [1f, 2.5f, 5f, 10f, float.MaxValue];

        /// <summary>One row per distance band, kind and size; empty ones are left out.</summary>
        internal IReadOnlyList<FarObjectRow> FarObjectCensus()
        {
            var scene = RenderScene.Capture();
            var camera = RenderCamera.CapturePose().Eye;
            var byLocalId = new Dictionary<uint, WorldSceneObject>(scene.Objects.Count);
            foreach (var worldObject in scene.Objects)
            {
                byLocalId[worldObject.LocalId] = worldObject;
            }

            var rows = new Dictionary<(int Band, string Kind, int Size), (int Objects, int Colored)>();
            foreach (var worldObject in scene.Objects)
            {
                if (WorldAttachmentHierarchy.IsPlacedInWorld(worldObject, byLocalId) == false)
                {
                    continue;
                }

                var position = Vector3.Transform(Vector3.Zero, SecondLifeCoordinates.ResolveObjectTransform(worldObject, byLocalId));
                var radius = worldObject.Scale.Length() * 0.5f;
                var distance = MathF.Max(0f, Vector3.Distance(position, camera) - radius);
                var kind = worldObject.GeometryAssetId == Guid.Empty ? "prim" : (worldObject.GeometryType & 0x3F) == 5 ? "mesh" : "sculpt";
                var key = (Array.FindIndex(s_farBands, limit => distance < limit), kind, Array.FindIndex(s_farRadii, limit => radius < limit));
                var isColored = CollectObjectTextures(worldObject, out _).Any(TextureColors.Shared.Knows);
                var row = rows.GetValueOrDefault(key);
                rows[key] = (row.Objects + 1, row.Colored + (isColored ? 1 : 0));
            }

            return rows
                .OrderBy(static row => row.Key)
                .Select(static row => new FarObjectRow(s_farBands[row.Key.Band], row.Key.Kind, s_farRadii[row.Key.Size], row.Value.Objects, row.Value.Colored))
                .ToList();
        }

        /// <param name="Within">Upper end of the distance band in metres.</param>
        /// <param name="Kind">prim, mesh or sculpt.</param>
        /// <param name="Radius">Upper end of the size class in metres.</param>
        /// <param name="Objects">Prims, not linksets.</param>
        /// <param name="Colored">How many have a texture whose average colour is known.</param>
        internal readonly record struct FarObjectRow(float Within, string Kind, float Radius, int Objects, int Colored);
    }
}
