using System.Numerics;
using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Generated prim and sculpt geometry: a port of the official <c>LLProfile</c>, <c>LLPath</c>,
    /// <c>LLVolume::generate</c>/<c>sculpt</c> and <c>LLVolumeFace::createCap</c>/<c>createSide</c>
    /// (llmath/llvolume.cpp).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Material slots are the official volume face indices, which are also the texture-entry face
    /// indices. They are the order in which <c>LLProfile::generate</c> adds faces:
    /// </para>
    /// <list type="number">
    /// <item>the path-begin cap when the path is open (<c>LL_FACE_PATH_BEGIN</c>; it takes TOP_MASK
    /// and is built from the last path row, so it is the +Z "top" of a box or cylinder);</item>
    /// <item>the outer side faces, consecutively: one per profile side the cut keeps for squares (up
    /// to 4) and triangles (up to 3), one face for circles and half circles;</item>
    /// <item>the inner (hollow) face when the profile is hollow;</item>
    /// <item>the path-end cap when the path is open (<c>LL_FACE_PATH_END</c>, the bottom);</item>
    /// <item>the profile-begin and profile-end cut faces when the profile is open.</item>
    /// </list>
    /// <para>
    /// A path is open when it is a line, when it is cut, skewed, tapered or radius-offset, or when
    /// <c>twist != twistBegin</c>. So an uncut box is top 0, sides 1-4, bottom 5; a hollow box adds the
    /// inner face at 5 and the bottom becomes 6; a box with a profile cut keeping two sides is top 0,
    /// sides 1-2, bottom 3, cuts 4-5. A torus is closed (no caps) unless twisted.
    /// </para>
    /// </remarks>
    internal static class WorldVolumeMeshBuilder
    {
        // llvolume.h curve codes.
        private const byte ProfileMask = 0x0F;
        private const byte HoleMask = 0xF0;
        private const byte ProfileCircle = 0x00;
        private const byte ProfileSquare = 0x01;
        private const byte ProfileIsoTri = 0x02;
        private const byte ProfileEqualTri = 0x03;
        private const byte ProfileRightTri = 0x04;
        private const byte ProfileCircleHalf = 0x05;
        private const byte HoleCircle = 0x10;
        private const byte HoleSquare = 0x20;
        private const byte HoleTriangle = 0x30;
        private const byte PathMask = 0xF0;
        private const byte PathLine = 0x10;
        private const byte PathCircle = 0x20;
        private const byte PathCircle2 = 0x30;
        private const byte PathTest = 0x40;
        // LLDynamicPath replaces this curve with the simulated flexible section chain; before the
        // simulation the authored shape is a straight line (LLVolume selects LLDynamicPath at 0x80).
        private const byte PathFlexible = 0x80;

        // llvolume.h LLFaceID bits.
        internal const int FacePathBegin = 0x1 << 0;
        internal const int FacePathEnd = 0x1 << 1;
        internal const int FaceInnerSide = 0x1 << 2;
        internal const int FaceProfileBegin = 0x1 << 3;
        internal const int FaceProfileEnd = 0x1 << 4;
        internal const int FaceOuterSide0 = 0x1 << 5;

        // LLVolumeFace type mask bits.
        private const int CapMask = 0x0002;
        private const int EndMask = 0x0004;
        private const int SideMask = 0x0008;
        private const int InnerMask = 0x0010;
        private const int OuterMask = 0x0020;
        private const int HollowMask = 0x0040;
        private const int OpenMask = 0x0080;
        private const int FlatMask = 0x0100;
        private const int TopMask = 0x0200;
        private const int BottomMask = 0x0400;

        // llvolume.h / llvolume.cpp constants.
        private const float CutQuanta = 0.00002f;
        private const float ScaleQuanta = 0.01f;
        private const float ShearQuanta = 0.01f;
        private const float TaperQuanta = 0.01f;
        private const float RevQuanta = 0.015f;
        private const float HollowQuanta = 0.00002f;
        private const float MinCutDelta = 0.02f;
        private const float HollowMax = 0.95f;
        private const float HollowMaxSquare = 0.7f;
        private const int MinDetailFaces = 6;
        private const float SculptMinArea = 0.002f;
        private const float SculptMaxArea = 384f;
        private const int SculptMinAreaDetail = 1;
        private const float ApproximatelyZero = 0.00001f;
        private const int MaximumTemplates = 1024;

        // Shared, bounded template cache. A template is the swept volume in prim-local render space with raw
        // face-slot indices; instances only transform positions/normals and remap material slots.
        private static readonly Lock s_templateGate = new();
        private static readonly Dictionary<PrimitiveTemplateKey, PrimitiveTemplate> s_templates = [];

        /// <summary>Lets go of the shapes kept for the next prim of the same kind; they are built again when one is needed.</summary>
        public static void ForgetTemplates()
        {
            lock (s_templateGate)
            {
                s_templates.Clear();
                s_templates.TrimExcess();
            }
        }
        private static int s_liteFlatFaces;

        /// <summary>
        /// Lite mode (not an official behaviour): a prim swept along a straight, untwisted path with a square or
        /// triangular profile is built without the profile split. LLVolume::generate cuts every edge of such a
        /// profile into <c>detail * 0.66 + 1</c> pieces and the path into as many steps, which evens out vertex
        /// lighting on twisted prims; on an untwisted one every face is a flat parallelogram, so the extra vertices
        /// change nothing a per-pixel renderer draws: a plain box is 48 triangles at the usual detail 2.5 and 108
        /// at detail 4 where 12 show the same surface, texture coordinates included (they are linear across the
        /// face). The official rule already skips the split when the path is tapered. A change needs the static
        /// cells rebuilt.
        /// <para>Off by default. One prim alone is drawn pixel for pixel the same, but depth is interpolated per
        /// triangle, so the rounding differs from the split mesh's, and Second Life builds are full of coplanar
        /// prims (floors laid over floors, trim on walls) that their builders tuned against the official
        /// tessellation. In Bonifacio a far wall showed a different surface and a floor grew a dotted line, which
        /// is what coplanar pairs do (the prims involved were not traced). The
        /// prims that gain are the 5-10 m ones (smaller ones are at a detail without a split already), which are
        /// also the ones that show it.</para>
        /// </summary>
        public static bool LiteFlatFaces
        {
            get => Volatile.Read(ref s_liteFlatFaces) != 0;
            set => Volatile.Write(ref s_liteFlatFaces, value ? 1 : 0);
        }

        private static float s_liteFlatFaceMaximumSize = 64f;

        /// <summary>
        /// Longest side, in metres, of a prim <see cref="LiteFlatFaces"/> applies to (experiment knob; 64 is every
        /// prim). In Bonifacio at the Low tier a limit of 5 m keeps 14% of the triangles the unlimited setting
        /// saves and 10 m all of them.
        /// </summary>
        public static float LiteFlatFaceMaximumSize
        {
            get => Volatile.Read(ref s_liteFlatFaceMaximumSize);
            set => Volatile.Write(ref s_liteFlatFaceMaximumSize, value);
        }

        /// <summary>Every face of the swept volume is flat whatever the profile split: see <see cref="LiteFlatFaces"/>.</summary>
        internal static bool IsFlatSweep(in VolumeParams volume)
        {
            return (volume.PathCurve & PathMask) == PathLine
                && volume.TwistBegin == volume.Twist
                && (volume.ProfileCurve & ProfileMask) is ProfileSquare or ProfileIsoTri or ProfileEqualTri or ProfileRightTri;
        }
        private static long s_templateHits;
        private static long s_templateMisses;
        private static long s_flexibleAddTicks;
        private static long s_flexibleSimulateTicks;
        private static long s_flexibleAddAllocBytes;

        [ThreadStatic]
        private static VolumeGenerator? t_generator;

        internal static double LastFlexibleAddMilliseconds => Interlocked.Read(ref s_flexibleAddTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        internal static double LastFlexibleSimulateMilliseconds => Interlocked.Read(ref s_flexibleSimulateTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        internal static long LastFlexibleAddAllocatedBytes => Interlocked.Read(ref s_flexibleAddAllocBytes);

        internal static void ResetFlexibleTiming()
        {
            Interlocked.Exchange(ref s_flexibleAddTicks, 0);
            Interlocked.Exchange(ref s_flexibleSimulateTicks, 0);
            Interlocked.Exchange(ref s_flexibleAddAllocBytes, 0);
        }

        internal static long PrimitiveTemplateHits
        {
            get
            {
                lock (s_templateGate)
                {
                    return s_templateHits;
                }
            }
        }

        internal static long PrimitiveTemplateMisses
        {
            get
            {
                lock (s_templateGate)
                {
                    return s_templateMisses;
                }
            }
        }

        internal static int PrimitiveTemplateCount
        {
            get
            {
                lock (s_templateGate)
                {
                    return s_templates.Count;
                }
            }
        }

        public static void Add(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            Matrix4x4 objectTransform,
            int firstMaterialSlot,
            int materialCount,
            WorldFlexibleFrame? flexibleFrame = null,
            float detail = 4f,
            bool? flatFaces = null)
        {
            var parameters = EffectiveParameters(worldObject);
            if (IsFlexiblePath(parameters) == false || flexibleFrame is null)
            {
                // The swept volume depends only on the effective parameters and detail. Share one local-space
                // template per shape (as LLVolumeMgr shares volumes) and transform it for each instance.
                AppendCachedTemplate(
                    vertices,
                    indices,
                    worldObject,
                    parameters,
                    objectTransform,
                    firstMaterialSlot,
                    materialCount,
                    detail,
                    flatFaces ?? LiteFlatFaces);
                return;
            }

            var flexibleStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            var flexibleAllocBefore = GC.GetAllocatedBytesForCurrentThread();
            AddUncached(vertices, indices, worldObject, parameters, objectTransform, firstMaterialSlot, materialCount, flexibleFrame, detail);
            Interlocked.Add(ref s_flexibleAddAllocBytes, GC.GetAllocatedBytesForCurrentThread() - flexibleAllocBefore);
            Interlocked.Add(ref s_flexibleAddTicks, System.Diagnostics.Stopwatch.GetTimestamp() - flexibleStarted);
        }

        private static void AddUncached(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            WorldPrimitiveParameters parameters,
            Matrix4x4 objectTransform,
            int firstMaterialSlot,
            int materialCount,
            WorldFlexibleFrame? flexibleFrame,
            float detail,
            bool flatFaces = false)
        {
            var generator = t_generator ??= new VolumeGenerator();
            var volume = VolumeParams.FromParameters(parameters);
            var dynamicPath = IsFlexiblePath(parameters) && flexibleFrame is not null
                && generator.BuildFlexiblePath(worldObject, volume, objectTransform, flexibleFrame);
            if (generator.Generate(volume, detail, dynamicPath, flatFaces && dynamicPath == false) == false)
            {
                return;
            }

            generator.EmitFaces(vertices, indices, volume, sculptType: 0, objectTransform, firstMaterialSlot, materialCount);
        }

        /// <summary>The object's volume parameters after the official unpack/constrain (physics shape view).</summary>
        internal static VolumeParams PhysicsVolumeParams(WorldSceneObject worldObject)
        {
            return VolumeParams.FromParameters(EffectiveParameters(worldObject));
        }

        /// <summary>
        /// Tessellates <paramref name="volume"/> in the unit volume space at a detail scale and appends the triangles as
        /// position triples (LLVolumeMgr::refVolume at a physics detail, as <c>renderPhysicsShape</c> draws it).
        /// </summary>
        internal static bool AppendVolumeTriangles(in VolumeParams volume, float detail, List<Vector3> triangles)
        {
            var generator = t_generator ??= new VolumeGenerator();
            if (generator.Generate(volume, detail, dynamicPath: false) == false)
            {
                return false;
            }

            var vertices = new List<WorldVertex>();
            var indices = new List<uint>();
            generator.EmitFaces(vertices, indices, volume, sculptType: 0, Matrix4x4.Identity, 0, 1);
            foreach (var index in indices)
            {
                triangles.Add(vertices[(int)index].Position);
            }

            return indices.Count > 0;
        }

        /// <summary>
        /// LLViewerObject::getNumTEs for a prim: the volume's face count (LLVolume::generate makes one face per profile
        /// face, caps included). Sculpts have one face; a mesh has its material count. Runs only the path and profile
        /// passes on the thread's generator, so it is cheap enough for a key press. Returns 0 when it cannot tell.
        /// </summary>
        internal static int VolumeFaceCount(WorldSceneObject worldObject)
        {
            const byte SculptTypeMask = 0x07;
            const byte SculptTypeMesh = 0x05;
            if (worldObject.Shape == WorldPrimitiveShape.Avatar)
            {
                return 0;
            }

            if (worldObject.GeometryAssetId != Guid.Empty && (worldObject.SculptType & SculptTypeMask) != 0)
            {
                return (worldObject.SculptType & SculptTypeMask) == SculptTypeMesh
                    ? worldObject.Geometry?.Materials.Count ?? 0
                    : 1;
            }

            var generator = t_generator ??= new VolumeGenerator();
            return generator.CountFaces(VolumeParams.FromParameters(EffectiveParameters(worldObject)));
        }

        /// <summary>
        /// How many of an object's face materials belong to a face that exists. A TextureEntry decodes to 45 of them whatever
        /// the object, and what lies past its last face is never drawn, so its textures need not be fetched
        /// (LLVOVolume::setNumTEs keeps the official list at the volume's faces, llvovolume.cpp:2101). A mesh that is not here
        /// yet may have LL_SCULPT_MESH_MAX_FACES (llvolume.h:204).
        /// </summary>
        internal static int TexturedFaceCount(WorldSceneObject worldObject)
        {
            const int MeshMaximum = 8;
            var all = worldObject.FaceMaterials.Count;
            if (all <= 1 || worldObject.Shape is WorldPrimitiveShape.Avatar or WorldPrimitiveShape.Tree or WorldPrimitiveShape.Grass)
            {
                return all;
            }

            var isMesh = worldObject.GeometryAssetId != Guid.Empty && (worldObject.SculptType & 0x07) == 0x05;
            var count = isMesh
                ? worldObject.Geometry?.MaterialSlotCount is > 0 and var slots ? slots : MeshMaximum
                : VolumeFaceCount(worldObject);
            return count > 0 ? Math.Min(all, count) : all;
        }

        /// <summary>The canonical unit sphere / cylinder renderPhysicsShape draws for implicit shapes (detail 3).</summary>
        internal static VolumeParams CanonicalVolume(bool sphere)
        {
            var parameters = new WorldPrimitiveParameters() with
            {
                ProfileCurve = sphere ? (byte)0x05 : (byte)0x00,
                PathCurve = sphere ? (byte)0x20 : (byte)0x10,
            };
            return VolumeParams.FromParameters(parameters);
        }

        /// <summary>Outcome of <see cref="RebuildFlexible"/>.</summary>
        public enum FlexibleRebuild
        {
            /// <summary>The object's update period had not come up; its geometry is unchanged.</summary>
            NotDue,

            /// <summary>The simulation stepped and the object was re-tessellated into the scratch lists.</summary>
            Rebuilt,

            /// <summary>Not a flexible path or the path/volume could not be built.</summary>
            Failed,
        }

        /// <summary>
        /// LLVolumeImplFlexible::doFlexibleUpdate + REBUILD_POSITION for one loose flexie: ask the simulator for the
        /// object's path (stepping only when its doIdleUpdate period is due) and, when it stepped, re-tessellate the
        /// volume exactly as <see cref="Add"/> did (same detail and transform, material slots from 0) into the scratch
        /// lists. The caller copies the geometric fields over the vertex range the full build emitted.
        /// </summary>
        public static FlexibleRebuild RebuildFlexible(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            Matrix4x4 objectTransform,
            int materialCount,
            WorldFlexibleFrame flexibleFrame,
            float detail)
        {
            var parameters = EffectiveParameters(worldObject);
            if (IsFlexiblePath(parameters) == false)
            {
                return FlexibleRebuild.Failed;
            }

            var generator = t_generator ??= new VolumeGenerator();
            var volume = VolumeParams.FromParameters(parameters);
            if (generator.BuildFlexiblePath(worldObject, volume, objectTransform, flexibleFrame) == false)
            {
                return FlexibleRebuild.Failed;
            }

            if (generator.LastPathStepped == false)
            {
                return FlexibleRebuild.NotDue;
            }

            if (generator.Generate(volume, detail, dynamicPath: true) == false)
            {
                return FlexibleRebuild.Failed;
            }

            generator.EmitFaces(vertices, indices, volume, sculptType: 0, objectTransform, 0, materialCount);
            return FlexibleRebuild.Rebuilt;
        }

        /// <summary>True for a volume prim whose path the flexible simulator drives (not sculpts or meshes).</summary>
        public static bool IsFlexiblePathObject(WorldSceneObject worldObject)
            => worldObject.Geometry is null && IsFlexiblePath(EffectiveParameters(worldObject));

        private static void AppendCachedTemplate(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            WorldPrimitiveParameters parameters,
            Matrix4x4 objectTransform,
            int firstMaterialSlot,
            int materialCount,
            float detail,
            bool flatFacesWanted)
        {
            var flatFaces = flatFacesWanted
                && MathF.Max(worldObject.Scale.X, MathF.Max(worldObject.Scale.Y, worldObject.Scale.Z)) <= LiteFlatFaceMaximumSize
                && IsFlatSweep(VolumeParams.FromParameters(parameters));
            var key = new PrimitiveTemplateKey(parameters, detail, flatFaces);
            PrimitiveTemplate? template = null;
            lock (s_templateGate)
            {
                if (s_templates.TryGetValue(key, out template) == true)
                {
                    s_templateHits++;
                }
            }

            if (template is null)
            {
                var built = BuildTemplate(worldObject, parameters, detail, flatFaces);
                lock (s_templateGate)
                {
                    if (s_templates.TryGetValue(key, out var existing) == true)
                    {
                        template = existing;
                    }
                    else
                    {
                        if (s_templates.Count >= MaximumTemplates)
                        {
                            s_templates.Clear();
                        }

                        s_templates[key] = built;
                        template = built;
                    }

                    s_templateMisses++;
                }
            }

            var renderTransform = SecondLifeCoordinates.ToRenderSpaceTransform(objectTransform);
            var normalTransform = Matrix4x4.Invert(renderTransform, out var inverseRender) == true
                ? Matrix4x4.Transpose(inverseRender)
                : Matrix4x4.Identity;
            var maximumSlot = Math.Max(0, materialCount - 1);
            var firstVertex = vertices.Count;
            // Grow once and write in place: List.Add per 108-byte vertex costs a capacity check and an extra
            // struct copy per element, and this loop runs for every static prim in every cell build.
            var source = template.Vertices;
            CollectionsMarshal.SetCount(vertices, firstVertex + source.Length);
            var destination = CollectionsMarshal.AsSpan(vertices).Slice(firstVertex, source.Length);
            for (var index = 0; index < source.Length; index++)
            {
                ref readonly var vertex = ref source[index];
                var normal = Vector3.TransformNormal(vertex.Normal, normalTransform);
                destination[index] = vertex with
                {
                    Position = Vector3.Transform(vertex.Position, renderTransform),
                    Normal = normal.LengthSquared() > 0.000001f ? Vector3.Normalize(normal) : vertex.Normal,
                    MaterialSlot = firstMaterialSlot + Math.Clamp(vertex.MaterialSlot, 0, maximumSlot),
                };
            }

            AppendOffsetIndices(indices, template.Indices, checked((uint)firstVertex));
        }

        /// <summary>Appends <paramref name="source"/> + <paramref name="offset"/> to <paramref name="indices"/>.</summary>
        internal static void AppendOffsetIndices(List<uint> indices, ReadOnlySpan<uint> source, uint offset)
        {
            var start = indices.Count;
            CollectionsMarshal.SetCount(indices, start + source.Length);
            OffsetIndices(source, CollectionsMarshal.AsSpan(indices).Slice(start, source.Length), offset);
        }

        /// <summary>Writes <paramref name="source"/>[i] + <paramref name="offset"/> into <paramref name="destination"/>[i].</summary>
        internal static void OffsetIndices(ReadOnlySpan<uint> source, Span<uint> destination, uint offset)
        {
            destination = destination.Slice(0, source.Length);
            var index = 0;
            if (Vector.IsHardwareAccelerated && source.Length >= Vector<uint>.Count)
            {
                var add = new Vector<uint>(offset);
                for (; index <= source.Length - Vector<uint>.Count; index += Vector<uint>.Count)
                {
                    (new Vector<uint>(source.Slice(index)) + add).CopyTo(destination.Slice(index));
                }
            }

            for (; index < source.Length; index++)
            {
                destination[index] = source[index] + offset;
            }
        }

        private static PrimitiveTemplate BuildTemplate(
            WorldSceneObject worldObject,
            WorldPrimitiveParameters parameters,
            float detail,
            bool flatFaces)
        {
            var templateVertices = new List<WorldVertex>();
            var templateIndices = new List<uint>();
            // Identity keeps the template in prim-local render space; int.MaxValue keeps the raw face index
            // in MaterialSlot so each instance can remap it into its own material range.
            AddUncached(
                templateVertices,
                templateIndices,
                worldObject,
                parameters,
                Matrix4x4.Identity,
                firstMaterialSlot: 0,
                materialCount: int.MaxValue,
                flexibleFrame: null,
                detail,
                flatFaces);
            return new PrimitiveTemplate(templateVertices.ToArray(), templateIndices.ToArray());
        }

        // MAX_AREA_TO_AREA_RATIO in validate_sculpt_geometry (llvolume.cpp:3223)
        private const float MaximumSculptAreaRatio = 16f;

        private readonly record struct PrimitiveTemplateKey(WorldPrimitiveParameters Parameters, float Detail, bool FlatFaces);

        private sealed record PrimitiveTemplate(WorldVertex[] Vertices, uint[] Indices);

        /// <summary>
        /// Builds a sculpted prim as <c>LLVolume::sculpt</c> does: the prim's path and profile are generated
        /// at the sculpt resolution, the map supplies the grid positions (rows bottom-up, as LLImageRaw
        /// stores them), and a degenerate map becomes the official 0.3 m sphere placeholder.
        /// </summary>
        public static void AddSculpt(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            WorldSculptMap sculptMap,
            Matrix4x4 objectTransform,
            int firstMaterialSlot,
            int materialCount,
            float detail = 4f)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            ArgumentNullException.ThrowIfNull(sculptMap);
            // 0 (none) clamps every edge like a plane and uses the non-sculpt normal rules (CreateSide).
            var topology = (byte)(sculptMap.SculptType & 0x07);
            if (topology > 4)
            {
                return;
            }

            var generator = t_generator ??= new VolumeGenerator();
            var volume = VolumeParams.FromParameters(EffectiveParameters(worldObject));
            if (generator.GenerateSculpt(volume, detail, sculptMap, out _) == false)
            {
                return;
            }

            var firstVertex = vertices.Count;
            var firstIndex = indices.Count;
            if (generator.EmitFaces(vertices, indices, volume, sculptMap.SculptType, objectTransform, firstMaterialSlot, materialCount, checksArea: true) == false)
            {
                // One bad face hides the whole object (sculptGenerateEmptyPlaceholder)
                CollectionsMarshal.SetCount(vertices, firstVertex);
                CollectionsMarshal.SetCount(indices, firstIndex);
            }
        }

        /// <summary>
        /// The sculpt map's unscaled surface area as <c>LLVolume::sculptGetSurfaceArea</c> measures it
        /// (the value stored in <c>LLVolume::mSurfaceArea</c>), or 1 when the map is unusable.
        /// </summary>
        internal static float SculptSurfaceArea(WorldSceneObject worldObject, WorldSculptMap sculptMap, float detail = 4f)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            ArgumentNullException.ThrowIfNull(sculptMap);
            var generator = t_generator ??= new VolumeGenerator();
            var volume = VolumeParams.FromParameters(EffectiveParameters(worldObject));
            return generator.GenerateSculpt(volume, detail, sculptMap, out var area) ? area : 1f;
        }

        /// <summary>
        /// <c>sculpt_calc_mesh_resolution</c>: the requested path (s) and profile (t) side counts for a
        /// sculpt map at one detail. The generated grid has one more vertex than sides per axis.
        /// </summary>
        internal static void SculptResolution(int width, int height, float detail, out int sizeS, out int sizeT)
        {
            var sides = SculptSides(detail);
            var maximumLod = sides * sides;
            var maximumMap = width * height / 4;
            var vertexCount = maximumMap > 0 ? Math.Min(maximumLod, maximumMap) : maximumLod;
            var ratio = width == 0 || height == 0 ? 1f : width / (float)height;
            sizeS = (int)MathF.Sqrt(vertexCount / ratio);
            sizeS = Math.Max(sizeS, 4);
            sizeT = vertexCount / sizeS;
            sizeT = Math.Max(sizeT, 4);
            sizeS = vertexCount / sizeT;
        }

        private static int SculptSides(float detail)
        {
            // SCULPT_REZ_1..4; detail is usually one of 1, 1.5, 2.5, 4.
            return detail <= 1f ? 6 : detail <= 2f ? 8 : detail <= 3f ? 16 : 32;
        }

        private static int MaterialSlot(int firstMaterialSlot, int materialCount, int face)
        {
            return firstMaterialSlot + Math.Clamp(face, 0, Math.Max(0, materialCount - 1));
        }

        private static WorldPrimitiveParameters EffectiveParameters(WorldSceneObject worldObject)
        {
            var parameters = worldObject.Parameters;
            if (parameters != new WorldPrimitiveParameters())
            {
                return parameters;
            }

            return worldObject.Shape switch
            {
                WorldPrimitiveShape.Cylinder => parameters with { ProfileCurve = 0x00 },
                WorldPrimitiveShape.Sphere => parameters with { PathCurve = 0x20, ProfileCurve = 0x05 },
                _ => parameters,
            };
        }

        /// <summary>
        /// LLVOVolume treats a prim as flexible when its path curve is LL_PCODE_PATH_FLEXIBLE, using default
        /// flexible attributes if the object carries none. Sculpts and meshes ignore path points, so only
        /// generated volumes bend.
        /// </summary>
        public static bool IsFlexible(WorldSceneObject worldObject)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            // The default-parameter substitution in EffectiveParameters only changes ProfileCurve for
            // cylinders and PathCurve to 0x20 for spheres; neither can turn a non-flexible curve into
            // PathFlexible, so the authored PathCurve alone is authoritative. Avoids an 18-field
            // record comparison per scene object on every flexible-filter build (8+ Hz scans).
            return worldObject.Geometry is null
                && worldObject.Shape is not (WorldPrimitiveShape.Avatar or WorldPrimitiveShape.Tree or WorldPrimitiveShape.Grass)
                && (worldObject.Parameters.PathCurve & PathMask) == PathFlexible;
        }

        private static bool IsFlexiblePath(WorldPrimitiveParameters parameters)
        {
            return (parameters.PathCurve & PathMask) == PathFlexible;
        }

        private static float Lerp(float start, float end, float amount)
        {
            return start + (end - start) * amount;
        }

        /// <summary>LLVector4a::setLerp: a + (b - a) * f (not Vector3.Lerp's weighted sum).</summary>
        private static Vector3 LerpPoint(Vector3 start, Vector3 end, float amount)
        {
            return start + (end - start) * amount;
        }

        private static int LlRound(float value)
        {
            return (int)MathF.Floor(value + 0.5f);
        }

        /// <summary>limit_range: clamps to min first, then max, without throwing on an empty range.</summary>
        private static float LimitRange(float value, float minimum, float maximum)
        {
            if (value - minimum < 0f)
            {
                value = minimum;
            }

            if (maximum - value < 0f)
            {
                value = maximum;
            }

            return value;
        }

        /// <summary>
        /// LLVolumeParams after <c>LLVolumeMessage::unpack*Params</c> and <c>constrainVolumeParams</c>: the
        /// official quantization and the checked setters' clamps, in the same order.
        /// </summary>
        internal struct VolumeParams
        {
            public byte ProfileCurve;
            public float ProfileBegin;
            public float ProfileEnd;
            public float Hollow;
            public byte PathCurve;
            public float PathBegin;
            public float PathEnd;
            public float ScaleX;
            public float ScaleY;
            public float ShearX;
            public float ShearY;
            public float TwistBegin;
            public float Twist;
            public float RadiusOffset;
            public float TaperX;
            public float TaperY;
            public float Revolutions;
            public float Skew;

            public readonly Vector2 BeginScale => new(ScaleX > 1 ? 2 - ScaleX : 1f, ScaleY > 1 ? 2 - ScaleY : 1f);

            public readonly Vector2 EndScale => new(ScaleX < 1 ? ScaleX : 1f, ScaleY < 1 ? ScaleY : 1f);

            public static VolumeParams FromParameters(WorldPrimitiveParameters parameters)
            {
                var result = default(VolumeParams);

                // unpackProfileParams.
                var profileBegin = parameters.ProfileBegin * CutQuanta;
                if (profileBegin > 1f)
                {
                    profileBegin = 0f;
                }

                var profileEndCut = parameters.ProfileEnd * CutQuanta;
                if (profileEndCut > 1f)
                {
                    profileEndCut = 1f;
                }

                var hollow = parameters.ProfileHollow * HollowQuanta;
                if (hollow > 1f)
                {
                    hollow = 0f;
                }

                // unpackPathParams.
                var pathBegin = parameters.PathBegin * CutQuanta;
                var pathEnd = (50000 - parameters.PathEnd) * CutQuanta;
                var scaleX = (200 - parameters.PathScaleX) * ScaleQuanta;
                var scaleY = (200 - parameters.PathScaleY) * ScaleQuanta;
                var shearX = unchecked((sbyte)parameters.PathShearX) * ShearQuanta;
                var shearY = unchecked((sbyte)parameters.PathShearY) * ShearQuanta;

                // constrainVolumeParams -> setType.
                var profile = parameters.ProfileCurve;
                var path = parameters.PathCurve;
                var profileType = (byte)(profile & ProfileMask);
                var holeType = (profile & HoleMask) >> 4;
                if (profileType > ProfileCircleHalf)
                {
                    profile = ProfileSquare;
                }
                else if (holeType > 0x03)
                {
                    profile = profileType;
                }

                var pathType = path >> 4;
                if (pathType is < 0x01 or > 0x08)
                {
                    path = PathLine;
                }

                result.ProfileCurve = profile;
                result.PathCurve = path;
                profileType = (byte)(profile & ProfileMask);

                // setBeginAndEndS.
                var begin = LimitRange(profileBegin, 0f, 1f - MinCutDelta);
                var end = 1f - profileEndCut;
                if (end >= .0149f && end < MinCutDelta)
                {
                    end = MinCutDelta;
                }

                end = LimitRange(end, MinCutDelta, 1f);
                begin = LimitRange(begin, 0f, end - MinCutDelta);
                result.ProfileBegin = begin;
                result.ProfileEnd = end;

                // setBeginAndEndT.
                begin = LimitRange(pathBegin, 0f, 1f - MinCutDelta);
                end = LimitRange(pathEnd, MinCutDelta, 1f);
                begin = LimitRange(begin, 0f, end - MinCutDelta);
                result.PathBegin = begin;
                result.PathEnd = end;

                // setHollow: only square holes inside circles, half circles and equilateral triangles
                // are limited to 0.7.
                var maximumHollow = HollowMax;
                if ((profile & HoleMask) == HoleSquare
                    && profileType is ProfileCircle or ProfileCircleHalf or ProfileEqualTri)
                {
                    maximumHollow = HollowMaxSquare;
                }

                result.Hollow = LimitRange(hollow, 0f, maximumHollow);
                result.TwistBegin = LimitRange(parameters.PathTwistBegin * ScaleQuanta, -1f, 1f);
                result.Twist = LimitRange(parameters.PathTwist * ScaleQuanta, -1f, 1f);

                // setRatio: on a circular path (not a sphere) the ratio is the hole size.
                float minimumX = 0f, maximumX = 2f, minimumY = 0f, maximumY = 2f;
                if (path == PathCircle && profileType != ProfileCircleHalf)
                {
                    minimumX = 0.05f;
                    maximumX = 1.0f;
                    minimumY = 0.05f;
                    maximumY = 0.5f;
                }

                result.ScaleX = LimitRange(scaleX, minimumX, maximumX);
                result.ScaleY = LimitRange(scaleY, minimumY, maximumY);
                result.ShearX = LimitRange(shearX, -0.5f, 0.5f);
                result.ShearY = LimitRange(shearY, -0.5f, 0.5f);
                result.TaperX = LimitRange(parameters.PathTaperX * TaperQuanta, -1f, 1f);
                result.TaperY = LimitRange(parameters.PathTaperY * TaperQuanta, -1f, 1f);
                result.Revolutions = LimitRange(parameters.PathRevolutions * RevQuanta + 1.0f, 1f, 4f);

                // setRadiusOffset.
                var radiusOffset = parameters.PathRadiusOffset * ScaleQuanta;
                if (profileType == ProfileCircleHalf || path != PathCircle)
                {
                    radiusOffset = 0f;
                }
                else
                {
                    var taperY = result.TaperY;
                    var radiusMagnitude = MathF.Abs(radiusOffset);
                    var holeYMagnitude = MathF.Abs(result.ScaleY);
                    var taperYMagnitude = MathF.Abs(taperY);
                    if ((radiusOffset > 0f && taperY < 0f) || (radiusOffset < 0f && taperY > 0f))
                    {
                        taperYMagnitude = 0f;
                    }

                    var maximumRadius = 1f - holeYMagnitude * (1f - taperYMagnitude) / (1f - holeYMagnitude);
                    if (maximumRadius - radiusMagnitude < 0f)
                    {
                        radiusOffset = radiusOffset < 0f ? -maximumRadius : maximumRadius;
                    }
                }

                result.RadiusOffset = radiusOffset;

                // setSkew: a skew below the revolution's minimum is pushed out to it.
                var skew = Math.Clamp(parameters.PathSkew * ScaleQuanta, -0.95f, 0.95f);
                var skewMagnitude = MathF.Abs(skew);
                var minimumSkew = 1.0f - 1.0f / (result.Revolutions * result.ScaleX + 1.0f);
                if (MathF.Abs(result.Revolutions - 1.0f) < 0.001f)
                {
                    minimumSkew = 0f;
                }

                if (skewMagnitude - minimumSkew < 0f)
                {
                    skew = skew < 0f ? -minimumSkew : minimumSkew;
                }

                result.Skew = skew;
                return result;
            }
        }

        private struct ProfileFace
        {
            public int Index;
            public int Count;
            public float ScaleU;
            public int FaceId;
            public bool Flat;
            public bool Cap;
        }

        private struct PathPoint
        {
            public Vector3 Position;
            public Vector3 AxisX;
            public Vector3 AxisY;
            public Vector2 Scale;
            public float TextureT;
        }

        /// <summary>
        /// Per-thread profile, path, mesh and face scratch. Volume generation runs on loader worker
        /// threads; every buffer grows to the largest shape seen and is reused afterwards.
        /// </summary>
        private sealed class VolumeGenerator
        {
            private Vector3[] _profile = new Vector3[64];
            private int _profileCount;
            private ProfileFace[] _faces = new ProfileFace[16];
            private int _faceCount;
            private bool _profileOpen;
            private int _totalOut;
            private Vector3[] _hole = new Vector3[64];

            private PathPoint[] _path = new PathPoint[64];
            private int _pathCount;
            private bool _pathOpen;

            private Vector3[] _mesh = new Vector3[256];
            private bool _splitRemoved;

            private Vector3[] _facePositions = new Vector3[256];
            private Vector3[] _faceNormals = new Vector3[256];
            private Vector2[] _faceUvs = new Vector2[256];
            private int[] _faceIndices = new int[512];
            private Vector3[] _triangleNormals = new Vector3[256];
            private int _faceVertexCount;
            private int _faceIndexCount;

            /// <summary>LLVolume::generate: the path, the profile and the mesh grid.</summary>
            /// <param name="flatFaces">Lite: no profile split on a flat sweep (<see cref="LiteFlatFaces"/>).</param>
            public bool Generate(in VolumeParams volume, float detail, bool dynamicPath, bool flatFaces = false)
            {
                // Split tessellates profile edges so stretched (twisted or scaled) triangles light and
                // texture evenly; flat profiles on a scaled line path skip it.
                var split = (int)(detail * 0.66f);
                if (volume.PathCurve == PathLine
                    && (volume.ScaleX != 1.0f || volume.ScaleY != 1.0f)
                    && volume.ProfileCurve is ProfileSquare or ProfileIsoTri or ProfileEqualTri or ProfileRightTri)
                {
                    split = 0;
                }

                // Lite flat faces: the split is dropped, and the side faces keep the normal wrap the split mesh has.
                _splitRemoved = flatFaces == true && split > 0 && IsFlatSweep(volume) == true;
                if (_splitRemoved == true)
                {
                    split = 0;
                }

                if (dynamicPath == false)
                {
                    GeneratePath(volume, detail, split, isSculpted: false, sculptSize: 0);
                }

                if (GenerateProfile(volume, _pathOpen, detail, split, isSculpted: false, sculptSize: 0) == false
                    || _pathCount < 2
                    || _profileCount < 2)
                {
                    return false;
                }

                BuildMesh();
                return true;
            }

            /// <summary>The profile's face count (caps included) without building the mesh.</summary>
            public int CountFaces(in VolumeParams volume)
            {
                GeneratePath(volume, 1f, 0, isSculpted: false, sculptSize: 0);
                return GenerateProfile(volume, _pathOpen, 1f, 0, isSculpted: false, sculptSize: 0) ? _faceCount : 0;
            }

            /// <summary>LLVolume::sculpt: sculpt-resolution path/profile, map vertices, area test.</summary>
            public bool GenerateSculpt(in VolumeParams volume, float detail, WorldSculptMap sculptMap, out float area)
            {
                area = 1f;
                var width = sculptMap.Width;
                var height = sculptMap.Height;
                var dataIsEmpty = width <= 0 || height <= 0 || sculptMap.Rgba.Length < checked(width * height * 4);
                SculptResolution(Math.Max(0, width), Math.Max(0, height), detail, out var requestedS, out var requestedT);
                GeneratePath(volume, detail, 0, isSculpted: true, requestedS);
                if (GenerateProfile(volume, _pathOpen, detail, 0, isSculpted: true, requestedT) == false
                    || _pathCount < 2
                    || _profileCount < 2)
                {
                    return false;
                }

                EnsureCapacity(ref _mesh, _pathCount * _profileCount);
                if (dataIsEmpty == true)
                {
                    // An unloaded map would be the invisible placeholder; there is nothing to draw.
                    return false;
                }

                SculptGenerateMapVertices(sculptMap);
                area = SculptGetSurfaceArea();
                // The lowest LOD is not tested, to keep legacy content (DEV-33670).
                if (detail > SculptMinAreaDetail && (area < SculptMinArea || area > SculptMaxArea))
                {
                    SculptGenerateSpherePlaceholder();
                }

                return true;
            }

            private void SculptGenerateMapVertices(WorldSculptMap sculptMap)
            {
                var stitching = sculptMap.SculptType & 0x07;
                var invert = (sculptMap.SculptType & 0x40) != 0;
                var mirror = (sculptMap.SculptType & 0x80) != 0;
                var reverseHorizontal = invert ? !mirror : mirror;
                var sizeS = _pathCount;
                var sizeT = _profileCount;
                var width = (uint)sculptMap.Width;
                var height = (uint)sculptMap.Height;
                var data = sculptMap.Rgba;
                var line = 0;
                for (var s = 0; s < sizeS; s++)
                {
                    for (var t = 0; t < sizeT; t++)
                    {
                        var reversedT = reverseHorizontal ? sizeT - t - 1 : t;
                        var x = (uint)((float)reversedT / (sizeT - 1) * (float)width);
                        var y = (uint)((float)s / (sizeS - 1) * (float)height);
                        if (y == 0 && stitching == 1)
                        {
                            // Sphere: pinch the top row.
                            x = width / 2;
                        }

                        if (y == height)
                        {
                            // Torus wraps; everything else clamps to the last row. Spheres pinch.
                            y = stitching == 2 ? 0 : height - 1;
                            if (stitching == 1)
                            {
                                x = width / 2;
                            }
                        }

                        if (x == width)
                        {
                            x = stitching is 1 or 2 or 4 ? 0 : width - 1;
                        }

                        x = Math.Min(x, width - 1);
                        y = Math.Min(y, height - 1);
                        var offset = (int)((x + y * width) * 4);
                        var point = new Vector3(data[offset], data[offset + 1], data[offset + 2]) * (1f / 255f) - new Vector3(0.5f);
                        if (mirror == true)
                        {
                            point.X = -point.X;
                        }

                        _mesh[line + t] = point;
                    }

                    line += sizeT;
                }
            }

            private float SculptGetSurfaceArea()
            {
                var area = 0f;
                var sizeS = _pathCount;
                var sizeT = _profileCount;
                for (var s = 0; s < sizeS - 1; s++)
                {
                    for (var t = 0; t < sizeT - 1; t++)
                    {
                        var p1 = _mesh[s * sizeT + t];
                        var p2 = _mesh[(s + 1) * sizeT + t];
                        var p3 = _mesh[s * sizeT + t + 1];
                        var p4 = _mesh[(s + 1) * sizeT + t + 1];
                        var cross1 = Vector3.Cross(p1 - p2, p1 - p3);
                        var cross2 = Vector3.Cross(p4 - p2, p4 - p3);
                        area += (cross1.Length() + cross2.Length()) / 2f;
                    }
                }

                return area;
            }

            private void SculptGenerateSpherePlaceholder()
            {
                const double Radius = 0.3;
                var sizeS = _pathCount;
                var sizeT = _profileCount;
                var line = 0;
                for (var s = 0; s < sizeS; s++)
                {
                    for (var t = 0; t < sizeT; t++)
                    {
                        var u = (float)s / (sizeS - 1);
                        var v = (float)t / (sizeT - 1);
                        _mesh[line + t] = new Vector3(
                            (float)(Math.Sin(Math.PI * v) * Math.Cos(2.0 * Math.PI * u) * Radius),
                            (float)(Math.Sin(Math.PI * v) * Math.Sin(2.0 * Math.PI * u) * Radius),
                            (float)(Math.Cos(Math.PI * v) * Radius));
                    }

                    line += sizeT;
                }
            }

            private void BuildMesh()
            {
                var sizeS = _pathCount;
                var sizeT = _profileCount;
                EnsureCapacity(ref _mesh, sizeS * sizeT);
                var destination = 0;
                for (var s = 0; s < sizeS; s++)
                {
                    ref readonly var point = ref _path[s];
                    var offset = float.IsFinite(point.Position.X + point.Position.Y + point.Position.Z)
                        ? point.Position
                        : Vector3.Zero;
                    // The path scale has z = 0, so the profile's texture coordinate (z) drops out.
                    var axisX = point.AxisX * point.Scale.X;
                    var axisY = point.AxisY * point.Scale.Y;
                    for (var t = 0; t < sizeT; t++)
                    {
                        var profilePoint = _profile[t];
                        _mesh[destination++] = offset + axisX * profilePoint.X + axisY * profilePoint.Y;
                    }
                }
            }

            // ---- LLProfile ----------------------------------------------------------------------

            private void PushProfile(Vector3 point)
            {
                if (_profileCount == _profile.Length)
                {
                    Array.Resize(ref _profile, _profile.Length * 2);
                }

                _profile[_profileCount++] = point;
            }

            private ref ProfileFace AppendFace()
            {
                if (_faceCount == _faces.Length)
                {
                    Array.Resize(ref _faces, _faces.Length * 2);
                }

                ref var face = ref _faces[_faceCount++];
                face = default;
                return ref face;
            }

            private void AddCap(int faceId)
            {
                ref var face = ref AppendFace();
                face.Index = 0;
                face.Count = _profileCount;
                face.ScaleU = 1f;
                face.Cap = true;
                face.FaceId = faceId;
            }

            private void AddFace(int index, int count, float scaleU, int faceId, bool flat)
            {
                ref var face = ref AppendFace();
                face.Index = index;
                face.Count = count;
                face.ScaleU = scaleU;
                face.Flat = flat;
                face.Cap = false;
                face.FaceId = faceId;
            }

            /// <summary>LLProfile::genNGon, including the small-polygon scale table.</summary>
            private void GenProfileNGon(in VolumeParams volume, int sides, float offset, float angleScale, int split)
            {
                ReadOnlySpan<float> tableScale = [1f, 1f, 1f, 0.5f, 0.707107f, 0.53f, 0.525f, 0.5f];
                var scale = 0.5f;
                var begin = volume.ProfileBegin;
                var end = volume.ProfileEnd;
                var tStep = 1.0f / sides;
                var angleStep = 2.0f * MathF.PI * tStep * angleScale;

                // Scale to have size "match" scale; compensates to get the object to fill its bounding box.
                var totalSides = LlRound(sides / angleScale);
                if (totalSides is >= 0 and < 8)
                {
                    scale = tableScale[totalSides];
                }

                var tFirst = MathF.Floor(begin * sides) / sides;
                var t = tFirst;
                var angle = 2.0f * MathF.PI * (t * angleScale + offset);
                var point1 = new Vector3(MathF.Cos(angle) * scale, MathF.Sin(angle) * scale, t);
                t += tStep;
                angle += angleStep;
                var point2 = new Vector3(MathF.Cos(angle) * scale, MathF.Sin(angle) * scale, t);
                var tFraction = (begin - tFirst) * sides;

                // Only use the lerped begin point if it is not almost exactly on an edge.
                if (tFraction < 0.9999f)
                {
                    PushProfile(LerpPoint(point1, point2, tFraction));
                }

                while (t < end)
                {
                    point1 = new Vector3(MathF.Cos(angle) * scale, MathF.Sin(angle) * scale, t);
                    PushSplitPoints(point1, split);
                    PushProfile(point1);
                    t += tStep;
                    angle += angleStep;
                }

                point2 = new Vector3(MathF.Cos(angle) * scale, MathF.Sin(angle) * scale, t);
                tFraction = (end - (t - tStep)) * sides;
                if (tFraction > 0.0001f)
                {
                    var endPoint = LerpPoint(point1, point2, tFraction);
                    PushSplitPoints(endPoint, split);
                    PushProfile(endPoint);
                }

                // If we're sliced, the profile is open.
                if ((end - begin) * angleScale < 0.99f)
                {
                    _profileOpen = true;
                    if (volume.Hollow <= 0)
                    {
                        // Put the center point if not hollow.
                        PushProfile(Vector3.Zero);
                    }
                }
                else
                {
                    _profileOpen = false;
                }
            }

            private void PushSplitPoints(Vector3 next, int split)
            {
                if (_profileCount == 0)
                {
                    return;
                }

                var previous = _profile[_profileCount - 1];
                for (var index = 0; index < split; index++)
                {
                    PushProfile((next - previous) * (1.0f / (split + 1) * (index + 1)) + previous);
                }
            }

            /// <summary>
            /// LLProfile::addHole: an independent hole ring with its own side count and offset, scaled by
            /// the box hollow (texture coordinate included) and reversed so caps can walk outer then inner.
            /// </summary>
            private void AddHole(in VolumeParams volume, bool flat, float sides, float offset, float boxHollow, float angleScale, int split)
            {
                _totalOut = _profileCount;
                GenProfileNGon(volume, (int)MathF.Floor(sides), offset, angleScale, split);
                AddFace(_totalOut, _profileCount - _totalOut, 0, FaceInnerSide, flat);
                var holeCount = _profileCount - _totalOut;
                EnsureCapacity(ref _hole, holeCount);
                for (var index = 0; index < holeCount; index++)
                {
                    _hole[index] = _profile[_totalOut + index] * boxHollow;
                }

                var reversed = holeCount - 1;
                for (var index = _totalOut; index < _profileCount; index++)
                {
                    _profile[index] = _hole[reversed--];
                }
            }

            /// <summary>LLProfile::generate.</summary>
            private bool GenerateProfile(in VolumeParams volume, bool pathOpen, float detail, int split, bool isSculpted, int sculptSize)
            {
                detail = MathF.Max(detail, 0f);
                _profileCount = 0;
                _faceCount = 0;
                _totalOut = 0;
                _profileOpen = false;
                var begin = volume.ProfileBegin;
                var end = volume.ProfileEnd;
                var hollow = volume.Hollow;
                if (begin > end - 0.01f)
                {
                    return false;
                }

                var faceNumber = 0;
                switch (volume.ProfileCurve & ProfileMask)
                {
                    case ProfileSquare:
                        {
                            GenProfileNGon(volume, 4, -0.375f, 1f, split);
                            if (pathOpen)
                            {
                                AddCap(FacePathBegin);
                            }

                            for (var side = (int)MathF.Floor(begin * 4f); side < (int)MathF.Floor(end * 4f + .999f); side++)
                            {
                                AddFace(faceNumber++ * (split + 1), split + 2, 1, FaceOuterSide0 << side, true);
                            }

                            // Scale by 4 to generate proper texture coordinates.
                            for (var index = 0; index < _profileCount; index++)
                            {
                                _profile[index].Z *= 4f;
                            }

                            if (hollow != 0)
                            {
                                switch (volume.ProfileCurve & HoleMask)
                                {
                                    case HoleTriangle:
                                        // "This offset is not correct, but we can't change it now."
                                        AddHole(volume, true, 3, -0.375f, hollow, 1f, split);
                                        break;
                                    case HoleCircle:
                                        AddHole(volume, false, MinDetailFaces * detail, -0.375f, hollow, 1f, 0);
                                        break;
                                    default:
                                        AddHole(volume, true, 4, -0.375f, hollow, 1f, split);
                                        break;
                                }
                            }

                            if (pathOpen)
                            {
                                _faces[0].Count = _profileCount;
                            }
                        }

                        break;
                    case ProfileIsoTri:
                    case ProfileRightTri:
                    case ProfileEqualTri:
                        {
                            GenProfileNGon(volume, 3, 0, 1f, split);
                            for (var index = 0; index < _profileCount; index++)
                            {
                                _profile[index].Z *= 3f;
                            }

                            if (pathOpen)
                            {
                                AddCap(FacePathBegin);
                            }

                            for (var side = (int)MathF.Floor(begin * 3f); side < (int)MathF.Floor(end * 3f + .999f); side++)
                            {
                                AddFace(faceNumber++ * (split + 1), split + 2, 1, FaceOuterSide0 << side, true);
                            }

                            if (hollow != 0)
                            {
                                // Swept triangles need smaller hollowness values, because the triangle
                                // doesn't fill the bounding box.
                                var triangleHollow = hollow / 2f;
                                switch (volume.ProfileCurve & HoleMask)
                                {
                                    case HoleCircle:
                                        AddHole(volume, false, MinDetailFaces * detail, 0, triangleHollow, 1f, 0);
                                        break;
                                    case HoleSquare:
                                        AddHole(volume, true, 4, 0, triangleHollow, 1f, split);
                                        break;
                                    default:
                                        AddHole(volume, true, 3, 0, triangleHollow, 1f, split);
                                        break;
                                }
                            }
                        }

                        break;
                    case ProfileCircle:
                        {
                            // A square hollow snaps the circle to a multiple of four sides so the
                            // corners line up.
                            var holeType = 0;
                            var circleDetail = MinDetailFaces * detail;
                            if (hollow != 0)
                            {
                                holeType = volume.ProfileCurve & HoleMask;
                                if (holeType == HoleSquare)
                                {
                                    circleDetail = MathF.Ceiling(circleDetail / 4.0f) * 4.0f;
                                }
                            }

                            var sides = (int)circleDetail;
                            if (isSculpted)
                            {
                                sides = sculptSize;
                            }

                            GenProfileNGon(volume, sides, 0f, 1f, 0);
                            if (pathOpen)
                            {
                                AddCap(FacePathBegin);
                            }

                            if (_profileOpen && hollow == 0)
                            {
                                AddFace(0, _profileCount - 1, 0, FaceOuterSide0, false);
                            }
                            else
                            {
                                AddFace(0, _profileCount, 0, FaceOuterSide0, false);
                            }

                            if (hollow != 0)
                            {
                                switch (holeType)
                                {
                                    case HoleSquare:
                                        AddHole(volume, true, 4, 0, hollow, 1f, split);
                                        break;
                                    case HoleTriangle:
                                        AddHole(volume, true, 3, 0, hollow, 1f, split);
                                        break;
                                    default:
                                        AddHole(volume, false, circleDetail, 0, hollow, 1f, 0);
                                        break;
                                }
                            }
                        }

                        break;
                    case ProfileCircleHalf:
                        {
                            // Half the faces of a circle, because it is only a half circle.
                            var holeType = 0;
                            var circleDetail = MinDetailFaces * detail * 0.5f;
                            if (hollow != 0)
                            {
                                holeType = volume.ProfileCurve & HoleMask;
                                if (holeType == HoleSquare)
                                {
                                    circleDetail = MathF.Ceiling(circleDetail / 2.0f) * 2.0f;
                                }
                            }

                            GenProfileNGon(volume, (int)MathF.Floor(circleDetail), 0.5f, 0.5f, 0);
                            if (pathOpen)
                            {
                                AddCap(FacePathBegin);
                            }

                            if (_profileOpen && hollow == 0)
                            {
                                AddFace(0, _profileCount - 1, 0, FaceOuterSide0, false);
                            }
                            else
                            {
                                AddFace(0, _profileCount, 0, FaceOuterSide0, false);
                            }

                            if (hollow != 0)
                            {
                                switch (holeType)
                                {
                                    case HoleSquare:
                                        AddHole(volume, true, 2, 0.5f, hollow, 0.5f, split);
                                        break;
                                    case HoleTriangle:
                                        AddHole(volume, true, 3, 0.5f, hollow, 0.5f, split);
                                        break;
                                    default:
                                        AddHole(volume, false, circleDetail, 0.5f, hollow, 0.5f, 0);
                                        break;
                                }
                            }

                            // Special case for the openness of a sphere.
                            if (volume.ProfileEnd - volume.ProfileBegin < 1f)
                            {
                                _profileOpen = true;
                            }
                            else if (hollow == 0)
                            {
                                _profileOpen = false;
                                PushProfile(_profile[0]);
                            }
                        }

                        break;
                    default:
                        return false;
                }

                if (pathOpen)
                {
                    AddCap(FacePathEnd);
                }

                if (_profileOpen)
                {
                    // Interior edge caps.
                    AddFace(_profileCount - 1, 2, 0.5f, FaceProfileBegin, true);
                    if (hollow != 0)
                    {
                        AddFace(_totalOut - 1, 2, 0.5f, FaceProfileEnd, true);
                    }
                    else
                    {
                        AddFace(_profileCount - 2, 2, 0.5f, FaceProfileEnd, true);
                    }
                }

                return true;
            }

            // ---- LLPath -------------------------------------------------------------------------

            private ref PathPoint AppendPath()
            {
                if (_pathCount == _path.Length)
                {
                    Array.Resize(ref _path, _path.Length * 2);
                }

                return ref _path[_pathCount++];
            }

            /// <summary>LLPath::generate.</summary>
            private void GeneratePath(in VolumeParams volume, float detail, int split, bool isSculpted, int sculptSize)
            {
                detail = MathF.Max(detail, 0f);
                _pathCount = 0;
                _pathOpen = true;
                switch (volume.PathCurve & PathMask)
                {
                    default:
                        {
                            // LL_PCODE_PATH_LINE (and the unsimulated flexible path): take the begin/end
                            // twist into account for detail.
                            var pointCount = (int)MathF.Floor(MathF.Abs(volume.TwistBegin - volume.Twist) * 3.5f * (detail - 0.5f)) + 2;
                            if (pointCount < split + 2)
                            {
                                pointCount = split + 2;
                            }

                            var step = 1.0f / (pointCount - 1);
                            var startScale = volume.BeginScale;
                            var endScale = volume.EndScale;
                            for (var index = 0; index < pointCount; index++)
                            {
                                var t = Lerp(volume.PathBegin, volume.PathEnd, index * step);
                                ref var point = ref AppendPath();
                                point.Position = new Vector3(
                                    Lerp(0f, volume.ShearX, t),
                                    Lerp(0f, volume.ShearY, t),
                                    t - 0.5f);
                                var twist = Lerp(MathF.PI * volume.TwistBegin, MathF.PI * volume.Twist, t);
                                var cosine = MathF.Cos(twist);
                                var sine = MathF.Sin(twist);
                                point.AxisX = new Vector3(cosine, sine, 0f);
                                point.AxisY = new Vector3(-sine, cosine, 0f);
                                point.Scale = new Vector2(
                                    Lerp(startScale.X, endScale.X, t),
                                    Lerp(startScale.Y, endScale.Y, t));
                                point.TextureT = t;
                            }
                        }

                        break;
                    case PathCircle:
                        {
                            // Increase the detail as the revolutions and twist increase.
                            var twistMagnitude = MathF.Abs(volume.TwistBegin - volume.Twist);
                            var sides = (int)MathF.Floor(MathF.Floor(MinDetailFaces * detail + twistMagnitude * 3.5f * (detail - 0.5f)) * volume.Revolutions);
                            if (isSculpted)
                            {
                                sides = Math.Max(sculptSize, 1);
                            }

                            if (sides > 0)
                            {
                                GenPathNGon(volume, sides);
                            }
                        }

                        break;
                    case PathCircle2:
                        {
                            GenPathNGon(volume, (int)MathF.Floor(MinDetailFaces * detail));
                            var toggle = 0.5f;
                            for (var index = 0; index < _pathCount; index++)
                            {
                                _path[index].Position.X = toggle;
                                toggle = toggle == 0.5f ? -0.5f : 0.5f;
                            }
                        }

                        break;
                    case PathTest:
                        {
                            const int PointCount = 5;
                            var step = 1.0f / (PointCount - 1);
                            for (var index = 0; index < PointCount; index++)
                            {
                                var t = index * step;
                                ref var point = ref AppendPath();
                                point.Position = new Vector3(
                                    0f,
                                    Lerp(0f, -MathF.Sin(MathF.PI * volume.Twist * t) * 0.5f, t),
                                    Lerp(-0.5f, MathF.Cos(MathF.PI * volume.Twist * t) * 0.5f, t));
                                point.Scale = new Vector2(Lerp(1f, volume.ScaleX, t), Lerp(1f, volume.ScaleY, t));
                                point.TextureT = t;
                                var angle = MathF.PI * volume.Twist * t;
                                point.AxisX = Vector3.UnitX;
                                point.AxisY = new Vector3(0f, MathF.Cos(angle), MathF.Sin(angle));
                            }
                        }

                        break;
                }

                if (volume.Twist != volume.TwistBegin)
                {
                    _pathOpen = true;
                }
            }

            /// <summary>LLPath::genNGon: a circular path starting at (1, 0, 0), counterclockwise in XZ.</summary>
            private void GenPathNGon(in VolumeParams volume, int sides, float endScale = 1f, float twistScale = 1f)
            {
                ReadOnlySpan<float> tableScale = [1f, 1f, 1f, 0.5f, 0.707107f, 0.53f, 0.525f, 0.5f];
                var revolutions = volume.Revolutions;
                var skew = volume.Skew;
                var skewMagnitude = MathF.Abs(skew);
                var holeX = volume.ScaleX * (1.0f - skewMagnitude);
                var holeY = volume.ScaleY;

                // Taper begin/end for x and y; negative means taper the beginning.
                var taperXBegin = 1.0f;
                var taperXEnd = 1.0f - volume.TaperX;
                var taperYBegin = 1.0f;
                var taperYEnd = 1.0f - volume.TaperY;
                if (taperXEnd > 1.0f)
                {
                    taperXBegin = 2.0f - taperXEnd;
                    taperXEnd = 1.0f;
                }

                if (taperYEnd > 1.0f)
                {
                    taperYBegin = 2.0f - taperYEnd;
                    taperYEnd = 1.0f;
                }

                var radiusStart = 0.5f;
                if (sides < 8)
                {
                    radiusStart = tableScale[sides];
                }

                // Scale the radius to take the hole size into account.
                radiusStart *= 1.0f - holeY;
                var radiusEnd = radiusStart;
                var radiusOffset = volume.RadiusOffset;
                if (radiusOffset < 0f)
                {
                    radiusStart *= 1f + radiusOffset;
                }
                else
                {
                    radiusEnd *= 1f - radiusOffset;
                }

                _pathOpen = volume.PathEnd * endScale - volume.PathBegin < 1.0f
                    || skewMagnitude > 0.001f
                    || MathF.Abs(taperXEnd - taperXBegin) > 0.001f
                    || MathF.Abs(taperYEnd - taperYBegin) > 0.001f
                    || MathF.Abs(radiusEnd - radiusStart) > 0.001f;

                var twistBegin = volume.TwistBegin * twistScale;
                var twistEnd = volume.Twist * twistScale;
                var context = new CirclePathContext(
                    revolutions,
                    skew,
                    holeX,
                    holeY,
                    taperXBegin,
                    taperXEnd,
                    taperYBegin,
                    taperYEnd,
                    radiusStart,
                    radiusEnd,
                    twistBegin,
                    twistEnd,
                    volume.ShearX,
                    volume.ShearY);

                // One point first so the path begins at the cut.
                var step = 1.0f / sides;
                var t = volume.PathBegin;
                AppendCirclePoint(context, t);
                t += step;

                // Snap to a quantized parameter, so that the cut does not affect most sample points.
                t = (int)(t * sides) / (float)sides;
                while (t < volume.PathEnd)
                {
                    AppendCirclePoint(context, t);
                    t += step;
                }

                // One final pass for the end cut.
                AppendCirclePoint(context, volume.PathEnd);
            }

            private void AppendCirclePoint(in CirclePathContext context, float t)
            {
                ref var point = ref AppendPath();
                var angle = 2.0f * MathF.PI * context.Revolutions * t;
                var radius = Lerp(context.RadiusStart, context.RadiusEnd, t);
                var cosine = MathF.Cos(angle) * radius;
                var sine = MathF.Sin(angle) * radius;
                point.Position = new Vector3(
                    0 + Lerp(0f, context.ShearX, sine) + Lerp(-context.Skew, context.Skew, t) * 0.5f,
                    cosine + Lerp(0f, context.ShearY, sine),
                    sine);
                point.Scale = new Vector2(
                    context.HoleX * Lerp(context.TaperXBegin, context.TaperXEnd, t),
                    context.HoleY * Lerp(context.TaperYBegin, context.TaperYEnd, t));
                point.TextureT = t;

                // rot = twist (about Z) then the revolution angle about the path axis (X), row-vector order.
                var twist = Lerp(context.TwistBegin, context.TwistEnd, t) * 2.0f * MathF.PI - MathF.PI;
                var twistCosine = MathF.Cos(twist);
                var twistSine = MathF.Sin(twist);
                var angleCosine = MathF.Cos(angle);
                var angleSine = MathF.Sin(angle);
                point.AxisX = new Vector3(twistCosine, twistSine * angleCosine, twistSine * angleSine);
                point.AxisY = new Vector3(-twistSine, twistCosine * angleCosine, twistCosine * angleSine);
            }

            private readonly record struct CirclePathContext(
                float Revolutions,
                float Skew,
                float HoleX,
                float HoleY,
                float TaperXBegin,
                float TaperXEnd,
                float TaperYBegin,
                float TaperYEnd,
                float RadiusStart,
                float RadiusEnd,
                float TwistBegin,
                float TwistEnd,
                float ShearX,
                float ShearY);

            /// <summary>
            /// Replaces the authored line with the simulated section chain (LLDynamicPath, always open).
            /// Simulated points are in unscaled prim-local meters, so they are divided by the object scale
            /// that objectTransform reapplies.
            /// </summary>
            /// <summary>Whether the last <see cref="BuildFlexiblePath"/> stepped the simulation (false: cached path).</summary>
            public bool LastPathStepped { get; private set; }

            public bool BuildFlexiblePath(
                WorldSceneObject worldObject,
                in VolumeParams volume,
                Matrix4x4 objectTransform,
                WorldFlexibleFrame frame)
            {
                if (Matrix4x4.Decompose(objectTransform, out var scale, out var rotation, out var position) == false
                    || float.IsFinite(scale.X + scale.Y + scale.Z) == false)
                {
                    return false;
                }

                var shape = new WorldFlexibleShape(
                    volume.BeginScale,
                    volume.EndScale,
                    volume.TwistBegin * MathF.PI,
                    volume.Twist * MathF.PI);
                Span<WorldFlexiblePathPoint> points = stackalloc WorldFlexiblePathPoint[WorldFlexibleSimulator.MaximumPathPoints];
                var simulateStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                var pointCount = frame.Simulator.Simulate(
                    worldObject.Id,
                    worldObject.Flexible ?? WorldFlexibleParameters.Default,
                    shape,
                    position,
                    rotation,
                    scale,
                    Vector3.Distance(frame.CameraPosition, position),
                    frame.Wind,
                    frame.TimeSeconds,
                    points,
                    // doIdleUpdate staggers a linkset by its root's id so its prims update together.
                    worldObject.ParentLocalId != 0 ? worldObject.ParentLocalId : worldObject.LocalId,
                    out var stepped);
                LastPathStepped = stepped;
                Interlocked.Add(ref s_flexibleSimulateTicks, System.Diagnostics.Stopwatch.GetTimestamp() - simulateStarted);
                if (pointCount < 2)
                {
                    return false;
                }

                var safeScale = Vector3.Max(Vector3.Abs(scale), new Vector3(0.001f));
                _pathCount = 0;
                _pathOpen = true;
                for (var index = 0; index < pointCount; index++)
                {
                    var simulated = points[index];
                    ref var point = ref AppendPath();
                    point.Position = simulated.Position / safeScale;
                    point.AxisX = Vector3.Transform(Vector3.UnitX, simulated.Rotation) / safeScale;
                    point.AxisY = Vector3.Transform(Vector3.UnitY, simulated.Rotation) / safeScale;
                    point.Scale = simulated.Scale;
                    point.TextureT = simulated.TextureT;
                }

                return true;
            }

            // ---- LLVolumeFace ---------------------------------------------------------------------

            /// <summary>
            /// LLVolume::createVolumeFaces + LLVolumeFace::create, emitting each face with its volume face
            /// index as the material slot.
            /// </summary>
            /// <summary>
            /// Appends every face. With <paramref name="checksArea"/> it stops with false at the first face that is no
            /// proper surface (<see cref="HasSaneArea"/>).
            /// </summary>
            public bool EmitFaces(
                List<WorldVertex> vertices,
                List<uint> indices,
                in VolumeParams volume,
                byte sculptType,
                Matrix4x4 transform,
                int firstMaterialSlot,
                int materialCount,
                bool checksArea = false)
            {
                var normalTransform = Matrix4x4.Invert(transform, out var inverseTransform)
                    ? Matrix4x4.Transpose(inverseTransform)
                    : Matrix4x4.Identity;
                for (var faceIndex = 0; faceIndex < _faceCount; faceIndex++)
                {
                    var face = _faces[faceIndex];
                    var typeMask = 0;
                    var numS = face.Count;
                    if (volume.Hollow > 0)
                    {
                        typeMask |= HollowMask;
                    }

                    if (_profileOpen)
                    {
                        typeMask |= OpenMask;
                    }

                    if (face.Cap)
                    {
                        typeMask |= CapMask | (face.FaceId == FacePathBegin ? TopMask : BottomMask);
                    }
                    else if ((face.FaceId & (FaceProfileBegin | FaceProfileEnd)) != 0)
                    {
                        typeMask |= FlatMask | EndMask;
                    }
                    else
                    {
                        typeMask |= SideMask;
                        if (face.Flat)
                        {
                            typeMask |= FlatMask;
                        }

                        if ((face.FaceId & FaceInnerSide) != 0)
                        {
                            typeMask |= InnerMask;
                            if (face.Flat && numS > 2)
                            {
                                // Flat inner faces duplicate their corner vertices for hard normals.
                                numS *= 2;
                            }
                        }
                        else
                        {
                            typeMask |= OuterMask;
                        }
                    }

                    var built = (typeMask & CapMask) != 0
                        ? CreateCap(volume, face, typeMask)
                        : CreateSide(volume, face, typeMask, numS, sculptType);
                    if (built)
                    {
                        if (checksArea && HasSaneArea() == false)
                        {
                            return false;
                        }

                        AppendFace(vertices, indices, transform, normalTransform, MaterialSlot(firstMaterialSlot, materialCount, faceIndex));
                    }
                }

                return true;
            }

            /// <summary>
            /// validate_sculpt_geometry (llvolume.cpp:3170-3239): a sculpt covers about as much area as the box around it.
            /// A picture of noise makes a ball of overlapping triangles with many times that area, which costs a lot to
            /// draw and is mostly made to do harm. Unlike there, a face without any area passes: the end caps of a flat
            /// sculpt on a box path are one, and they hide nothing.
            /// </summary>
            private bool HasSaneArea()
            {
                if (_faceVertexCount < 3 || _faceIndexCount < 3)
                {
                    return true;
                }

                var minimum = new Vector3(float.MaxValue);
                var maximum = new Vector3(float.MinValue);
                for (var vertex = 0; vertex < _faceVertexCount; vertex++)
                {
                    minimum = Vector3.Min(minimum, _facePositions[vertex]);
                    maximum = Vector3.Max(maximum, _facePositions[vertex]);
                }

                var size = maximum - minimum;
                var box = 2f * (size.X * size.Y + size.X * size.Z + size.Y * size.Z);
                if (float.IsFinite(box) == false)
                {
                    return false;
                }

                if (box <= 1.1920929e-7f)
                {
                    return true;
                }

                var area = 0f;
                for (var index = 0; index + 2 < _faceIndexCount; index += 3)
                {
                    var corner = _facePositions[_faceIndices[index]];
                    area += Vector3.Cross(
                        _facePositions[_faceIndices[index + 1]] - corner,
                        _facePositions[_faceIndices[index + 2]] - corner).Length() * 0.5f;
                }

                return float.IsFinite(area) && area / box <= MaximumSculptAreaRatio;
            }

            private void ResetFace(int vertexCount, int indexCount)
            {
                EnsureCapacity(ref _facePositions, vertexCount);
                EnsureCapacity(ref _faceNormals, vertexCount);
                EnsureCapacity(ref _faceUvs, vertexCount);
                EnsureCapacity(ref _faceIndices, indexCount);
                _faceVertexCount = 0;
                _faceIndexCount = 0;
            }

            /// <summary>LLVolumeFace::createUnCutCubeCap: a (split+1)^2 grid on an uncut box's caps.</summary>
            private bool CreateUnCutCubeCap(in ProfileFace face, int typeMask)
            {
                var maxS = _profileCount;
                var maxT = _pathCount;
                var gridSize = (_profileCount - 1) / 4;
                if (gridSize < 1)
                {
                    return false;
                }

                var top = (typeMask & TopMask) != 0;
                var offset = top ? (maxT - 1) * maxS : face.Index;
                Span<Vector3> cornerPositions = stackalloc Vector3[4];
                Span<Vector2> cornerUvs = stackalloc Vector2[4];
                for (var corner = 0; corner < 4; corner++)
                {
                    cornerPositions[corner] = _mesh[offset + gridSize * corner];
                    var profilePoint = _profile[gridSize * corner];
                    cornerUvs[corner] = new Vector2(profilePoint.X + 0.5f, 0.5f - profilePoint.Y);
                }

                var normal = Vector3.Cross(cornerPositions[1] - cornerPositions[0], cornerPositions[2] - cornerPositions[1]);
                normal = normal.LengthSquared() > 0f ? Vector3.Normalize(normal) : Vector3.UnitZ;
                if (top == false)
                {
                    normal = -normal;
                }
                else
                {
                    // Swap the UVs on the U axis for the top face.
                    (cornerUvs[0], cornerUvs[3]) = (cornerUvs[3], cornerUvs[0]);
                    (cornerUvs[1], cornerUvs[2]) = (cornerUvs[2], cornerUvs[1]);
                }

                var size = (gridSize + 1) * (gridSize + 1);
                ResetFace(size, gridSize * gridSize * 6);
                for (var gx = 0; gx < gridSize + 1; gx++)
                {
                    for (var gy = 0; gy < gridSize + 1; gy++)
                    {
                        // LerpPlanarVertex(corners[0], corners[1], corners[3], gx/grid, gy/grid).
                        var coefficient01 = (float)gx / gridSize;
                        var coefficient02 = (float)gy / gridSize;
                        var vertex = _faceVertexCount++;
                        _facePositions[vertex] = (cornerPositions[1] - cornerPositions[0]) * coefficient01
                            + (cornerPositions[3] - cornerPositions[0]) * coefficient02
                            + cornerPositions[0];
                        _faceUvs[vertex] = cornerUvs[0]
                            + (cornerUvs[1] - cornerUvs[0]) * coefficient01
                            + (cornerUvs[3] - cornerUvs[0]) * coefficient02;
                        _faceNormals[vertex] = normal;
                    }
                }

                ReadOnlySpan<int> pattern = [0, 1, gridSize + 1 + 1, gridSize + 1 + 1, gridSize + 1, 0];
                for (var gx = 0; gx < gridSize; gx++)
                {
                    for (var gy = 0; gy < gridSize; gy++)
                    {
                        var baseIndex = gy * (gridSize + 1) + gx;
                        if (top)
                        {
                            for (var index = 5; index >= 0; index--)
                            {
                                _faceIndices[_faceIndexCount++] = baseIndex + pattern[index];
                            }
                        }
                        else
                        {
                            for (var index = 0; index < 6; index++)
                            {
                                _faceIndices[_faceIndexCount++] = baseIndex + pattern[index];
                            }
                        }
                    }
                }

                return true;
            }

            /// <summary>
            /// LLVolumeFace::createCap: a flat cap from the first (bottom) or last (top) path row. Solid caps
            /// fan around a center vertex; hollow caps walk the outer ring and the reversed hole ring with the
            /// official two-pointer triangulation.
            /// </summary>
            private bool CreateCap(in VolumeParams volume, in ProfileFace face, int typeMask)
            {
                if ((typeMask & HollowMask) == 0
                    && (typeMask & OpenMask) == 0
                    && volume.PathBegin == 0.0f
                    && volume.PathEnd == 1.0f
                    && volume.ProfileCurve == ProfileSquare
                    && volume.PathCurve == PathLine)
                {
                    return CreateUnCutCubeCap(face, typeMask);
                }

                var profileCount = _profileCount;
                if (profileCount < 3)
                {
                    return false;
                }

                var solid = (typeMask & HollowMask) == 0 && (typeMask & OpenMask) == 0;
                var numVertices = profileCount;
                var numIndices = (profileCount - 2) * 3;
                ResetFace(numVertices + 1, numIndices + 3);
                var maxS = _profileCount;
                var maxT = _pathCount;
                var top = (typeMask & TopMask) != 0;
                var offset = top ? (maxT - 1) * maxS : face.Index;
                var minimum = _mesh[offset];
                var maximum = minimum;
                var firstProfile = _profile[0];
                var minimumUv = top
                    ? new Vector2(firstProfile.X + 0.5f, firstProfile.Y + 0.5f)
                    : new Vector2(firstProfile.X + 0.5f, 0.5f - firstProfile.Y);
                var maximumUv = minimumUv;
                for (var index = 0; index < numVertices; index++)
                {
                    var profilePoint = _profile[index];
                    // The bottom cap mirrors V.
                    var uv = top
                        ? new Vector2(profilePoint.X + 0.5f, profilePoint.Y + 0.5f)
                        : new Vector2(profilePoint.X + 0.5f, 0.5f - profilePoint.Y);
                    var position = _mesh[offset + index];
                    minimum = Vector3.Min(minimum, position);
                    maximum = Vector3.Max(maximum, position);
                    minimumUv = Vector2.Min(minimumUv, uv);
                    maximumUv = Vector2.Max(maximumUv, uv);
                    _facePositions[index] = position;
                    _faceUvs[index] = uv;
                }

                _faceVertexCount = numVertices;
                if (solid)
                {
                    _facePositions[numVertices] = (minimum + maximum) * 0.5f;
                    _faceUvs[numVertices] = (minimumUv + maximumUv) * 0.5f;
                    numVertices++;
                    _faceVertexCount = numVertices;
                }

                if ((typeMask & HollowMask) != 0)
                {
                    var point1 = 0;
                    var point2 = numVertices - 1;
                    while (point2 - point1 > 1)
                    {
                        // Use the untransformed profile distances.
                        var p1 = _profile[point1];
                        var p2 = _profile[point2];
                        var pa = _profile[point1 + 1];
                        var pb = _profile[point2 - 1];
                        var area1a2 = (p1.X * pa.Y - pa.X * p1.Y) + (pa.X * p2.Y - p2.X * pa.Y) + (p2.X * p1.Y - p1.X * p2.Y);
                        var area1ba = (p1.X * pb.Y - pb.X * p1.Y) + (pb.X * pa.Y - pa.X * pb.Y) + (pa.X * p1.Y - p1.X * pa.Y);
                        var area21b = (p2.X * p1.Y - p1.X * p2.Y) + (p1.X * pb.Y - pb.X * p1.Y) + (pb.X * p2.Y - p2.X * pb.Y);
                        var area2ab = (p2.X * pa.Y - pa.X * p2.Y) + (pa.X * pb.Y - pb.X * pa.Y) + (pb.X * p2.Y - p2.X * pb.Y);
                        var triangle1a2 = area1a2 >= 0 && area2ab >= 0;
                        var triangle21b = area21b >= 0 && area1ba >= 0;
                        bool useTriangle1a2;
                        if (triangle1a2 == false)
                        {
                            useTriangle1a2 = false;
                        }
                        else if (triangle21b == false)
                        {
                            useTriangle1a2 = true;
                        }
                        else
                        {
                            var d1 = p1 - pa;
                            var d2 = p2 - pb;
                            useTriangle1a2 = Vector3.Dot(d1, d1) < Vector3.Dot(d2, d2);
                        }

                        if (top)
                        {
                            if (useTriangle1a2)
                            {
                                AddFaceTriangle(point1, point1 + 1, point2);
                                point1++;
                            }
                            else
                            {
                                AddFaceTriangle(point1, point2 - 1, point2);
                                point2--;
                            }
                        }
                        else
                        {
                            // Flipped backfacing from the top.
                            if (useTriangle1a2)
                            {
                                AddFaceTriangle(point1, point2, point1 + 1);
                                point1++;
                            }
                            else
                            {
                                AddFaceTriangle(point1, point2, point2 - 1);
                                point2--;
                            }
                        }
                    }
                }
                else
                {
                    // Not hollow: a triangle fan around the last vertex (the center).
                    for (var index = 0; index < numVertices - 2; index++)
                    {
                        if (top)
                        {
                            AddFaceTriangle(numVertices - 1, index, index + 1);
                        }
                        else
                        {
                            AddFaceTriangle(numVertices - 1, index + 1, index);
                        }
                    }
                }

                if (_faceIndexCount < 3)
                {
                    return false;
                }

                var normal = Vector3.Cross(
                    _facePositions[_faceIndices[1]] - _facePositions[_faceIndices[0]],
                    _facePositions[_faceIndices[2]] - _facePositions[_faceIndices[0]]);
                if (Vector3.Dot(normal, normal) > ApproximatelyZero)
                {
                    normal = Vector3.Normalize(normal);
                }
                else
                {
                    // Degenerate: make up a value.
                    normal = normal.Z >= 0 ? Vector3.UnitZ : -Vector3.UnitZ;
                }

                _faceNormals.AsSpan(0, _faceVertexCount).Fill(normal);
                return true;
            }

            private void AddFaceTriangle(int a, int b, int c)
            {
                _faceIndices[_faceIndexCount++] = a;
                _faceIndices[_faceIndexCount++] = b;
                _faceIndices[_faceIndexCount++] = c;
            }

            /// <summary>
            /// LLVolumeFace::createSide: one outer, inner or profile-cut face over every path row, with the
            /// official (BL,TR,TL)/(BL,BR,TR) winding, accumulated normals and the wrap/stitch rules.
            /// </summary>
            private bool CreateSide(in VolumeParams volume, in ProfileFace face, int typeMask, int numS, byte sculptType)
            {
                var numT = _pathCount;
                if (numS < 2 || numT < 2)
                {
                    return false;
                }

                var flat = (typeMask & FlatMask) != 0;
                var stitching = sculptType & 0x07;
                var sculptInvert = (sculptType & 0x40) != 0;
                var sculptMirror = (sculptType & 0x80) != 0;
                var reverseHorizontal = sculptInvert ? !sculptMirror : sculptMirror;
                var maxS = _profileCount;
                var beginS = face.Index;
                var numVertices = numS * numT;
                var numIndices = (numS - 1) * (numT - 1) * 6;
                ResetFace(numVertices, numIndices);
                var beginTexture = MathF.Floor(_profile[beginS].Z);
                var innerFlat = (typeMask & InnerMask) != 0 && flat && numS > 2;
                var sourceS = innerFlat ? numS / 2 : numS;
                var endFace = (typeMask & EndMask) != 0;
                var vertex = 0;
                for (var t = 0; t < numT; t++)
                {
                    var tt = _path[t].TextureT;
                    for (var s = 0; s < sourceS; s++)
                    {
                        float ss;
                        if (endFace)
                        {
                            ss = s != 0 ? 1f : 0f;
                        }
                        else
                        {
                            var profileIndex = beginS + s;
                            if (profileIndex >= _profileCount)
                            {
                                ss = flat ? 1f - beginTexture : 1f;
                            }
                            else if (flat == false)
                            {
                                ss = _profile[profileIndex].Z;
                            }
                            else
                            {
                                ss = _profile[profileIndex].Z - beginTexture;
                            }
                        }

                        if (reverseHorizontal)
                        {
                            ss = 1f - ss;
                        }

                        // A face that runs past the end of the profile wraps to the start of its row.
                        var meshIndex = beginS + s >= maxS
                            ? beginS + s + maxS * (t - 1)
                            : beginS + s + maxS * t;
                        _facePositions[vertex] = _mesh[meshIndex];
                        _faceUvs[vertex] = new Vector2(ss, tt);
                        vertex++;
                        if (innerFlat && s > 0)
                        {
                            _facePositions[vertex] = _mesh[meshIndex];
                            _faceUvs[vertex] = new Vector2(ss, tt);
                            vertex++;
                        }
                    }

                    if (innerFlat)
                    {
                        var s = (typeMask & OpenMask) != 0 ? sourceS - 1 : 0;
                        var meshIndex = beginS + s + maxS * t;
                        _facePositions[vertex] = _mesh[meshIndex];
                        _faceUvs[vertex] = new Vector2(_profile[beginS + s].Z - beginTexture, tt);
                        vertex++;
                    }
                }

                _faceVertexCount = vertex;
                for (var t = 0; t < numT - 1; t++)
                {
                    for (var s = 0; s < numS - 1; s++)
                    {
                        _faceIndices[_faceIndexCount++] = s + numS * t;             // bottom left
                        _faceIndices[_faceIndexCount++] = s + 1 + numS * (t + 1);   // top right
                        _faceIndices[_faceIndexCount++] = s + numS * (t + 1);       // top left
                        _faceIndices[_faceIndexCount++] = s + numS * t;             // bottom left
                        _faceIndices[_faceIndexCount++] = s + 1 + numS * t;         // bottom right
                        _faceIndices[_faceIndexCount++] = s + 1 + numS * (t + 1);   // top right
                    }
                }

                var positions = _facePositions;
                var normals = _faceNormals.AsSpan(0, numVertices);
                normals.Clear();
                var triangleCount = _faceIndexCount / 3;
                for (var triangle = 0; triangle < triangleCount; triangle++)
                {
                    var i0 = _faceIndices[triangle * 3];
                    var i1 = _faceIndices[triangle * 3 + 1];
                    var i2 = _faceIndices[triangle * 3 + 2];
                    var origin = positions[i0];
                    var normal = Vector3.Cross(origin - positions[i1], origin - positions[i2]);
                    normals[i0] += normal;
                    normals[i1] += normal;
                    normals[i2] += normal;

                    // Even out quad contributions: the shared top-right corner gets the normal twice.
                    if (triangle % 2 == 0)
                    {
                        normals[i1] += normal;
                    }
                    else
                    {
                        normals[i2] += normal;
                    }
                }

                // Adjust normals based on wrapping and stitching.
                var bottomDelta = positions[0] - positions[numS * (numT - 2)];
                var bottomConverges = Vector3.Dot(bottomDelta, bottomDelta) < 0.000001f;
                var topDelta = positions[numS - 1] - positions[numS * (numT - 2) + numS - 1];
                var topConverges = Vector3.Dot(topDelta, topDelta) < 0.000001f;
                if (_splitRemoved == true && numT == 2)
                {
                    // With two rows the official test compares the first row with itself and so skips the wrap
                    // on S, which would crease a round hole at the profile seam. The split mesh has three rows
                    // and wraps; do what it does.
                    bottomConverges = false;
                    topConverges = false;
                }

                if (stitching == 0)
                {
                    if (_pathOpen == false)
                    {
                        // Wrap normals on T.
                        for (var index = 0; index < numS; index++)
                        {
                            var sum = normals[index] + normals[numS * (numT - 1) + index];
                            normals[index] = sum;
                            normals[numS * (numT - 1) + index] = sum;
                        }
                    }

                    if (_profileOpen == false && bottomConverges == false)
                    {
                        // Wrap normals on S.
                        for (var index = 0; index < numT; index++)
                        {
                            var sum = normals[numS * index] + normals[numS * index + numS - 1];
                            normals[numS * index] = sum;
                            normals[numS * index + numS - 1] = sum;
                        }
                    }

                    if (volume.PathCurve == PathCircle && (volume.ProfileCurve & ProfileMask) == ProfileCircleHalf)
                    {
                        if (bottomConverges)
                        {
                            // All lower S have the same normal.
                            for (var index = 0; index < numT; index++)
                            {
                                normals[numS * index] = Vector3.UnitX;
                            }
                        }

                        if (topConverges)
                        {
                            // All upper S have the same normal.
                            for (var index = 0; index < numT; index++)
                            {
                                normals[numS * index + numS - 1] = -Vector3.UnitX;
                            }
                        }
                    }
                }
                else
                {
                    var averagePoles = stitching == 1;
                    var wrapS = stitching is 1 or 2 or 4;
                    var wrapT = stitching == 2;
                    if (averagePoles)
                    {
                        var average = Vector3.Zero;
                        for (var index = 0; index < numS; index++)
                        {
                            average += normals[index];
                        }

                        normals[..numS].Fill(average);
                        average = Vector3.Zero;
                        var lastRow = numS * (numT - 1);
                        for (var index = 0; index < numS; index++)
                        {
                            average += normals[lastRow + index];
                        }

                        normals.Slice(lastRow, numS).Fill(average);
                    }

                    if (wrapS)
                    {
                        for (var index = 0; index < numT; index++)
                        {
                            var sum = normals[numS * index] + normals[numS * index + numS - 1];
                            normals[numS * index] = sum;
                            normals[numS * index + numS - 1] = sum;
                        }
                    }

                    if (wrapT)
                    {
                        for (var index = 0; index < numS; index++)
                        {
                            var sum = normals[index] + normals[numS * (numT - 1) + index];
                            normals[index] = sum;
                            normals[numS * (numT - 1) + index] = sum;
                        }
                    }
                }

                return true;
            }

            /// <summary>
            /// Transforms the built face into the output lists. Triangles with two coincident corners
            /// (the flat inner faces' duplicated corners, converged rows) have no area and are skipped.
            /// </summary>
            private void AppendFace(
                List<WorldVertex> vertices,
                List<uint> indices,
                Matrix4x4 transform,
                Matrix4x4 normalTransform,
                int materialSlot)
            {
                var vertexCount = _faceVertexCount;
                var firstVertex = vertices.Count;
                CollectionsMarshal.SetCount(vertices, firstVertex + vertexCount);
                var destination = CollectionsMarshal.AsSpan(vertices).Slice(firstVertex, vertexCount);
                for (var index = 0; index < vertexCount; index++)
                {
                    var localPosition = _facePositions[index];
                    var localNormal = _faceNormals[index];
                    if (localNormal.LengthSquared() < 1e-20f || float.IsFinite(localNormal.X + localNormal.Y + localNormal.Z) == false)
                    {
                        // A fully converged row has no triangle normals; point away from the volume center.
                        localNormal = localPosition.LengthSquared() > 1e-12f ? localPosition : Vector3.UnitZ;
                    }

                    var position = Vector3.Transform(localPosition, transform);
                    var normal = Vector3.TransformNormal(localNormal, normalTransform);
                    normal = SecondLifeCoordinates.ToRenderDirection(normal);
                    normal = normal.LengthSquared() > 1e-20f ? Vector3.Normalize(normal) : Vector3.UnitY;
                    destination[index] = new WorldVertex(
                        SecondLifeCoordinates.ToRenderPosition(position),
                        normal,
                        _faceUvs[index],
                        Vector4.One)
                    {
                        MaterialSlot = materialSlot,
                    };
                }

                var start = indices.Count;
                CollectionsMarshal.SetCount(indices, start + _faceIndexCount);
                var output = CollectionsMarshal.AsSpan(indices).Slice(start);
                var written = 0;
                var baseVertex = checked((uint)firstVertex);
                for (var index = 0; index + 2 < _faceIndexCount; index += 3)
                {
                    var a = _faceIndices[index];
                    var b = _faceIndices[index + 1];
                    var c = _faceIndices[index + 2];
                    var pa = _facePositions[a];
                    var pb = _facePositions[b];
                    var pc = _facePositions[c];
                    if (pa == pb || pb == pc || pa == pc)
                    {
                        continue;
                    }

                    output[written++] = baseVertex + (uint)a;
                    output[written++] = baseVertex + (uint)b;
                    output[written++] = baseVertex + (uint)c;
                }

                CollectionsMarshal.SetCount(indices, start + written);
            }

            private static void EnsureCapacity<T>(ref T[] buffer, int count)
            {
                if (buffer.Length < count)
                {
                    buffer = new T[Math.Max(count, buffer.Length * 2)];
                }
            }
        }
    }
}
