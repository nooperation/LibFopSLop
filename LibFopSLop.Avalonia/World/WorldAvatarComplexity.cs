using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>Estimated ARC-style render cost for one worn object.</summary>
    public sealed record WorldAttachmentComplexity(
        Guid ObjectId,
        uint LocalId,
        uint Cost,
        int Triangles,
        float SurfaceArea,
        int TextureCount);

    /// <summary>One attachment linkset: its root (attached to the avatar) and every part including the root.</summary>
    public sealed record WorldAttachmentTree(WorldSceneObject Root, IReadOnlyList<WorldSceneObject> Parts);

    /// <summary>An avatar's attachment trees and the decoded textures their faces reference.</summary>
    public sealed record WorldAttachmentCapture(
        WorldSceneObject Avatar,
        IReadOnlyList<WorldAttachmentTree> Trees,
        IReadOnlyDictionary<Guid, WorldTextureAsset> Textures);

    /// <summary>
    /// One HUD attachment's cost split as LLVOAvatar::accumulateAttachmentComplexity fills LLHUDComplexity
    /// (llvoavatar.cpp:11864-11931): object cost without textures, part count, unique texture cost and count, textures of
    /// at least 1024x1024 texels, and the textures' memory.
    /// </summary>
    public readonly record struct WorldHudComplexity(
        Guid RootId,
        byte AttachmentPoint,
        long ObjectsCost,
        int ObjectsCount,
        long TexturesCost,
        int TexturesCount,
        int LargeTexturesCount,
        long TexturesMemoryBytes);

    /// <summary>Estimated ARC-style render cost for one avatar, including its fixed body-part cost.</summary>
    public sealed record WorldAvatarComplexity(
        uint Total,
        uint BodyParts,
        int VisibleTriangles,
        float SurfaceArea,
        IReadOnlyList<WorldAttachmentComplexity> Attachments);

    /// <summary>
    /// Approximates the official avatar render cost so agents can see why an avatar is expensive and a
    /// jelly-doll limit can be implemented on top. The multipliers, additive costs and texture formula
    /// follow <c>LLVOVolume::getRenderCost</c> (llvovolume.cpp:4089-4359) and
    /// <c>LLVOVolume::getTextureCost</c> (llvovolume.cpp:4058-4083); the body-part term follows
    /// <c>LLVOAvatar::calculateBodyPartsComplexity</c> (llvoavatar.cpp:11715-11747). Our scene carries
    /// decoded geometry rather than the mesh asset's streaming-cost data, so the triangle term is the
    /// loaded geometry's triangle count (or a per-shape estimate before it loads) and the texture term
    /// uses the decoded texture dimensions. Values are indicative, not the exact ARC the grid reports.
    /// </summary>
    public static class WorldAvatarComplexityEstimator
    {
        /// <summary>200 per visible baked texture for a typical classic avatar (llvoavatar.cpp:11717).</summary>
        public const uint DefaultBodyPartsCost = 200 * 8;

        private const float MaximumAttachmentCost = 1.0e6f;

        // llvoavatar.cpp:12147-12148: red → magenta → blue → cyan → green → yellow → red.
        private static readonly Vector4[] JellySpectrum =
        [
            new(1f, 0f, 0f, 1f),
            new(1f, 0f, 1f, 1f),
            new(0f, 0f, 1f, 1f),
            new(0f, 1f, 1f, 1f),
            new(0f, 1f, 0f, 1f),
            new(1f, 1f, 0f, 1f),
            new(1f, 0f, 0f, 1f),
        ];

        /// <summary>
        /// The official jelly-doll tint (<c>LLVOAvatar::calcMutedAVColor</c>, llvoavatar.cpp:12115-12171):
        /// the first UUID byte selects a point on the seven-colour spectrum and the result is normalized
        /// and toned down to 0.28.
        /// </summary>
        public static Vector4 MutedColor(Guid avatarId)
        {
            var spectrum = avatarId.ToByteArray()[0] / 256f * (JellySpectrum.Length - 1);
            var index = Math.Clamp((int)MathF.Floor(spectrum), 0, JellySpectrum.Length - 2);
            var fraction = spectrum - index;
            var color = Vector4.Lerp(JellySpectrum[index], JellySpectrum[index + 1], Math.Clamp(fraction, 0f, 1f));
            var rgb = new Vector3(color.X, color.Y, color.Z);
            var length = rgb.Length();
            if (length > 0.0001f)
            {
                rgb /= length;
            }

            rgb *= 0.28f;
            return new Vector4(rgb.X, rgb.Y, rgb.Z, 1f);
        }

        /// <summary>
        /// Groups worn (attachment-descendant) objects by their avatar root, using the same parent-chain
        /// resolution as the /avatars inspector. The self avatar is included; callers skip it.
        /// </summary>
        public static Dictionary<Guid, List<WorldSceneObject>> CollectWornByAvatar(WorldSceneSnapshot scene)
        {
            ArgumentNullException.ThrowIfNull(scene);
            var objects = scene.Objects;
            var byLocalId = WorldSnapshotIndex.ObjectsByLocalId(scene);
            var avatarIds = new HashSet<Guid>();
            foreach (var worldObject in objects)
            {
                if (worldObject.Shape == WorldPrimitiveShape.Avatar)
                {
                    avatarIds.Add(worldObject.Id);
                }
            }

            var result = new Dictionary<Guid, List<WorldSceneObject>>();
            var owners = new Dictionary<uint, Guid>();
            foreach (var worldObject in objects)
            {
                if (avatarIds.Contains(worldObject.Id))
                {
                    continue;
                }

                var current = worldObject;
                var owner = Guid.Empty;
                var path = new List<WorldSceneObject>();
                for (var depth = 0; depth < 64; depth++)
                {
                    if (avatarIds.Contains(current.Id))
                    {
                        owner = current.Id;
                        break;
                    }

                    if (owners.TryGetValue(current.LocalId, out var known))
                    {
                        owner = known;
                        break;
                    }

                    if (current.ParentLocalId == 0
                        || byLocalId.TryGetValue(current.ParentLocalId, out current) == false)
                    {
                        owner = Guid.Empty;
                        break;
                    }

                    path.Add(current);
                }

                foreach (var entry in path)
                {
                    owners[entry.LocalId] = owner;
                }

                if (owner == Guid.Empty)
                {
                    continue;
                }

                if (result.TryGetValue(owner, out var worn) == false)
                {
                    result[owner] = worn = [];
                }

                worn.Add(worldObject);
            }

            return result;
        }

        /// <summary>HUD_OVERSIZED_TEXTURE_DATA_SIZE (llvoavatar.cpp:209).</summary>
        public const long HudOversizedTextureTexels = 1024 * 1024;

        /// <summary>The LLHUDComplexity figures for one HUD attachment tree (textures counted once per tree).</summary>
        public static WorldHudComplexity EstimateHud(WorldAttachmentTree tree, IReadOnlyDictionary<Guid, WorldTextureAsset> textures)
        {
            ArgumentNullException.ThrowIfNull(tree);
            var seenTextures = new HashSet<Guid>();
            long objectsCost = 0;
            long texturesCost = 0;
            var texturesCount = 0;
            foreach (var part in tree.Parts)
            {
                var cost = EstimateObject(part, textures, seenTextures, out _, out _, out var partTextures, out var partTextureCost);
                objectsCost += cost - Math.Min(cost, (uint)partTextureCost);
                texturesCost += partTextureCost;
                texturesCount += partTextures;
            }

            var large = 0;
            long memory = 0;
            foreach (var textureId in seenTextures)
            {
                if (textures.TryGetValue(textureId, out var texture) && texture.Width > 0 && texture.Height > 0)
                {
                    // Decoded RGBA is released after upload, so size the GL texture from its dimensions (as
                    // getTextureMemory reports the GL allocation) unless it is stored compressed.
                    memory += texture.Compressed?.ByteCount ?? (long)texture.Width * texture.Height * 4;
                    if ((long)texture.Width * texture.Height >= HudOversizedTextureTexels)
                    {
                        large++;
                    }
                }
            }

            return new WorldHudComplexity(tree.Root.Id, tree.Root.AttachmentPoint, objectsCost, tree.Parts.Count, texturesCost, texturesCount, large, memory);
        }

        public static WorldAvatarComplexity Estimate(
            IReadOnlyList<WorldSceneObject> worn,
            IReadOnlyDictionary<Guid, WorldTextureAsset> textures)
        {
            var seenTextures = new HashSet<Guid>();
            var attachments = new List<WorldAttachmentComplexity>(worn.Count);
            uint total = 0;
            var triangles = 0;
            var surfaceArea = 0f;
            foreach (var worldObject in worn)
            {
                var cost = EstimateObject(worldObject, textures, seenTextures, out var objectTriangles, out var objectSurfaceArea, out var textureCount, out _);
                total += cost;
                triangles += objectTriangles;
                surfaceArea += objectSurfaceArea;
                attachments.Add(new WorldAttachmentComplexity(
                    worldObject.Id,
                    worldObject.LocalId,
                    cost,
                    objectTriangles,
                    objectSurfaceArea,
                    textureCount));
            }

            attachments.Sort((left, right) => right.Cost.CompareTo(left.Cost));
            return new WorldAvatarComplexity(
                total + DefaultBodyPartsCost,
                DefaultBodyPartsCost,
                triangles,
                surfaceArea,
                attachments);
        }

        /// <summary>Loaded geometry triangles, or the official default estimate before the geometry arrives.</summary>
        public static int TriangleCount(WorldSceneObject worldObject)
        {
            if (worldObject.Geometry is { Indices.Length: > 0 } geometry)
            {
                return geometry.Indices.Length / 3;
            }

            return worldObject.Shape switch
            {
                WorldPrimitiveShape.Avatar => 0,
                WorldPrimitiveShape.Tree => 8,
                WorldPrimitiveShape.Grass => 2,
                // llvovolume.cpp:4481-4483: default sculpts are a constant 32x32 patch.
                _ when worldObject.Geometry?.SculptMap is not null => 31 * 2 * 31,
                _ => 384, // matches the static builder's per-prim pre-size estimate
            };
        }

        /// <summary>Bounding-box surface estimate from the prim scale, in square metres.</summary>
        public static float SurfaceArea(WorldSceneObject worldObject)
        {
            var scale = worldObject.Scale;
            var x = MathF.Abs(scale.X);
            var y = MathF.Abs(scale.Y);
            var z = MathF.Abs(scale.Z);
            return 2f * (x * y + y * z + z * x);
        }

        /// <summary>
        /// The official attachment-area estimate used by RenderAutoMuteSurfaceAreaLimit.
        /// LLViewerObject::recursiveGetScaledSurfaceArea (llviewerobject.cpp:4235-4258) sums
        /// LLVolume::getSurfaceArea() * max(scale.x, scale.y, scale.z) over the attachment and its
        /// linkset children; LLVolume::mSurfaceArea is 1 for every prim and mesh (llvolume.cpp:1969),
        /// while sculpts carry the measured unscaled map area (llvolume.cpp:3360-3368), which is
        /// reproduced here from the generated sculpt mesh.
        /// </summary>
        public static float AttachmentSurfaceArea(IReadOnlyList<WorldSceneObject> worn)
        {
            ArgumentNullException.ThrowIfNull(worn);
            var area = 0f;
            foreach (var worldObject in worn)
            {
                var scale = worldObject.Scale;
                var maximumAxis = MathF.Max(MathF.Abs(scale.X), MathF.Max(MathF.Abs(scale.Y), MathF.Abs(scale.Z)));
                var unscaledArea = worldObject.Geometry is { SculptMap: { } sculptMap }
                    ? SculptSurfaceArea(worldObject, sculptMap)
                    : 1f;
                area += unscaledArea * maximumAxis;
            }

            return area;
        }

        /// <summary>
        /// The unscaled surface area of one sculpt volume's generated mesh, mirroring
        /// LLVolume::sculptGetSurfaceArea (llvolume.cpp:3360-3368). The object transform is identity so
        /// the result is in the volume's local units, as LLVolume::mSurfaceArea is.
        /// </summary>
        public static float SculptSurfaceArea(WorldSceneObject worldObject, WorldSculptMap sculptMap, float detail = 4f)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            ArgumentNullException.ThrowIfNull(sculptMap);
            var vertices = new List<WorldVertex>();
            var indices = new List<uint>();
            WorldVolumeMeshBuilder.AddSculpt(
                vertices,
                indices,
                worldObject,
                sculptMap,
                Matrix4x4.Identity,
                firstMaterialSlot: 0,
                materialCount: 1,
                detail);
            var area = 0f;
            for (var index = 0; index + 2 < indices.Count; index += 3)
            {
                var first = vertices[(int)indices[index]].Position;
                var second = vertices[(int)indices[index + 1]].Position;
                var third = vertices[(int)indices[index + 2]].Position;
                area += 0.5f * Vector3.Cross(second - first, third - first).Length();
            }

            return area;
        }

        /// <summary>
        /// LLObjectSelection::getSelectedObjectRenderCost (llselectmgr.cpp:8200-8260): the summed volume render cost of the
        /// given parts, with textures shared across them counted once.
        /// </summary>
        public static uint EstimateObjects(IReadOnlyList<WorldSceneObject> parts, IReadOnlyDictionary<Guid, WorldTextureAsset> textures)
        {
            var seenTextures = new HashSet<Guid>();
            uint total = 0;
            foreach (var part in parts)
            {
                total += EstimateObject(part, textures, seenTextures, out _, out _, out _, out _);
            }

            return total;
        }

        private static uint EstimateObject(
            WorldSceneObject worldObject,
            IReadOnlyDictionary<Guid, WorldTextureAsset> textures,
            HashSet<Guid> seenTextures,
            out int triangles,
            out float surfaceArea,
            out int textureCount,
            out int textureCostTotal)
        {
            triangles = TriangleCount(worldObject);
            surfaceArea = SurfaceArea(worldObject);
            var cost = MathF.Max(triangles * 5f, 2f);
            var alpha = false;
            var glow = false;
            var bump = false;
            var shiny = false;
            var animatedTexture = false;
            var invisible = false;
            var textureCost = 0;
            textureCount = 0;
            foreach (var material in worldObject.FaceMaterials)
            {
                if (material.WaterExclusion)
                {
                    invisible = true;
                }

                if (material.AlphaMode == WorldAlphaMode.Blend)
                {
                    alpha = true;
                }

                if (material.Glow > 0f)
                {
                    glow = true;
                }

                if (material.Bump > 0 || material.NormalTextureId != Guid.Empty)
                {
                    bump = true;
                }

                if (material.Shiny > 0 || material.SpecularTextureId != Guid.Empty || material.LegacyMaterialId != Guid.Empty)
                {
                    shiny = true;
                }

                if (material.TextureAnimation is not null)
                {
                    animatedTexture = true;
                }

                if (material.TextureId != Guid.Empty && seenTextures.Add(material.TextureId))
                {
                    textureCost += TextureCost(material.TextureId, textures);
                    textureCount++;
                }

                // Bump/specular/emissive/occlusion maps are unique textures too (official texture set).
                AddExtraTexture(material.NormalTextureId, textures, seenTextures, ref textureCost, ref textureCount);
                AddExtraTexture(material.SpecularTextureId, textures, seenTextures, ref textureCost, ref textureCount);
                AddExtraTexture(material.PbrMetallicRoughnessTextureId, textures, seenTextures, ref textureCost, ref textureCount);
                AddExtraTexture(material.PbrEmissiveTextureId, textures, seenTextures, ref textureCost, ref textureCount);
                AddExtraTexture(material.OcclusionTextureId, textures, seenTextures, ref textureCost, ref textureCount);
            }

            // llvovolume.cpp:4108-4125 multipliers.
            if (animatedTexture)
            {
                cost *= 4f;
            }

            if (alpha)
            {
                cost *= 4f;
            }

            if (invisible)
            {
                cost *= 1.2f;
            }

            if (glow)
            {
                cost *= 1.5f;
            }

            if (bump)
            {
                cost *= 1.25f;
            }

            if (shiny)
            {
                cost *= 1.6f;
            }

            if (worldObject.Flexible is not null)
            {
                cost *= 5f;
            }

            if (worldObject.Geometry?.Skin is not null)
            {
                cost *= 1.2f;
            }

            if (worldObject.Particles is { } particles)
            {
                cost += ParticleCost(particles);
            }

            if (worldObject.Light is not null)
            {
                cost += 500f; // ARC_LIGHT_COST
            }

            textureCostTotal = textureCost;
            cost += textureCost;
            // llvoavatar.cpp:11852-11853 clamps each attachment before summing.
            return (uint)Math.Clamp(cost, 0f, MaximumAttachmentCost);
        }

        private static void AddExtraTexture(
            Guid textureId,
            IReadOnlyDictionary<Guid, WorldTextureAsset> textures,
            HashSet<Guid> seenTextures,
            ref int textureCost,
            ref int textureCount)
        {
            if (textureId != Guid.Empty && seenTextures.Add(textureId))
            {
                textureCost += TextureCost(textureId, textures);
                textureCount++;
            }
        }

        private static int TextureCost(Guid textureId, IReadOnlyDictionary<Guid, WorldTextureAsset> textures)
        {
            if (textures.TryGetValue(textureId, out var texture) && texture.Width > 0 && texture.Height > 0)
            {
                return 256 + 16 * (texture.Height / 128 + texture.Width / 128);
            }

            // Unknown or not yet loaded: assume a 128 px pair.
            return 256 + 16 * 2;
        }

        private static float ParticleCost(WorldParticleSystem particleSystem)
        {
            var age = particleSystem.Particle.MaxAge > 0f ? particleSystem.Particle.MaxAge : particleSystem.MaxAge;
            var rate = MathF.Max(particleSystem.BurstRate, 0.001f);
            var count = MathF.Min(particleSystem.BurstPartCount * MathF.Ceiling(age / rate), 2048f);
            var size = (MathF.Max(particleSystem.Particle.StartScale.X, particleSystem.Particle.EndScale.X)
                + MathF.Max(particleSystem.Particle.StartScale.Y, particleSystem.Particle.EndScale.Y)) * 0.5f;
            return count * size; // ARC_PARTICLE_COST is 1
        }
    }
}
