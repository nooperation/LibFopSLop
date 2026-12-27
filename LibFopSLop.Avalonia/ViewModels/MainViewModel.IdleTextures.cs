using System.Globalization;
using System.Numerics;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Diagnostics: the textures that objects ask for although nothing draws them, by who asks.</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>
        /// Counts the textures no built mesh references, held or let go of again, each under its likeliest user: the first of the
        /// reasons below that holds for any face with it. <paramref name="examples"/> of each reason come along.
        /// </summary>
        public object IdleTextureCensus(int examples)
        {
            var scene = RenderScene.Capture();
            var eye = RenderCamera.CapturePose().Eye;
            var drawDistance = EffectiveWorldDrawDistance;
            var byLocalId = new Dictionary<uint, WorldSceneObject>(scene.Objects.Count);
            foreach (var worldObject in scene.Objects)
            {
                byLocalId[worldObject.LocalId] = worldObject;
            }

            var idle = new Dictionary<Guid, (int Rank, string Reason, WorldSceneObject? User, float Distance, float Size)>();
            var pixels = new Dictionary<Guid, long>();
            var asked = new HashSet<Guid>();
            var held = 0;
            foreach (var texture in RenderScene.CaptureTextureAssets())
            {
                held++;
                if (RenderScene.IsTextureActive(texture.Id) == false)
                {
                    idle[texture.Id] = (int.MaxValue, "no object uses it", null, 0, 0);
                    pixels[texture.Id] = (long)texture.Width * texture.Height;
                }
            }

            void Note(Guid textureId, string slot, int rank, string reason, WorldSceneObject user, float distance, float size)
            {
                if (textureId == Guid.Empty || SecondLifeAvatarTextureIds.TryGetBakedFaceIndex(textureId, out _))
                {
                    return;
                }

                asked.Add(textureId);
                if (idle.TryGetValue(textureId, out var known) == false)
                {
                    if (RenderScene.IsTextureActive(textureId))
                    {
                        return;
                    }

                    known.Rank = int.MaxValue;
                }

                if (rank < known.Rank)
                {
                    idle[textureId] = (rank, $"{reason}, {slot}", user, distance, size);
                }
            }

            foreach (var worldObject in scene.Objects)
            {
                if (worldObject.Shape == WorldPrimitiveShape.Avatar)
                {
                    // Bakes are asked for by name, and only those that show
                    continue;
                }

                var (position, radius, _, _) = ResolveTextureDemandPosition(scene, worldObject, byLocalId);
                var distance = Vector3.Distance(position, eye);
                var size = radius / MathF.Max(0.1f, distance);
                var worn = WornBy(worldObject, byLocalId);
                var hud = WorldAttachmentHierarchy.IsHudAttachment(worldObject, byLocalId);
                var (rank, reason) = worn is not null
                    ? hud ? (90, worn.Id == _selfId ? "own HUD" : "HUD of someone else")
                        : distance - radius > drawDistance ? (40, "worn, beyond the draw distance")
                        : worldObject.GeometryAssetId != Guid.Empty && worldObject.Geometry is null ? (15, "worn, no geometry") : (10, "worn")
                    : distance - radius > drawDistance ? (50, "world, beyond the draw distance")
                        : worldObject.GeometryAssetId != Guid.Empty && worldObject.Geometry is null ? (25, "world, no geometry")
                        : size < 0.01f ? (30, "world, tiny") : (20, "world");
                var faceCount = WorldVolumeMeshBuilder.TexturedFaceCount(worldObject);
                for (var face = 0; face < worldObject.FaceMaterials.Count; face++)
                {
                    var material = worldObject.FaceMaterials[face];
                    if (face >= faceCount)
                    {
                        Note(material.TextureId, "colour", 200, "a face that does not exist", worldObject, distance, size);
                        Note(material.NormalTextureId, "normal", 201, "a face that does not exist", worldObject, distance, size);
                        Note(material.SpecularTextureId, "specular", 201, "a face that does not exist", worldObject, distance, size);
                        continue;
                    }

                    var clear = material.Color.W <= 0.001f;
                    var faceRank = rank + (clear ? 5 : 0);
                    var faceReason = clear ? reason + ", invisible face" : reason;
                    Note(material.TextureId, "colour", faceRank, faceReason, worldObject, distance, size);
                    Note(material.NormalTextureId, "normal", faceRank + 1, faceReason, worldObject, distance, size);
                    Note(material.SpecularTextureId, "specular", faceRank + 1, faceReason, worldObject, distance, size);
                    Note(material.PbrMetallicRoughnessTextureId, "roughness", faceRank + 1, faceReason, worldObject, distance, size);
                    Note(material.PbrEmissiveTextureId, "emissive", faceRank + 1, faceReason, worldObject, distance, size);
                    Note(material.OcclusionTextureId, "occlusion", faceRank + 1, faceReason, worldObject, distance, size);
                }
            }

            var shapeless = scene.Objects.Where(static worldObject => worldObject.GeometryAssetId != Guid.Empty && worldObject.Geometry is null)
                .Select(worldObject => (Object: worldObject, Wearer: WornBy(worldObject, byLocalId))).ToArray();
            // The avatars drawn dressed: what of their surfaces has no texture yet
            var bare = scene.Objects.Where(static worldObject => worldObject.Shape != WorldPrimitiveShape.Avatar)
                .Select(worldObject => (Object: worldObject, Wearer: WornBy(worldObject, byLocalId)))
                .Where(entry => entry.Wearer is not null && RenderScene.DressedAvatars?.Contains(entry.Wearer.Id) != false)
                .GroupBy(static entry => entry.Wearer!.Id)
                .Select(group =>
                {
                    var wanted = new HashSet<Guid>();
                    foreach (var entry in group)
                    {
                        wanted.UnionWith(entry.Object.FaceMaterials.Take(WorldVolumeMeshBuilder.TexturedFaceCount(entry.Object))
                            .Where(static material => material.Color.W > 0)
                            .Select(static material => material.TextureId)
                            .Where(static id => id != Guid.Empty && SecondLifeAvatarTextureIds.TryGetBakedFaceIndex(id, out _) == false));
                    }

                    return new
                    {
                        avatar = group.Key,
                        distance = MathF.Round(Vector3.Distance(group.First().Wearer!.Position, eye), 1),
                        textures = wanted.Count,
                        missing = wanted.Count(id => scene.Textures.ContainsKey(id) == false),
                    };
                }).OrderBy(static entry => entry.distance).ToArray();
            return new
            {
                dressed = bare,
                particles = scene.Objects.Where(static worldObject => worldObject.Particles is not null)
                    .Select(worldObject => (Object: worldObject, Distance: MathF.Round(Vector3.Distance(RootPosition(worldObject), eye), 1)))
                    .OrderBy(static entry => entry.Distance).Take(examples * 4)
                    .Select(entry => new
                    {
                        id = entry.Object.Id,
                        distance = entry.Distance,
                        texture = entry.Object.Particles!.TextureId,
                        isHeld = scene.Textures.ContainsKey(entry.Object.Particles.TextureId),
                        system = entry.Object.Particles.ToString(),
                    }).ToArray(),
                shapeless = new
                {
                    world = shapeless.Where(static entry => entry.Wearer is null)
                        .GroupBy(entry => _worldGeometryAssets.DescribeState(entry.Object.GeometryAssetId, entry.Object.GeometryType, entry.Object.GeometryLod)
                            + $", type {entry.Object.GeometryType & 0x3F}, lod {entry.Object.GeometryLod}, {(entry.Object.AttachmentPoint != 0 ? "worn by nobody known" : entry.Object.ParentLocalId != 0 && byLocalId.ContainsKey(entry.Object.ParentLocalId) == false ? "parent missing" : "rezzed")}")
                        .ToDictionary(static state => state.Key, static state => state.Count()),
                    wearers = shapeless.Where(static entry => entry.Wearer is not null).GroupBy(static entry => entry.Wearer!.Id).Select(group => new
                    {
                        avatar = group.Key,
                        distance = MathF.Round(Vector3.Distance(group.First().Wearer!.Position, eye), 1),
                        pieces = group.Count(),
                        worn = scene.Objects.Count(worldObject => WornBy(worldObject, byLocalId)?.Id == group.Key),
                        states = group.GroupBy(entry => _worldGeometryAssets.DescribeState(entry.Object.GeometryAssetId, entry.Object.GeometryType, entry.Object.GeometryLod)
                            + $", lod {entry.Object.GeometryLod}, tries {_wornGeometryRetries.GetValueOrDefault(entry.Object.Id).Attempts}")
                            .ToDictionary(static state => state.Key, static state => state.Count()),
                    }).ToArray(),
                },
                asked = asked.Count,
                held,
                idle = idle.Count,
                drawDistance,
                reasons = idle.GroupBy(static entry => entry.Value.Reason).OrderByDescending(static group => group.Count()).Select(group => new
                {
                    reason = group.Key,
                    count = group.Count(),
                    held = group.Count(entry => pixels.ContainsKey(entry.Key)),
                    megapixels = Math.Round(group.Sum(entry => pixels.GetValueOrDefault(entry.Key)) / 1e6, 1),
                    examples = group.Take(examples).Select(entry => new
                    {
                        texture = entry.Key,
                        user = entry.Value.User?.Id,
                        shape = entry.Value.User?.Shape.ToString(),
                        distance = MathF.Round(entry.Value.Distance, 1),
                        size = entry.Value.Size.ToString("0.0000", CultureInfo.InvariantCulture),
                        faces = entry.Value.User?.FaceMaterials.Count,
                        geometryType = entry.Value.User?.GeometryType,
                    }).ToArray(),
                }).ToArray(),
            };
        }

        /// <summary>The avatar that wears an object, or null.</summary>
        private static WorldSceneObject? WornBy(WorldSceneObject worldObject, Dictionary<uint, WorldSceneObject> byLocalId)
        {
            var current = worldObject;
            for (var depth = 0; depth < 64; depth++)
            {
                if (current.Shape == WorldPrimitiveShape.Avatar)
                {
                    return current;
                }

                if (current.ParentLocalId == 0 || byLocalId.TryGetValue(current.ParentLocalId, out var parent) == false)
                {
                    return null;
                }

                current = parent;
            }

            return null;
        }
    }
}
