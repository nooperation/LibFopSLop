using System.Numerics;
using System.Runtime.CompilerServices;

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

        /// <summary>The shader's origin-pivoted transform: uv' = (rotation * uv) * scale + offset.</summary>
        public Vector2 Apply(Vector2 coordinates)
        {
            var cosine = MathF.Cos(Rotation);
            var sine = MathF.Sin(Rotation);
            var rotated = new Vector2(
                coordinates.X * cosine - coordinates.Y * sine,
                coordinates.X * sine + coordinates.Y * cosine);
            return rotated * Scale + Offset;
        }

        /// <summary>
        /// The KHR_texture_transform form the official shader uses for glTF/PBR transforms
        /// (textureUtilV.glsl khr_texture_transform: offset * rotation * scale, whose rotation matrix
        /// turns by -rotation): uv' = offset + R(-rotation) * (scale * uv). Coordinates are in glTF's
        /// top-left UV space.
        /// </summary>
        public Vector2 ApplyGltf(Vector2 coordinates)
        {
            var cosine = MathF.Cos(Rotation);
            var sine = MathF.Sin(Rotation);
            var scaled = coordinates * Scale;
            return new Vector2(
                (scaled.X * cosine) + (scaled.Y * sine),
                (-scaled.X * sine) + (scaled.Y * cosine)) + Offset;
        }
    }

    /// <summary>
    /// LLTextureAnim's 16-byte texture-animation block: a frame grid scrolled, scaled or rotated at a
    /// fixed rate. The face is -1 when the animation covers every face of the prim.
    /// </summary>
    public sealed record WorldTextureAnimation(
        byte Mode,
        sbyte Face,
        byte SizeX,
        byte SizeY,
        float Start,
        float Length,
        float Rate)
    {
        public const byte On = 0x01;
        public const byte Loop = 0x02;
        public const byte Reverse = 0x04;
        public const byte PingPong = 0x08;
        public const byte Smooth = 0x10;
        public const byte Rotate = 0x20;
        public const byte Scale = 0x40;

        public bool AppliesTo(int face)
        {
            return Face < 0 || Face == face;
        }

        /// <summary>
        /// Animates a legacy texture-entry transform in place: LLViewerTextureAnim::animateTextures
        /// replaces translation+scale normally, or the scale or rotation channel in those modes.
        /// </summary>
        public WorldTextureTransform Animate(WorldTextureTransform transform, float time)
        {
            if ((Mode & On) == 0 || float.IsFinite(time) == false)
            {
                return transform;
            }

            var frame = ComputeFrame(time);
            if ((Mode & Rotate) != 0)
            {
                return transform with { Rotation = frame };
            }
            if ((Mode & Scale) != 0)
            {
                return transform with { Scale = new Vector2(frame, frame) };
            }

            if (SizeX == 0 || SizeY == 0)
            {
                return new WorldTextureTransform(
                    Vector2.One,
                    new Vector2((-0.5f + 0.5f) + frame, 0),
                    transform.Rotation);
            }

            var scale = new Vector2(1f / SizeX, 1f / SizeY);
            var xFrame = frame % SizeX;
            var yFrame = (int)(frame / SizeX);
            return new WorldTextureTransform(
                scale,
                new Vector2(
                    (-0.5f + 0.5f * scale.X) + xFrame * scale.X,
                    (0.5f - 0.5f * scale.Y) - yFrame * scale.Y),
                transform.Rotation);
        }

        /// <summary>The frame counter produced by LLViewerTextureAnim::animateTextures.</summary>
        public float ComputeFrame(float time)
        {
            var frameCount = Length != 0 ? Length : MathF.Max(1, SizeX * SizeY);
            var fullLength = frameCount;
            if ((Mode & PingPong) != 0)
            {
                fullLength = (Mode & Smooth) != 0
                    ? 2f * frameCount
                    : (Mode & Loop) != 0
                        ? MathF.Max(1, 2f * frameCount - 2f)
                        : MathF.Max(1, 2f * frameCount - 1f);
            }

            var frame = time * Rate;
            if ((Mode & Loop) != 0)
            {
                frame %= fullLength;
                if (frame < 0)
                {
                    frame += fullLength;
                }
            }
            else
            {
                frame = MathF.Min(fullLength - 1f, frame);
            }

            if ((Mode & Smooth) == 0)
            {
                frame = MathF.Floor(frame + 0.01f);
                frame = MathF.Min(fullLength - 1f, frame);
            }

            if ((Mode & PingPong) != 0 && frame >= frameCount)
            {
                frame = (Mode & Smooth) != 0
                    ? frameCount - (frame - frameCount)
                    : (frameCount - 1.99f) - (frame - frameCount);
            }

            if ((Mode & Reverse) != 0)
            {
                frame = (Mode & Smooth) != 0
                    ? frameCount - frame
                    : (frameCount - 0.99f) - frame;
            }

            frame += Start;
            return (Mode & Smooth) == 0
                ? MathF.Round(frame, MidpointRounding.AwayFromZero)
                : frame;
        }
    }

    /// <summary>
    /// Canonical instances of <see cref="WorldSurfaceMaterial"/>. A TextureEntry decodes to 45 faces per
    /// object and most are value-equal, within the object and across the region; a Lusk heap dump held
    /// 2.09 million records (870 MB) for ~16,000 objects, counting the per-record alpha and baked-transform
    /// variants. Sharing one instance per distinct value also lets the reference-keyed variant caches and
    /// batch merges hit.
    /// </summary>
    public static class WorldSurfaceMaterialInterner
    {
        // Losing the table only loses sharing, so a session that has seen this many distinct materials
        // starts over rather than pinning every material of every region visited.
        private const int MaximumEntries = 131072;

        private static readonly Lock s_gate = new();
        private static readonly Dictionary<WorldSurfaceMaterial, WorldSurfaceMaterial> s_table = new();
        private static long s_hits;
        private static long s_misses;
        private static long s_resets;

        public static long Hits => Interlocked.Read(ref s_hits);

        public static long Misses => Interlocked.Read(ref s_misses);

        public static long Resets => Interlocked.Read(ref s_resets);

        public static int Count
        {
            get
            {
                lock (s_gate)
                {
                    return s_table.Count;
                }
            }
        }

        /// <summary>Starts over. Only sharing is lost, and without a scene nothing is left to share with.</summary>
        public static void Reset()
        {
            lock (s_gate)
            {
                if (s_table.Count > 0)
                {
                    s_table.Clear();
                    s_table.TrimExcess();
                    s_resets++;
                }
            }
        }

        public static WorldSurfaceMaterial Intern(WorldSurfaceMaterial material)
        {
            ArgumentNullException.ThrowIfNull(material);
            lock (s_gate)
            {
                return InternLocked(material);
            }
        }

        /// <summary>Replaces every element with its canonical instance.</summary>
        public static void InternInPlace(WorldSurfaceMaterial[] materials)
        {
            ArgumentNullException.ThrowIfNull(materials);
            lock (s_gate)
            {
                WorldSurfaceMaterial? previousSource = null;
                WorldSurfaceMaterial? previousCanonical = null;
                for (var index = 0; index < materials.Length; index++)
                {
                    var material = materials[index];
                    if (material is null)
                    {
                        continue;
                    }

                    // Runs of identical faces (the TextureEntry default) skip the table lookup.
                    if (previousSource is not null
                        && (ReferenceEquals(material, previousSource) || ReferenceEquals(material, previousCanonical)))
                    {
                        materials[index] = previousCanonical!;
                        continue;
                    }

                    previousSource = material;
                    previousCanonical = InternLocked(material);
                    materials[index] = previousCanonical;
                }
            }
        }

        /// <summary>
        /// The faces after a change, as shared instances. Most faces of an object are one instance, so a run of it is changed once;
        /// <paramref name="isOwn"/> names the faces whose change is their own.
        /// </summary>
        public static WorldSurfaceMaterial[] Map(
            IReadOnlyList<WorldSurfaceMaterial> materials,
            Func<WorldSurfaceMaterial, int, WorldSurfaceMaterial> change,
            Func<int, bool>? isOwn = null)
        {
            ArgumentNullException.ThrowIfNull(materials);
            ArgumentNullException.ThrowIfNull(change);
            var changed = new WorldSurfaceMaterial[materials.Count];
            WorldSurfaceMaterial? previousSource = null;
            WorldSurfaceMaterial? previousChanged = null;
            for (var face = 0; face < changed.Length; face++)
            {
                var source = materials[face];
                if (isOwn?.Invoke(face) == true)
                {
                    changed[face] = change(source, face);
                    continue;
                }

                if (previousChanged is null || ReferenceEquals(source, previousSource) == false)
                {
                    previousSource = source;
                    previousChanged = change(source, face);
                }

                changed[face] = previousChanged;
            }

            InternInPlace(changed);
            return changed;
        }

        private static WorldSurfaceMaterial InternLocked(WorldSurfaceMaterial material)
        {
            if (s_table.TryGetValue(material, out var canonical) == true)
            {
                s_hits++;
                return canonical;
            }

            if (s_table.Count >= MaximumEntries)
            {
                s_table.Clear();
                s_resets++;
            }

            s_table[material] = material;
            s_misses++;
            return material;
        }
    }

    public sealed record WorldSurfaceMaterial
    {
        private static readonly WorldSurfaceMaterial s_plain = new();

        /// <summary>Gives every face without a material the plain one.</summary>
        internal static void FillGaps(WorldSurfaceMaterial?[] materials)
        {
            for (var index = 0; index < materials.Length; index++)
            {
                materials[index] ??= s_plain;
            }
        }

        public Guid TextureId { get; init; }

        public Vector4 Color { get; init; } = Vector4.One;

        public Vector2 TextureScale { get; init; } = Vector2.One;

        public Vector2 TextureOffset { get; init; }

        public float TextureRotation { get; init; }

        /// <summary>
        /// True for a legacy texture-entry transform, which the viewer pivots on the texture centre
        /// and rotates before scaling. glTF uses origin-pivoted KHR_texture_transform semantics.
        /// </summary>
        public bool UsesCenteredTextureTransform { get; init; } = true;

        /// <summary>
        /// SL textures use OpenGL's bottom-left UV origin while decoded texture rows arrive top-down;
        /// the shader flips V for them. glTF textures use a top-left origin and must not be flipped.
        /// </summary>
        public bool FlipTextureV { get; init; } = true;

        /// <summary>Convert the renderer's SL UVs to glTF's top-left origin before applying KHR transforms.</summary>
        public bool FlipTextureInputV { get; init; }

        public bool AutoDetectAlpha { get; init; } = true;

        public bool ColorFactorsAreLinear { get; init; }

        public bool PlanarMapping { get; init; }

        /// <summary>
        /// True for an invisiprim face (the IMG_INVISIBLE texture sentinel, also used as a legacy water
        /// exclusion surface). The face is not drawn; the renderer may later use it to mask water.
        /// </summary>
        public bool WaterExclusion { get; init; }

        /// <summary>
        /// The prim's TextureAnim block on the faces it targets. Legacy faces fold it into the base
        /// transform; PBR faces apply it to the surface UV before every glTF transform
        /// (textureUtilV.glsl texture_transform, sl_animation_transform first).
        /// </summary>
        public WorldTextureAnimation? TextureAnimation { get; init; }

        /// <summary>
        /// True on every face of a prim that has a texture animation, targeted or not. With a legacy
        /// material the normal and specular maps then use the diffuse transform (llface.cpp tex_anim:
        /// "override specular and normal map tex coords with diffuse texcoords").
        /// </summary>
        public bool PrimTextureAnimated { get; init; }

        /// <summary>
        /// The TextureEntry repeat/offset/rotation (raw, not centred) kept on a PBR face, whose own
        /// transform fields hold the glTF base-colour transform. LLVOVolume::animateTextures takes
        /// the channels the animation does not drive from it.
        /// </summary>
        public WorldTextureTransform? TextureEntryTransform { get; init; }

        public int TextureCoordinateSet { get; init; }

        /// <summary>
        /// True when the base texture transform was baked into UV0 at build time. UV1 then carries
        /// the authored surface coordinate, which picking reports as llDetectedTouchST; UV0 is the
        /// texture-space coordinate (llDetectedTouchUV). This lets model-space faces that differ only
        /// by their texture scale/offset share one draw batch.
        /// </summary>
        public bool TextureTransformBaked { get; init; }

        public bool Fullbright { get; init; }

        /// <summary>
        /// Legacy LLMaterial DIFFUSE_ALPHA_MODE_EMISSIVE (3): the face is opaque and the diffuse
        /// texture alpha is an emissive mask, <c>emissive = max(diffuse.a, fullbright)</c>
        /// (materialF.glsl getEmissive), mixing the lit colour toward the unlit diffuse.
        /// </summary>
        public bool EmissiveMask { get; init; }

        public float Glow { get; init; }

        public byte Shiny { get; init; }

        public byte Bump { get; init; }

        public Guid LegacyMaterialId { get; init; }

        public Guid PbrMaterialId { get; init; }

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

        /// <summary>
        /// Legacy LLMaterial specular exponent as glossiness (SpecularLightExponent / 255), the value the
        /// official shader takes from specular_color.a and multiplies by the normal map's alpha
        /// (materialF.glsl:307-308). Zero for non-legacy materials.
        /// </summary>
        public float SpecularGlossiness { get; init; }

        /// <summary>
        /// Legacy LLMaterial environment-map intensity (EnvironmentIntensity / 255), multiplied by the
        /// specular map's alpha for the environment reflection (llvovolume.cpp:5583).
        /// </summary>
        public float EnvironmentIntensity { get; init; }

        public float Metallic { get; init; }

        public float Roughness { get; init; } = 1;

        public Vector3 EmissiveColor { get; init; }

        public WorldAlphaMode AlphaMode { get; init; }

        public float AlphaCutoff { get; init; } = 0.5f;

        public bool DoubleSided { get; init; }

        /// <summary>
        /// Classic hair/skirt material: drawn with LLViewerJoint's transparent sequence (three passes
        /// above 64x64 px, inside/outside culling below) instead of one blended pass.
        /// </summary>
        public bool AvatarTransparent { get; init; }

        public bool IsUnlit { get; init; }

        /// <summary>Marks the region water plane so the shared shader can apply ripple normals and Fresnel reflections.</summary>
        public bool IsWater { get; init; }

        // Per-instance cache of derived values. The record's generated GetHashCode visits ~55 fields (about
        // 0.3-1 us), and static packing used to hash every face material three times per tessellated object:
        // 1.7 s of a 2.7 s London City pack total. The slot compares equal and hashes to 0, so record equality
        // and GetHashCode are unaffected. A `with` clone copies the slot, but its Owner is the source record,
        // so the clone computes its own values instead of reusing stale ones.
        private DerivedSlot _derived;

        /// <summary>Same value as <see cref="GetHashCode"/>, computed once per instance.</summary>
        public int CachedHashCode => GetDerived().Hash;

        /// <summary>
        /// The hashes static packing records per face material (CachedHashCode of this material and of its
        /// auto alpha blend and mask variants), computed once per instance.
        /// </summary>
        internal (int Hash, int BlendHash, int MaskHash) StaticPackHashes
        {
            get
            {
                var derived = GetDerived();
                var pack = Volatile.Read(ref derived.Pack);
                if (pack is null)
                {
                    var hash = derived.Hash;
                    // Static cells hold no rigged or HUD faces (animesh and worn meshes build elsewhere), so the
                    // face-side gates are the whole canRenderAsMask test there.
                    pack = new PackHashes(
                        AutoDetectAlpha && AlphaMode == WorldAlphaMode.Opaque ? WithAutoAlphaBlend().CachedHashCode : hash,
                        CanAutoAlphaMask ? WithAutoAlphaMask().CachedHashCode : hash);
                    Volatile.Write(ref derived.Pack, pack);
                }

                return (derived.Hash, pack.BlendHash, pack.MaskHash);
            }
        }

        private Derived GetDerived()
        {
            var derived = Volatile.Read(ref _derived.Value);
            if (derived is not null && ReferenceEquals(derived.Owner, this))
            {
                return derived;
            }

            // Racing threads compute the same value; whichever write lands is correct.
            derived = new Derived(this, GetHashCode());
            Volatile.Write(ref _derived.Value, derived);
            return derived;
        }

        private sealed class Derived(WorldSurfaceMaterial owner, int hash)
        {
            public readonly WorldSurfaceMaterial Owner = owner;
            public readonly int Hash = hash;
            public PackHashes? Pack;
        }

        private sealed class PackHashes(int blendHash, int maskHash)
        {
            public readonly int BlendHash = blendHash;
            public readonly int MaskHash = maskHash;
        }

        private struct DerivedSlot : IEquatable<DerivedSlot>
        {
            public Derived? Value;

            public readonly bool Equals(DerivedSlot other) => true;

            public override readonly bool Equals(object? obj) => obj is DerivedSlot;

            public override readonly int GetHashCode() => 0;
        }

        /// <summary>Dictionary comparer for shared (interned or variant-cached) materials: hashes once per instance.</summary>
        public sealed class CachedHashComparer : IEqualityComparer<WorldSurfaceMaterial>
        {
            public static readonly CachedHashComparer Instance = new();

            public bool Equals(WorldSurfaceMaterial? x, WorldSurfaceMaterial? y) => ReferenceEquals(x, y) || (x is not null && x.Equals(y));

            public int GetHashCode(WorldSurfaceMaterial obj) => obj.CachedHashCode;
        }

        public bool UsesUnsupportedBumpPlaceholder => Bump != 0 && NormalTextureId == Guid.Empty;

        /// <summary>The viewer's default prim texture (IMG_PLYWOOD), also the TextureEntry default.</summary>
        public static Guid DefaultTextureId { get; } = new("89556747-24cb-43ed-920b-47caed15465f");

        /// <summary>
        /// The face material used when a TextureEntry cannot be decoded: plain white with the default
        /// texture, never a tint derived from the prim's physics material (G25).
        /// </summary>
        public static WorldSurfaceMaterial TextureEntryDecodeFallback { get; } = new()
        {
            TextureId = DefaultTextureId,
            Color = Vector4.One,
        };

        /// <summary>
        /// True for a face the official viewer leaves out of every render pool: an alpha-blended face
        /// with zero alpha and zero glow (LLVOVolume::rebuildGeom, llvovolume.cpp ~5990: "only treat as
        /// alpha in the pipeline if &lt; 100% transparent"). It stays pickable and is drawn only by the
        /// Highlight Transparent overlay (LLDrawPoolAlpha::sShowDebugAlpha). Mask faces go to the
        /// simple pool officially, so they are not included; neither are water or invisiprim faces.
        /// Opaque faces (including opaque PBR with base-colour alpha 0) ignore alpha and are drawn.
        /// </summary>
        public bool IsFullyTransparent => Color.W <= 0f
            && Glow <= 0f
            && AlphaMode == WorldAlphaMode.Blend
            && IsWater == false
            && WaterExclusion == false;

        /// <summary>
        /// The viewer's built-in fully transparent texture (IMG_TRANSPARENT, indra_constants.cpp:66). The official
        /// viewer never fetches it: it is the local file transparent.j2c (llviewertexturelist.cpp:172-174), so every
        /// texel has alpha 0 by definition. Mesh bodies and clothing put it on the sections they hide.
        /// </summary>
        public static Guid TransparentTextureId { get; } = new("8dcd4a48-2d37-4909-9f78-f7a9eb4ef903");

        /// <summary>
        /// True for a face whose draw can write nothing: <see cref="IsFullyTransparent"/>, or a glow-0 face textured
        /// with <see cref="TransparentTextureId"/> that is blended (every fragment is under MINIMUM_ALPHA and is
        /// discarded, lldrawpoolalpha.cpp:64,131), alpha-tested with a cutoff above zero, or still waiting for the
        /// texture's alpha to be detected. The official viewer submits these draws and they produce no fragments;
        /// skipping them is output-identical (AR10: 51 of 567 scene draws in a Bonifacio crowd, and they sat between
        /// textured neighbours, so they also caused 55 of 212 texture changes). An opaque face with the texture
        /// (alpha mode none) shows its colour and is drawn.
        /// </summary>
        public bool IsNeverDrawn => IsFullyTransparent
            || (TextureId == TransparentTextureId
                && Glow <= 0f
                && IsWater == false
                && WaterExclusion == false
                && (AlphaMode == WorldAlphaMode.Blend
                    || (AlphaMode == WorldAlphaMode.Mask && AlphaCutoff > 0f)
                    || (AlphaMode == WorldAlphaMode.Opaque && AutoDetectAlpha == true)));

        public bool UsesUnsupportedPbrEmissiveTexturePlaceholder => PbrEmissiveTextureId != Guid.Empty;

        /// <summary>
        /// Texture entry rotations travel as a signed 16-bit fraction of a full turn
        /// (llprimitive.cpp packs mRotation / 2pi with TEXTURE_ROTATION_PACK_FACTOR 0x8000).
        /// </summary>
        public static float DecodeTextureEntryRotation(short packedRotation)
        {
            return packedRotation * MathF.Tau / 0x8000;
        }

        /// <summary>The texture transform in the shader's origin-pivoted, counter-clockwise form.</summary>
        public WorldTextureTransform GetShaderTextureTransform()
        {
            return UsesCenteredTextureTransform
                ? CenterLegacyTextureTransform(TextureScale, TextureOffset, TextureRotation)
                : new WorldTextureTransform(TextureScale, TextureOffset, TextureRotation);
        }

        /// <summary>
        /// The viewer's LLFace::surfaceToTexture: maps a face's surface coordinate (the interpolated
        /// mesh UV, origin bottom-left, which is also llDetectedTouchST) to the texture-space coordinate
        /// llDetectedTouchUV reports, applying this face's texture transform.
        /// </summary>
        public Vector2 SurfaceToTexture(Vector2 surfaceCoordinate)
        {
            var transform = GetShaderTextureTransform();
            if (FlipTextureInputV == false)
            {
                return ApplyTransform(transform, surfaceCoordinate);
            }

            // glTF/KHR transforms are authored in the asset's top-left UV space. The shader flips the
            // SL surface coordinate into that space before applying the transform; convert the result
            // back to the bottom-left texture space that llDetectedTouchUV uses (texture_transform).
            var gltf = ApplyTransform(transform, new Vector2(surfaceCoordinate.X, 1 - surfaceCoordinate.Y));
            return new Vector2(gltf.X, 1 - gltf.Y);
        }

        // Legacy texture-entry transforms use the centred legacy form; glTF/PBR transforms use
        // KHR_texture_transform (G24).
        private Vector2 ApplyTransform(WorldTextureTransform transform, Vector2 coordinates)
        {
            return UsesCenteredTextureTransform
                ? transform.Apply(coordinates)
                : transform.ApplyGltf(coordinates);
        }

        /// <summary>
        /// The texture-animation matrix of a PBR face (texture_matrix0) in the shader's legacy
        /// rotate-then-scale form, applied to the SL surface UV before the glTF transforms; false when
        /// the face is legacy (its base transform already carries the animation) or not animated.
        /// </summary>
        public bool TryGetPbrTextureAnimationTransform(float animationTime, out WorldTextureTransform transform)
        {
            if (UsesCenteredTextureTransform == true
                || TextureAnimation is not { } animation
                || (animation.Mode & WorldTextureAnimation.On) == 0)
            {
                transform = WorldTextureTransform.Identity;
                return false;
            }

            var animated = animation.Animate(TextureEntryTransform ?? WorldTextureTransform.Identity, animationTime);
            transform = CenterLegacyTextureTransform(animated.Scale, animated.Offset, animated.Rotation);
            return true;
        }

        /// <summary>
        /// True when a legacy material's normal and specular maps must follow the diffuse transform
        /// because the prim has a texture animation (llface.cpp:1660-1664, materialV.glsl:91-98).
        /// </summary>
        public bool MapsFollowBaseTransform => UsesCenteredTextureTransform
            && LegacyMaterialId != Guid.Empty
            && (PrimTextureAnimated || TextureAnimation is not null);

        /// <summary>Like <see cref="GetShaderTextureTransform()"/> with the prim's texture animation applied.</summary>
        public WorldTextureTransform GetShaderTextureTransform(float animationTime)
        {
            if (UsesCenteredTextureTransform == false || TextureAnimation is not { } animation)
            {
                return GetShaderTextureTransform();
            }

            var animated = animation.Animate(
                new WorldTextureTransform(TextureScale, TextureOffset, TextureRotation),
                animationTime);
            return CenterLegacyTextureTransform(animated.Scale, animated.Offset, animated.Rotation);
        }

        /// <summary>
        /// Converts LLTextureEntry's centred, clockwise transform into the shader's origin-pivoted
        /// form: uv' = (R(-rotation) * uv) * scale + offset'.
        /// </summary>
        public static WorldTextureTransform CenterLegacyTextureTransform(
            Vector2 scale,
            Vector2 offset,
            float rotation)
        {
            var shaderRotation = -rotation;
            var cosine = MathF.Cos(shaderRotation);
            var sine = MathF.Sin(shaderRotation);
            var rotatedPivot = new Vector2(cosine - sine, sine + cosine) * 0.5f * scale;
            return new WorldTextureTransform(
                scale,
                offset + new Vector2(0.5f) - rotatedPivot,
                shaderRotation);
        }

        // Materials are shared immutable records; resolving auto-detected alpha used to allocate a
        // fresh Blend copy for every face of every object on every dynamic-mesh rebuild (5,400 copies
        // ~2 MB per build in a crowd). Cache the variant per source record; the weak key lets replaced
        // materials collect normally.
        private static readonly ConditionalWeakTable<WorldSurfaceMaterial, WorldSurfaceMaterial> s_autoAlphaBlends = new();

        private static readonly ConditionalWeakTable<WorldSurfaceMaterial, WorldSurfaceMaterial> s_bakedLegacyTransforms = new();

        /// <summary>
        /// Returns the shared material variant that has its legacy surface-level transform folded
        /// into vertex UVs (scale/offset/rotation reset, <see cref="TextureTransformBaked"/> set).
        /// The unbaked source face material is stable across rebuilds, so caching the variant per
        /// source record avoids cloning a large material record per face per build.
        /// </summary>
        public WorldSurfaceMaterial WithBakedLegacyTextureTransform()
        {
            return s_bakedLegacyTransforms.GetValue(
                this,
                static material => material with
                {
                    TextureScale = Vector2.One,
                    TextureOffset = Vector2.Zero,
                    TextureRotation = 0f,
                    TextureTransformBaked = true,
                });
        }

        private static readonly ConditionalWeakTable<WorldSurfaceMaterial, WorldSurfaceMaterial> s_withoutBaseTexture = new();

        /// <summary>This material with no base texture: the static layer-merge key (cached per source record).</summary>
        public WorldSurfaceMaterial WithoutBaseTexture()
        {
            return s_withoutBaseTexture.GetValue(this, static material => material with { TextureId = Guid.Empty });
        }

        private static readonly ConditionalWeakTable<WorldSurfaceMaterial, WorldSurfaceMaterial> s_bakedTints = new();

        /// <summary>
        /// The shared variant whose RGB tint was moved into static-cell vertex colours (white RGB, alpha kept).
        /// Cached per source record like the other baked variants.
        /// </summary>
        public WorldSurfaceMaterial WithBakedTint()
        {
            return s_bakedTints.GetValue(this, static material => material with { Color = material.Color with { X = 1f, Y = 1f, Z = 1f } });
        }

        private static readonly ConditionalWeakTable<WorldSurfaceMaterial, WorldSurfaceMaterial> s_autoAlphaMasks = new();

        /// <summary>The official alpha-mask pass cutoff for legacy faces without a material (llvovolume.cpp).</summary>
        public const float AutoAlphaMaskCutoff = 0.33f;

        /// <summary>
        /// LLFace::canRenderAsMask's face-side gates (RenderAutoMaskAlphaDeferred/NonDeferred default on):
        /// an auto-detected legacy face with full face alpha, no glow, no PBR override and no legacy
        /// material may render alpha-tested when its texture is a 1-bit mask. Callers add the context
        /// gates the material cannot see: never rigged faces and never HUD attachments.
        /// </summary>
        public bool CanAutoAlphaMask => AutoDetectAlpha
            && AlphaMode == WorldAlphaMode.Opaque
            && Color.W == 1f
            && Glow == 0f
            && PbrMaterialId == Guid.Empty
            && LegacyMaterialId == Guid.Empty;

        /// <summary>The shared Blend variant used when an auto-detected texture carries alpha.</summary>
        public WorldSurfaceMaterial WithAutoAlphaBlend()
        {
            return s_autoAlphaBlends.GetValue(this, static material => material with { AlphaMode = WorldAlphaMode.Blend });
        }

        /// <summary>The shared alpha-tested variant used when the texture alpha is a 1-bit mask.</summary>
        public WorldSurfaceMaterial WithAutoAlphaMask()
        {
            return s_autoAlphaMasks.GetValue(
                this,
                static material => material with { AlphaMode = WorldAlphaMode.Mask, AlphaCutoff = AutoAlphaMaskCutoff });
        }

        public WorldSurfaceMaterial ResolveTextureAlpha(IReadOnlyDictionary<Guid, WorldTextureAsset> textures, bool allowAutoMask = false)
        {
            if (AutoDetectAlpha == false || AlphaMode != WorldAlphaMode.Opaque)
            {
                return this;
            }

            return ResolveTextureAlpha(textures.TryGetValue(TextureId, out var texture) ? texture : null, allowAutoMask);
        }

        /// <summary>
        /// Resolves auto-detected alpha from one live texture, without copying the scene texture dictionary:
        /// opaque textures keep the material, 1-bit masks become alpha-tested when
        /// <paramref name="allowAutoMask"/> and <see cref="CanAutoAlphaMask"/> allow it, otherwise Blend.
        /// </summary>
        public WorldSurfaceMaterial ResolveTextureAlpha(WorldTextureAsset? texture, bool allowAutoMask = false)
        {
            if (AutoDetectAlpha == false || AlphaMode != WorldAlphaMode.Opaque || texture is not { HasAlpha: true })
            {
                return this;
            }

            return allowAutoMask && CanAutoAlphaMask && WorldAlphaCutout.DrawsAsMask(texture)
                ? WithAutoAlphaMask()
                : WithAutoAlphaBlend();
        }
    }

    /// <summary>A scripted local point light; the colour already includes the scripted intensity.</summary>
    public sealed record WorldLocalLight(Vector3 Color, float Radius, float Cutoff, float Falloff);

    /// <summary>Scripted projector parameters: fov and focus in radians, plus ambient contribution.</summary>
    public sealed record WorldLightImageParameters(Guid TextureId, Vector3 Parameters);

    /// <summary>A scripted spotlight in render coordinates; the beam points along <see cref="Direction"/>.</summary>
    public readonly record struct WorldSpotLight(
        Vector3 Position,
        Vector3 Color,
        Vector3 Direction,
        Guid TextureId,
        Matrix4x4 ProjectorMatrix,
        Matrix4x4 ViewProjectionMatrix,
        float Radius,
        float Cutoff,
        float Falloff,
        float CosineOuter,
        float Focus,
        float Ambiance,
        float ProjectorRange = 0f)
    {
        /// <summary>Source object id: keys the per-frame selection and its fade (pipeline.cpp calcNearbyLights).</summary>
        public Guid ObjectId { get; init; }

        /// <summary>True for a light on a moving object (calc_light_dist gives ACTIVE drawables priority).</summary>
        public bool IsMoving { get; init; }

        /// <summary>True when the source prim is itself an attachment (see <see cref="WorldPointLight.IsAttachment"/>).</summary>
        public bool IsAttachment { get; init; }
    }

    /// <summary>Scripted reflection-probe parameters; flags are box 0x1, dynamic 0x2 and mirror 0x4.</summary>
    public sealed record WorldReflectionProbeParameters(float Ambiance, float ClipDistance, byte Flags);

    /// <summary>A nearby reflection probe in render coordinates with its scripted influence parameters.</summary>
    public readonly record struct WorldReflectionProbe(
        Vector3 Position,
        float Ambiance,
        float ClipDistance,
        byte Flags,
        Vector3 AxisX,
        Vector3 AxisY,
        Vector3 AxisZ,
        Vector3 Extents)
    {
        public bool IsBox => (Flags & 0x1) != 0;
        public bool IsMirror => (Flags & 0x4) != 0;
    }

    /// <summary>Scripted flexible-path parameters used to bend the rendered volume.</summary>
    public sealed record WorldFlexibleParameters(
        float Tension,
        float AirFriction,
        float Gravity,
        float WindSensitivity,
        Vector3 UserForce,
        int SimulateLod)
    {
        /// <summary>LLFlexibleObjectData's defaults, used for flexible-path prims that carry no parameters.</summary>
        public static WorldFlexibleParameters Default { get; } = new(1f, 2f, 0.3f, 0f, Vector3.Zero, 2);
    }

    public sealed record WorldTextureAsset(Guid Id, int Width, int Height, byte[] Rgba, bool HasAlpha)
    {
        /// <summary>
        /// True when the pixels came from a progressive J2K prefix rather than the whole asset. The asset
        /// service uses this to schedule a background full/download refinement for demanded textures and
        /// the state is exposed in texture diagnostics.
        /// </summary>
        public bool Preview { get; init; }

        /// <summary>
        /// Goes up when a picture made here changes under the same id (the own avatar's composed skin and clothing), so the
        /// renderer uploads it again; the sizes alone are the same. Downloaded textures never change and stay at 0.
        /// </summary>
        public long Revision { get; init; }

        // 0 = not analyzed yet, 1 = not a mask, 2 = mask. `with` copies carry the field, so the verdict
        // survives WorldScene releasing the RGBA once the BC payload is resident.
        private int _alphaMaskState;

        /// <summary>
        /// True when the texture's alpha is effectively 1-bit (LLImageGL::getIsAlphaMask), which lets
        /// legacy faces render alpha-tested in the opaque pass. Analyzed lazily from the RGBA on first
        /// read; decode paths read it on their worker thread so the scene lock never pays for the scan.
        /// Opaque textures and released pixels without a prior verdict report false.
        /// </summary>
        public bool IsAlphaMask
        {
            get
            {
                var state = Volatile.Read(ref _alphaMaskState);
                if (state == 0)
                {
                    state = HasAlpha && Rgba.Length > 0 && WorldPixelAlpha.IsAlphaMask(Rgba, Width, Height) ? 2 : 1;
                    Volatile.Write(ref _alphaMaskState, state);
                }

                return state == 2;
            }
            init => _alphaMaskState = value ? 2 : 1;
        }

        // 0 = not measured yet, 1 = measured, plus 2 when nearly a mask. Copies carry it like the verdict above
        private int _nearMaskState;

        /// <summary>
        /// <see cref="WorldAlphaCutout"/>'s verdict: nearly all solid or clear. Has to be read once before the pixels or blocks are released.
        /// </summary>
        public bool IsNearlyAlphaMask
        {
            get
            {
                var state = Volatile.Read(ref _nearMaskState);
                if (state == 0)
                {
                    state = WorldAlphaCutout.Measure(this) is { } shares && WorldAlphaCutout.IsNearlyMask(shares) ? 3 : 1;
                    Volatile.Write(ref _nearMaskState, state);
                }

                return state == 3;
            }
        }

        public long ByteCount => Rgba.LongLength
            + (MipLevels?.Sum(level => (long)level.Length) ?? 0)
            + (PickAlphaMask?.LongLength ?? 0);

        /// <summary>
        /// Packed mask with one bit for every second texel of every second row (bit set = alpha &gt; 32, opaque to
        /// picking), built before the decoded RGBA is released. The official viewer samples the same texels
        /// (LLImageGL::updatePickMask, llimagegl.cpp:2512).
        /// </summary>
        public byte[]? PickAlphaMask { get; init; }

        // Lazily built pick mask for a texture whose RGBA is still present; cached on the instance (and on
        // `with` copies) so the decode worker builds it once and the scene's apply path only reads it.
        private byte[]? _builtPickAlphaMask;

        /// <summary>
        /// <see cref="PickAlphaMask"/> when set, otherwise the mask built from the RGBA (once per instance), or
        /// null for opaque textures and released pixels.
        /// </summary>
        public byte[]? PickAlphaMaskOrBuild()
        {
            if (PickAlphaMask is { } mask)
            {
                return mask;
            }

            if (HasAlpha == false || Rgba.Length == 0)
            {
                return null;
            }

            var built = Volatile.Read(ref _builtPickAlphaMask);
            if (built is null)
            {
                built = BuildPickAlphaMask(Width, Height, Rgba);
                Volatile.Write(ref _builtPickAlphaMask, built);
            }

            return built;
        }

        /// <summary>True when the texel is opaque to picking; missing pixel data accepts.</summary>
        public bool IsPickAlphaVisible(int x, int y)
        {
            if (PickAlphaMask is { } mask)
            {
                var bit = ((y >> 1) * PickMaskSide(Width)) + (x >> 1);
                return (mask[bit >> 3] & (1 << (bit & 7))) != 0;
            }

            if (Rgba.Length >= Width * Height * 4)
            {
                // The texel the mask samples, so the answer does not change when the pixels are released
                return Rgba[((((y & ~1) * Width) + (x & ~1)) * 4) + 3] > 32;
            }

            return true;
        }

        private static int PickMaskSide(int texels) => (texels + 1) >> 1;

        /// <summary>Bytes of the pick mask of a texture of this size.</summary>
        internal static int PickMaskByteCount(int width, int height) => ((PickMaskSide(width) * PickMaskSide(height)) + 7) >> 3;

        /// <summary>The pick mask from one with a bit for every texel, as cache entries before 2026-12-28 hold it.</summary>
        internal static byte[] HalvePickMask(ReadOnlySpan<byte> full, int width, int height)
        {
            var mask = new byte[PickMaskByteCount(width, height)];
            var bit = 0;
            for (var y = 0; y < height; y += 2)
            {
                for (var x = 0; x < width; x += 2, bit++)
                {
                    var source = (y * width) + x;
                    if ((full[source >> 3] & (1 << (source & 7))) != 0)
                    {
                        mask[bit >> 3] |= (byte)(1 << (bit & 7));
                    }
                }
            }

            return mask;
        }

        /// <summary>Builds the packed pick mask from decoded RGBA; null when the pixels are incomplete.</summary>
        public static byte[]? BuildPickAlphaMask(int width, int height, ReadOnlySpan<byte> rgba)
        {
            var texels = (long)width * height;
            if (width <= 0 || height <= 0 || texels > int.MaxValue || rgba.Length < texels * 4)
            {
                return null;
            }

            var mask = new byte[PickMaskByteCount(width, height)];
            var bit = 0;
            for (var y = 0; y < height; y += 2)
            {
                var row = rgba.Slice(y * width * 4, width * 4);
                for (var x = 0; x < width; x += 2, bit++)
                {
                    if (row[(x * 4) + 3] > 32)
                    {
                        mask[bit >> 3] |= (byte)(1 << (bit & 7));
                    }
                }
            }

            return mask;
        }

        /// <summary>
        /// The same texture at no more than <paramref name="maximumDimension"/>, from the smaller levels of its compressed chain;
        /// null for one without a level that small. Pixels, when it has them, are scaled down.
        /// </summary>
        internal WorldTextureAsset? WithoutFinestLevels(int maximumDimension)
        {
            if (Compressed is not { IsReleased: false } chain || maximumDimension <= 0)
            {
                return null;
            }

            var skip = 0;
            while (Math.Max(Width, Height) >> skip > maximumDimension)
            {
                skip++;
            }

            if (skip == 0)
            {
                return this;
            }

            if (skip >= chain.Levels.Count)
            {
                return null;
            }

            var width = Math.Max(1, Width >> skip);
            var height = Math.Max(1, Height >> skip);
            var compressed = new WorldCompressedTexture(chain.Format, width, height, [.. chain.Levels.Skip(skip)]);
            if (Rgba.Length != 0)
            {
                // Read before the graphics card said which formats it takes: the pixels are its way out
                var pixels = Services.WorldTextureAssetService.Downsample(new Services.TextureImageService.DecodedTexture(Width, Height, Rgba, HasAlpha), maximumDimension);
                return pixels.Width == width && pixels.Height == height
                    ? new WorldTextureAsset(Id, width, height, pixels.Rgba, HasAlpha) { Compressed = compressed }
                    : null;
            }

            byte[]? mask = null;
            if (PickAlphaMask is { } full)
            {
                mask = new byte[PickMaskByteCount(width, height)];
                var bit = 0;
                for (var y = 0; y < height; y += 2)
                {
                    for (var x = 0; x < width; x += 2, bit++)
                    {
                        var source = ((y * Height / height >> 1) * PickMaskSide(Width)) + (x * Width / width >> 1);
                        if ((full[source >> 3] & (1 << (source & 7))) != 0)
                        {
                            mask[bit >> 3] |= (byte)(1 << (bit & 7));
                        }
                    }
                }
            }

            return new WorldTextureAsset(Id, width, height, [], HasAlpha)
            {
                IsAlphaMask = IsAlphaMask,
                PickAlphaMask = mask,
                Compressed = compressed,
            };
        }

        /// <summary>
        /// Optional BC1/BC3 payload built on the decode worker. When present the renderer uploads these levels
        /// with <c>glCompressedTexImage2D</c> instead of the RGBA arrays, cutting VRAM and upload bandwidth.
        /// </summary>
        public WorldCompressedTexture? Compressed { get; init; }

        /// <summary>Bytes the GPU will hold for this texture, compressed when available.</summary>
        public long GpuByteCount => Compressed?.ByteCount ?? ByteCount;

        /// <summary>CPU bytes retained by the asset service (RGBA, mips and any compressed payload).</summary>
        public long RetainedByteCount => ByteCount + (Compressed?.ByteCount ?? 0);

        /// <summary>
        /// Optional precomputed mip levels 1..n, each half the size of the previous level down to 1x1. When present
        /// the renderer uploads them instead of generating mips, which keeps atlas cells from bleeding into each other.
        /// </summary>
        public IReadOnlyList<byte[]>? MipLevels { get; init; }

        /// <summary>
        /// Reserved for assets that are expensive to re-fetch and are referenced by always-visible geometry,
        /// such as avatar baked textures. Retained textures are evicted only when no unretained candidate exists.
        /// </summary>
        public bool Retain { get; init; }
    }

    public sealed record WorldTerrainMaterial(
        IReadOnlyList<Guid> LegacyTextureIds,
        IReadOnlyList<float> HeightStarts,
        IReadOnlyList<float> HeightRanges)
    {
        public bool PbrAdvertised { get; init; }

        public bool PbrTransformsAdvertised { get; init; }

        /// <summary>
        /// The four terrain swatches resolved as GLTF materials, with the region's ModifyRegion overrides applied.
        /// An entry is null when the detail asset is not a material or has not loaded yet.
        /// </summary>
        public IReadOnlyList<WorldSurfaceMaterial?> PbrMaterials { get; init; } = Array.Empty<WorldSurfaceMaterial?>();

        public static WorldTerrainMaterial Default { get; } = new(Array.Empty<Guid>(), Array.Empty<float>(), Array.Empty<float>());

        // indra_constants.cpp TERRAIN_DIRT/GRASS/MOUNTAIN/ROCK_DETAIL: LLVLComposition's constructor defaults.
        private static readonly Guid[] s_defaultDetailTextureIds =
        [
            new("0bc58228-74a0-7e83-89bc-5c23464bcec5"),
            new("63338ede-0037-c4fd-855b-015d77112fc8"),
            new("303cd381-8560-7579-23f1-f0a880799740"),
            new("53a2f406-4895-1d13-d541-d2e3b86bc19c"),
        ];

        /// <summary>
        /// The four detail assets a RegionHandshake selects. LLVLComposition::setDetailAssetID ignores a null id
        /// (llvlcomposition.cpp:578-583), so that layer keeps the constructor's default texture.
        /// </summary>
        public static Guid[] ResolveDetailTextureIds(IEnumerable<Guid> handshakeDetailIds)
        {
            var resolved = (Guid[])s_defaultDetailTextureIds.Clone();
            var index = 0;
            foreach (var id in handshakeDetailIds)
            {
                if (index >= resolved.Length)
                {
                    break;
                }

                if (id != Guid.Empty)
                {
                    resolved[index] = id;
                }

                index++;
            }

            return resolved;
        }

        /// <summary>True for the built-in default detail textures, which are never GLTF materials.</summary>
        public static bool IsDefaultDetailTexture(Guid id)
        {
            return Array.IndexOf(s_defaultDetailTextureIds, id) >= 0;
        }
    }

    public sealed record WorldDrawBatch(
        int StartIndex,
        int IndexCount,
        WorldSurfaceMaterial Material,
        Vector3 SortCenter,
        bool IsTerrain,
        IReadOnlyList<Guid> TerrainTextureIds)
    {
        public float BoundingRadius { get; init; }

        /// <summary>
        /// The geometry's own extent when <see cref="BoundingRadius"/> is measured from somewhere else (avatar overlay
        /// batches measure it from the avatar root, so it is at least 1.25 m); -1 when it is the same. The small-feature
        /// and shadow sub-texel culls use it, the frustum test keeps the conservative radius (AR5).
        /// </summary>
        public float SizeRadius { get; init; } = -1f;

        /// <summary><see cref="SizeRadius"/> when known, else <see cref="BoundingRadius"/>.</summary>
        public float CullSizeRadius => SizeRadius >= 0f ? SizeRadius : BoundingRadius;

        /// <summary>
        /// For a GPU-skinned overlay batch, the palette index of the avatar root that places it; -1 otherwise. The renderer
        /// culls and sorts the batch around that root's current position, with <see cref="BoundingRadius"/> measured from it.
        /// </summary>
        public int SkinRoot { get; init; } = -1;

        /// <summary>The palette index that this batch's per-vertex joints are relative to (<see cref="WorldVertexSkin"/>).</summary>
        public int SkinBase { get; init; }

        /// <summary>
        /// True when LLFace::canRenderAsMask's context gates pass for every face in this batch (not rigged, not a
        /// HUD), so a texture that arrives after the build may switch it to the alpha-tested pass in place.
        /// </summary>
        public bool AllowAutoMask { get; init; }

        /// <summary>
        /// Avatar body or rigged attachment geometry. The official pick never tests it (LLVOVolume skips rigged faces
        /// unless pick_rigged, and LLVOAvatar::lineSegmentIntersect tests collision volumes instead), so mesh picks
        /// skip these batches and <see cref="WorldAvatarVolumePicker"/> hits the avatar.
        /// </summary>
        public bool AvatarVolumePicked { get; init; }

        /// <summary>Set when the terrain batch renders PBR swatches; TerrainTextureIds then hold the channel atlases.</summary>
        public WorldTerrainPbrLayers? TerrainPbr { get; init; }

        /// <summary>
        /// When set, this batch's vertices are in the object's local space and the renderer applies the object's
        /// current render transform at draw time (moving prims), instead of a transform baked at build time.
        /// </summary>
        public Guid ModelObjectId { get; init; }

        /// <summary>
        /// Where the batch's indices start in the GPU index buffer when that differs from <see cref="StartIndex"/>,
        /// which keeps indexing the CPU mesh (picking, bounds). Remote avatar overlays set it when batches live in
        /// per-avatar arena ranges; -1 means the GPU buffer mirrors the CPU indices.
        /// </summary>
        public int GpuStartIndex { get; init; } = -1;

        /// <summary>
        /// Static cells: batches with the same non-zero id differ only in the base texture and sit next to each other
        /// in the index buffer; <see cref="MergeSlot"/> is the per-vertex slot their array layer is read from.
        /// </summary>
        public int MergeGroup { get; init; }

        public int MergeSlot { get; init; }

        /// <summary>
        /// Static cells: the per-vertex slot of a blended batch, taken from its texture's id so that it is the same in
        /// every cell (sorted blend runs mix cells); -1 when the vertices carry none.
        /// </summary>
        public int BlendSlot { get; init; } = -1;

        /// <summary>Static cells: the <see cref="WorldMaterialTable.Code"/> in the batch's vertices, or none.</summary>
        public uint TableCode { get; init; } = WorldMaterialTable.NoCode;

        /// <summary>The index offset to draw with: <see cref="GpuStartIndex"/> when set, else <see cref="StartIndex"/>.</summary>
        public int DrawStartIndex => GpuStartIndex >= 0 ? GpuStartIndex : StartIndex;

        /// <summary>
        /// Static cells built before a region crossing re-based the scene: the translation the renderer applies to the
        /// baked vertices until the cell's rebuild in the new frame arrives. <see cref="SortCenter"/> already includes it.
        /// Shifted batches leave the multi-draw, layer-merge and depth-prepass paths, which assume an identity model.
        /// </summary>
        public Vector3 RenderShift { get; init; }
    }

    /// <summary>Per-swatch GLTF factors for PBR terrain, matching the uniforms LLDrawPoolTerrain::renderFullShaderPBR sets.</summary>
    public sealed record WorldTerrainPbrLayer(
        Vector4 BaseColor,
        float Metallic,
        float Roughness,
        Vector3 Emissive,
        float MinimumAlpha,
        WorldTextureTransform Transform);

    /// <summary>
    /// PBR terrain state for one draw batch. Each channel atlas packs the four swatch textures into a 2x2 grid of
    /// CellSize texels per cell so the terrain fits the sampler budget; swatch i occupies cell (i % 2, i / 2).
    /// </summary>
    public sealed record WorldTerrainPbrLayers(
        Guid BaseColorAtlasId,
        Guid NormalAtlasId,
        Guid MetallicRoughnessAtlasId,
        Guid EmissiveAtlasId,
        int CellSize,
        IReadOnlyList<WorldTerrainPbrLayer> Layers);
}
