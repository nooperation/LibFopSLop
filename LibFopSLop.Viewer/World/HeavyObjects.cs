using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>What one object in the world (a root with its parts) costs to draw.</summary>
    /// <param name="Triangles">Those within the draw distance; what is further away is not drawn.</param>
    /// <param name="TextureBytes">Graphics memory of all its textures, also those other objects show.</param>
    /// <param name="OwnTextureBytes">Graphics memory of the textures nothing else shows: what hiding it can free.</param>
    public sealed record HeavyObject(Guid Id, Vector3 Position, float Distance, int Parts, int Triangles, int Textures, long TextureBytes, long OwnTextureBytes);

    public enum HeavyObjectOrder
    {
        OwnTextures,
        Textures,
        Triangles,
    }

    /// <summary>
    /// Finds the objects that cost the most to draw, so that somebody on a weak computer can hide them. Avatars and what they
    /// wear are left out, as they have a list of their own.
    /// </summary>
    public static class HeavyObjects
    {
        private const int SculptTriangles = 31 * 2 * 31;

        public static IReadOnlyList<HeavyObject> Measure(
            WorldSceneSnapshot scene,
            IReadOnlyDictionary<Guid, long> textureBytes,
            IReadOnlySet<Guid> hidden,
            Vector3 camera,
            float drawDistance,
            float volumeLodFactor)
        {
            ArgumentNullException.ThrowIfNull(scene);
            ArgumentNullException.ThrowIfNull(textureBytes);
            ArgumentNullException.ThrowIfNull(hidden);
            var roots = new Dictionary<uint, Tally>();
            foreach (var worldObject in scene.Objects)
            {
                if (worldObject.ParentLocalId == 0 && IsObject(worldObject) && hidden.Contains(worldObject.Id) == false)
                {
                    roots[worldObject.LocalId] = new Tally(worldObject);
                }
            }

            // Which object shows a texture; null once a second one, an avatar or a plant shows it too
            var owners = new Dictionary<Guid, Tally?>();
            var vertices = new List<WorldVertex>();
            var indices = new List<uint>();
            foreach (var worldObject in scene.Objects)
            {
                if (hidden.Contains(worldObject.Id))
                {
                    continue;
                }

                var rootId = worldObject.ParentLocalId == 0 ? worldObject.LocalId : worldObject.ParentLocalId;
                var tally = IsObject(worldObject) ? roots.GetValueOrDefault(rootId) : null;
                foreach (var texture in TexturesOf(worldObject))
                {
                    if (textureBytes.ContainsKey(texture) == false)
                    {
                        continue;
                    }

                    tally?.Textures.Add(texture);
                    if (owners.TryAdd(texture, tally) == false && ReferenceEquals(owners[texture], tally) == false)
                    {
                        owners[texture] = null;
                    }
                }

                if (tally is not null)
                {
                    tally.Parts++;
                    tally.Triangles += TrianglesShown(worldObject, tally.Root, camera, drawDistance, volumeLodFactor, vertices, indices);
                }
            }

            var result = new List<HeavyObject>(roots.Count);
            foreach (var tally in roots.Values)
            {
                long all = 0;
                long own = 0;
                foreach (var texture in tally.Textures)
                {
                    var bytes = textureBytes[texture];
                    all += bytes;
                    own += ReferenceEquals(owners[texture], tally) ? bytes : 0;
                }

                result.Add(new HeavyObject(
                    tally.Root.Id,
                    tally.Root.Position,
                    Vector3.Distance(camera, tally.Root.Position),
                    tally.Parts,
                    tally.Triangles,
                    tally.Textures.Count,
                    all,
                    own));
            }

            return result;
        }

        /// <summary>The heaviest first; of equals the nearest first.</summary>
        public static IReadOnlyList<HeavyObject> Heaviest(IReadOnlyList<HeavyObject> objects, HeavyObjectOrder order, int count)
        {
            Func<HeavyObject, long> weight = order switch
            {
                HeavyObjectOrder.OwnTextures => static item => item.OwnTextureBytes,
                HeavyObjectOrder.Textures => static item => item.TextureBytes,
                _ => static item => item.Triangles,
            };
            return objects.Where(item => weight(item) > 0).OrderByDescending(weight).ThenBy(static item => item.Distance).Take(count).ToArray();
        }

        private static bool IsObject(WorldSceneObject worldObject) =>
            worldObject.Shape is not (WorldPrimitiveShape.Avatar or WorldPrimitiveShape.Tree or WorldPrimitiveShape.Grass);

        private static int TrianglesShown(
            WorldSceneObject part,
            WorldSceneObject root,
            Vector3 camera,
            float drawDistance,
            float volumeLodFactor,
            List<WorldVertex> vertices,
            List<uint> indices)
        {
            var position = ReferenceEquals(part, root) ? root.Position : root.Position + Vector3.Transform(part.Position, root.Rotation);
            if (Vector3.Distance(camera, position) - (part.Scale.Length() * 0.5f) > drawDistance)
            {
                return 0;
            }

            if (part.Geometry?.SculptMap is not null)
            {
                return SculptTriangles;
            }

            if (part.GeometryAssetId != Guid.Empty || part.Geometry is { Indices.Length: > 0 })
            {
                // A mesh not loaded yet costs nothing yet
                return part.Geometry is { } mesh ? mesh.Indices.Length / 3 : 0;
            }

            var level = WorldMeshBuilder.SelectVolumeLod(part, camera, position, volumeLodFactor);
            vertices.Clear();
            indices.Clear();
            WorldVolumeMeshBuilder.Add(vertices, indices, part, Matrix4x4.Identity, 0, 8, null, WorldMeshBuilder.PrimDetailForLod(level));
            return indices.Count / 3;
        }

        private static IEnumerable<Guid> TexturesOf(WorldSceneObject worldObject)
        {
            foreach (var material in worldObject.FaceMaterials)
            {
                yield return material.TextureId;
                yield return material.NormalTextureId;
                yield return material.SpecularTextureId;
                yield return material.PbrMetallicRoughnessTextureId;
                yield return material.PbrEmissiveTextureId;
                yield return material.OcclusionTextureId;
            }
        }

        private sealed class Tally(WorldSceneObject root)
        {
            public WorldSceneObject Root { get; } = root;

            public HashSet<Guid> Textures { get; } = [];

            public int Parts { get; set; }

            public int Triangles { get; set; }
        }
    }
}
