using System.Numerics;
using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.World
{
    internal static class WorldVolumeMeshBuilder
    {
        private const byte ProfileMask = 0x0F;
        private const byte PathMask = 0xF0;
        private const byte PathLine = 0x10;
        private const byte PathCircle = 0x20;
        private const byte PathCircle2 = 0x30;
        // LLDynamicPath replaces this curve with the simulated flexible section chain; before the
        // simulation the authored shape is a straight line (LLVolume selects LLDynamicPath at 0x80).
        private const byte PathFlexible = 0x80;
        private const float CutQuantum = 0.00002f;
        private const int MaximumTemplates = 1024;

        // Shared, bounded template cache. A template is the swept volume in prim-local render space with raw
        // face-slot indices; instances only transform positions/normals and remap material slots.
        private static readonly Lock s_templateGate = new();
        private static readonly Dictionary<PrimitiveTemplateKey, PrimitiveTemplate> s_templates = [];
        private static long s_templateHits;
        private static long s_templateMisses;
        private static long s_flexibleAddTicks;
        private static long s_flexibleSimulateTicks;
        private static long s_flexibleAddAllocBytes;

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
            float detail = 4f)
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
                    detail);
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
            float detail)
        {
            var profile = BuildProfile(parameters, ProfileDetailCount(parameters, detail));
            var flexible = IsFlexiblePath(parameters);
            var path = flexible && flexibleFrame is not null
                ? BuildFlexiblePath(worldObject, parameters, objectTransform, flexibleFrame) ?? BuildPath(parameters, PathDetailCount(parameters, detail))
                : BuildPath(parameters, PathDetailCount(parameters, detail));
            if (profile.Count < 2 || path.Count < 2)
            {
                return;
            }

            var profileType = (byte)(parameters.ProfileCurve & ProfileMask);
            var hollowType = (byte)(parameters.ProfileCurve & 0xF0);
            // LLVolumeParams::setHollow caps square holes inside circles and triangles at 0.7.
            var maximumHollow = hollowType == 0x20
                && profileType is 0x00 or 0x05 or 0x03 or 0x02 or 0x04
                ? 0.7f
                : 0.95f;
            var hollow = Math.Clamp(parameters.ProfileHollow * CutQuantum, 0, maximumHollow);
            // Swept triangles don't fill the bounding box, so the viewer halves their hole size.
            var holeScale = profileType is 0x02 or 0x03 or 0x04 ? hollow / 2f : hollow;
            // LLVolume assigns material faces by profile side: four for a box, three for a
            // triangle, and one for a swept circle/half-circle profile. The path-begin cap comes
            // first when the path is open, then the outer face(s), the single inner face, the
            // path-end cap, and the two profile cut faces.
            var faceCount = profileType switch
            {
                0x01 => 4,
                0x02 or 0x03 or 0x04 => 3,
                _ => 1,
            };
            var flatProfile = profileType is 0x01 or 0x02 or 0x03 or 0x04;
            var pathOpen = path.IsClosed == false;
            var outerFaceBase = pathOpen ? 1 : 0;
            var hasInner = hollow > 0.001f;
            var outer = new PositionGrid(path.Count, profile.Count);
            var inner = hasInner ? new PositionGrid(path.Count, profile.Count) : default;
            try
            {
                var innerFace = outerFaceBase + faceCount;
                var endCapFace = innerFace + (hasInner ? 1 : 0);
                var beginCutFace = endCapFace + (pathOpen ? 1 : 0);
                var endCutFace = beginCutFace + 1;
                for (var pathIndex = 0; pathIndex < path.Count; pathIndex++)
                {
                    var pathPoint = path[pathIndex];
                    for (var profileIndex = 0; profileIndex < profile.Count; profileIndex++)
                    {
                        var profilePoint = profile[profileIndex];
                        outer[pathIndex, profileIndex] = TransformProfilePoint(pathPoint, profilePoint);
                        if (hasInner)
                        {
                            var innerProfilePoint = HollowProfilePoint(parameters, profile, profileIndex, profilePoint);
                            inner[pathIndex, profileIndex] = TransformProfilePoint(pathPoint, innerProfilePoint * holeScale);
                        }
                    }
                }

                // LLVolumeFace::createSide shares vertices inside each face and accumulates the
                // adjacent quads' triangle normals, so curved sides shade smoothly instead of
                // showing one flat normal per quad. Flat profiles keep a separate face per side.
                var normalWidth = flatProfile ? 2 * (profile.Count - 1) : profile.Count;
                var normalCount = path.Count * normalWidth;
                Span<Vector3> outerSideNormals = normalCount <= 1024
                    ? stackalloc Vector3[normalCount]
                    : new Vector3[normalCount];
                FillSideNormals(outer, path.IsClosed, profile.IsClosed, flatProfile, inward: false, outerSideNormals, normalWidth);
                var innerNormalCount = hasInner ? normalCount : 0;
                Span<Vector3> innerSideNormals = innerNormalCount == 0
                    ? Span<Vector3>.Empty
                    : innerNormalCount <= 1024
                        ? stackalloc Vector3[innerNormalCount]
                        : new Vector3[innerNormalCount];
                if (hasInner)
                {
                    FillSideNormals(inner, path.IsClosed, profile.IsClosed, flatProfile, inward: true, innerSideNormals, normalWidth);
                }

                var normalTransform = Matrix4x4.Invert(objectTransform, out var inverseTransform)
                    ? Matrix4x4.Transpose(inverseTransform)
                    : Matrix4x4.Identity;
                for (var pathIndex = 0; pathIndex < path.Count - 1; pathIndex++)
                {
                    var normalRow = pathIndex * normalWidth;
                    var nextNormalRow = (pathIndex + 1) * normalWidth;
                    for (var profileIndex = 0; profileIndex < profile.Count - 1; profileIndex++)
                    {
                        var normalColumn = flatProfile ? profileIndex * 2 : profileIndex;
                        var profileStart = profile.FractionAt(profileIndex);
                        var profileEnd = profile.FractionAt(profileIndex + 1);
                        var u0 = profileStart;
                        var u1 = profileEnd;
                        if (flatProfile == true)
                        {
                            // Flat faces reset U at each profile side: floor(profileT) is the side start.
                            var startParameter = profileStart * faceCount;
                            var endParameter = profileEnd * faceCount;
                            var faceStart = MathF.Floor(startParameter);
                            u0 = startParameter - faceStart;
                            u1 = Math.Min(1f, endParameter - faceStart);
                        }

                        var outerFace = flatProfile == true
                            ? Math.Clamp((int)MathF.Floor(profileStart * faceCount), 0, faceCount - 1)
                            : 0;
                        var v0 = path[pathIndex].TextureT;
                        var v1 = path[pathIndex + 1].TextureT;
                        // LLVolume orders a side quad's vertices s + mNumS*t and emits (BL,TR,TL)
                        // then (BL,BR,TR). The old order pointed every outer side face inward.
                        AddSideQuad(
                            vertices,
                            indices,
                            outer[pathIndex, profileIndex],
                            outer[pathIndex, profileIndex + 1],
                            outer[pathIndex + 1, profileIndex + 1],
                            outer[pathIndex + 1, profileIndex],
                            new Vector2(u0, v0),
                            new Vector2(u1, v0),
                            new Vector2(u1, v1),
                            new Vector2(u0, v1),
                            Vector3.TransformNormal(outerSideNormals[normalRow + normalColumn], normalTransform),
                            Vector3.TransformNormal(outerSideNormals[normalRow + normalColumn + 1], normalTransform),
                            Vector3.TransformNormal(outerSideNormals[nextNormalRow + normalColumn + 1], normalTransform),
                            Vector3.TransformNormal(outerSideNormals[nextNormalRow + normalColumn], normalTransform),
                            objectTransform,
                            Vector4.One,
                            MaterialSlot(firstMaterialSlot, materialCount, outerFaceBase + outerFace),
                            inward: false);
                        if (hasInner)
                        {
                            AddSideQuad(
                                vertices,
                                indices,
                                inner[pathIndex, profileIndex],
                                inner[pathIndex, profileIndex + 1],
                                inner[pathIndex + 1, profileIndex + 1],
                                inner[pathIndex + 1, profileIndex],
                                new Vector2(u1, v0),
                                new Vector2(u0, v0),
                                new Vector2(u0, v1),
                                new Vector2(u1, v1),
                                Vector3.TransformNormal(innerSideNormals[normalRow + normalColumn], normalTransform),
                                Vector3.TransformNormal(innerSideNormals[normalRow + normalColumn + 1], normalTransform),
                                Vector3.TransformNormal(innerSideNormals[nextNormalRow + normalColumn + 1], normalTransform),
                                Vector3.TransformNormal(innerSideNormals[nextNormalRow + normalColumn], normalTransform),
                                objectTransform,
                                Vector4.One,
                                MaterialSlot(firstMaterialSlot, materialCount, innerFace),
                                inward: true);
                        }
                    }
                }

                if (pathOpen == true)
                {
                    AddPathCap(vertices, indices, outer, hasInner, inner, profile, parameters, holeScale, path, start: true, objectTransform, Vector4.One, MaterialSlot(firstMaterialSlot, materialCount, 0));
                    AddPathCap(vertices, indices, outer, hasInner, inner, profile, parameters, holeScale, path, start: false, objectTransform, Vector4.One, MaterialSlot(firstMaterialSlot, materialCount, endCapFace));
                }
                if (profile.IsClosed == false)
                {
                    var firstCutSlot = MaterialSlot(firstMaterialSlot, materialCount, beginCutFace);
                    var lastCutSlot = MaterialSlot(firstMaterialSlot, materialCount, endCutFace);
                    AddProfileCut(vertices, indices, outer, hasInner, inner, path, profileIndex: 0, objectTransform, Vector4.One, firstCutSlot);
                    AddProfileCut(vertices, indices, outer, hasInner, inner, path, profileIndex: profile.Count - 1, objectTransform, Vector4.One, lastCutSlot);
                }
            }
            finally
            {
                outer.Dispose();
                if (hasInner)
                {
                    inner.Dispose();
                }
            }
        }

        private static void AppendCachedTemplate(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            WorldPrimitiveParameters parameters,
            Matrix4x4 objectTransform,
            int firstMaterialSlot,
            int materialCount,
            float detail)
        {
            var key = new PrimitiveTemplateKey(parameters, detail);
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
                var built = BuildTemplate(worldObject, parameters, detail);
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
            float detail)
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
                detail);
            return new PrimitiveTemplate(templateVertices.ToArray(), templateIndices.ToArray());
        }

        private readonly record struct PrimitiveTemplateKey(WorldPrimitiveParameters Parameters, float Detail);

        private sealed record PrimitiveTemplate(WorldVertex[] Vertices, uint[] Indices);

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
            var parameters = EffectiveParameters(worldObject);
            var topology = (byte)(sculptMap.SculptType & 0x3F);
            if (topology is < 1 or > 4)
            {
                return;
            }

            SculptResolution(sculptMap.Width, sculptMap.Height, detail, out var requestedPath, out var requestedProfile);
            var profile = BuildProfile(parameters, requestedProfile);
            var path = BuildPath(parameters, requestedPath);
            if (profile.Count < 2 || path.Count < 2)
            {
                return;
            }

            var invert = (sculptMap.SculptType & 0x40) != 0;
            var mirror = (sculptMap.SculptType & 0x80) != 0;
            var reverseHorizontal = invert != mirror;
            var profileType = (byte)(parameters.ProfileCurve & ProfileMask);
            var flatProfile = profileType is 0x01 or 0x02 or 0x03 or 0x04;
            var faceCount = profileType switch
            {
                0x01 => 4,
                0x02 or 0x03 or 0x04 => 3,
                _ => 1,
            };
            var profileTextureRepeat = flatProfile == true ? faceCount : 1f;
            var pathOpen = path.IsClosed == false;
            var outerFaceBase = pathOpen ? 1 : 0;
            var outer = new PositionGrid(path.Count, profile.Count);
            try
            {
                for (var pathIndex = 0; pathIndex < path.Count; pathIndex++)
                {
                    var y = (uint)(pathIndex / (float)(path.Count - 1) * sculptMap.Height);
                    for (var profileIndex = 0; profileIndex < profile.Count; profileIndex++)
                    {
                        var reversed = reverseHorizontal ? profile.Count - profileIndex - 1 : profileIndex;
                        var x = (uint)(reversed / (float)(profile.Count - 1) * sculptMap.Width);
                        if (y == 0 && topology == 1)
                        {
                            x = (uint)(sculptMap.Width / 2);
                        }
                        if (y == sculptMap.Height)
                        {
                            y = topology == 2 ? 0 : checked((uint)(sculptMap.Height - 1));
                            if (topology == 1)
                            {
                                x = (uint)(sculptMap.Width / 2);
                            }
                        }
                        if (x == sculptMap.Width)
                        {
                            x = topology is 1 or 2 or 4 ? 0 : checked((uint)(sculptMap.Width - 1));
                        }

                        x = Math.Min(x, checked((uint)(sculptMap.Width - 1)));
                        y = Math.Min(y, checked((uint)(sculptMap.Height - 1)));
                        var offset = checked((int)((y * (uint)sculptMap.Width + x) * 4));
                        var position = new Vector3(
                            sculptMap.Rgba[offset] / 255f - 0.5f,
                            sculptMap.Rgba[offset + 1] / 255f - 0.5f,
                            sculptMap.Rgba[offset + 2] / 255f - 0.5f);
                        if (mirror == true)
                        {
                            position.X = -position.X;
                        }

                        outer[pathIndex, profileIndex] = position;
                    }
                }

                AddSculptGrid(
                    vertices,
                    indices,
                    outer,
                    path,
                    profile,
                    objectTransform,
                    firstMaterialSlot,
                    materialCount,
                    reverseHorizontal,
                    profileTextureRepeat,
                    outerFaceBase,
                    faceCount,
                    flatProfile,
                    topology);
                var endCapFace = outerFaceBase + faceCount;
                if (pathOpen == true)
                {
                    AddPathCap(vertices, indices, outer, hasInner: false, inner: default, profile, parameters, 1f, path, start: true, objectTransform, Vector4.One, MaterialSlot(firstMaterialSlot, materialCount, 0));
                    AddPathCap(vertices, indices, outer, hasInner: false, inner: default, profile, parameters, 1f, path, start: false, objectTransform, Vector4.One, MaterialSlot(firstMaterialSlot, materialCount, endCapFace));
                }
                if (profile.IsClosed == false)
                {
                    var beginCutFace = endCapFace + (pathOpen ? 1 : 0);
                    AddProfileCut(vertices, indices, outer, hasInner: false, inner: default, path, profileIndex: 0, objectTransform, Vector4.One, MaterialSlot(firstMaterialSlot, materialCount, beginCutFace));
                    AddProfileCut(vertices, indices, outer, hasInner: false, inner: default, path, profileIndex: profile.Count - 1, objectTransform, Vector4.One, MaterialSlot(firstMaterialSlot, materialCount, beginCutFace + 1));
                }
            }
            finally
            {
                outer.Dispose();
            }
        }

        private static void SculptResolution(
            int width,
            int height,
            float detail,
            out int sizeS,
            out int sizeT)
        {
            var sides = detail <= 1f ? 6 : detail <= 2f ? 8 : detail <= 3f ? 16 : 32;
            var maximumLod = sides * sides;
            var maximumMap = width * height / 4;
            var vertexCount = maximumMap > 0 ? Math.Min(maximumLod, maximumMap) : maximumLod;
            var ratio = width <= 0 || height <= 0 ? 1f : width / (float)height;
            sizeS = Math.Max(4, (int)MathF.Sqrt(vertexCount / ratio));
            sizeT = Math.Max(4, vertexCount / sizeS);
            sizeS = Math.Max(4, vertexCount / sizeT);
        }

        private static void AddSculptGrid(
            List<WorldVertex> vertices,
            List<uint> indices,
            PositionGrid positions,
            PathPoints path,
            ProfilePoints profile,
            Matrix4x4 objectTransform,
            int firstMaterialSlot,
            int materialCount,
            bool reverseHorizontal,
            float profileTextureRepeat,
            int outerFaceBase,
            int faceCount,
            bool flatProfile,
            byte topology)
        {
            var pathCount = positions.Rows;
            var profileCount = positions.Columns;
            var firstVertex = vertices.Count;
            var accumulated = new Vector3[pathCount * profileCount];
            var transformed = new Vector3[pathCount * profileCount];
            for (var pathIndex = 0; pathIndex < pathCount; pathIndex++)
            {
                var v = path[pathIndex].TextureT;
                for (var profileIndex = 0; profileIndex < profileCount; profileIndex++)
                {
                    // The viewer scales flat-profile texture coordinates by the profile's face count
                    // (4 for square, 3 for triangles); sculpted sides keep that same mapping.
                    var fraction = profile.FractionAt(profileIndex);
                    var parameter = fraction * profileTextureRepeat;
                    var faceStart = flatProfile == true ? MathF.Floor(parameter) : 0f;
                    var u = parameter - faceStart;
                    if (reverseHorizontal == true)
                    {
                        // Sculpt mirroring flips s inside the face, not across the whole repeat.
                        u = 1f - u;
                    }

                    var face = flatProfile == true
                        ? Math.Clamp((int)MathF.Floor(fraction * faceCount), 0, faceCount - 1)
                        : 0;
                    var world = Vector3.Transform(positions[pathIndex, profileIndex], objectTransform);
                    var index = pathIndex * profileCount + profileIndex;
                    transformed[index] = world;
                    // Same surface coordinate order as the viewer (LLVolumeFace::createSide:
                    // tc.set(ss, tt)): S runs along the profile and T along the path. The texture
                    // entry's scaleS/scaleT and offsetS/offsetT are authored in this order, so
                    // swapping the two axes makes every worn sculpt sample a crop transposed from
                    // the one the creator authored (the fox face's white band wraps around the
                    // head instead of crossing the muzzle).
                    vertices.Add(new WorldVertex(
                        SecondLifeCoordinates.ToRenderPosition(world),
                        Vector3.UnitZ,
                        new Vector2(u, v),
                        Vector4.One)
                    {
                        MaterialSlot = MaterialSlot(firstMaterialSlot, materialCount, outerFaceBase + face),
                    });
                }
            }

            for (var pathIndex = 0; pathIndex < pathCount - 1; pathIndex++)
            {
                for (var profileIndex = 0; profileIndex < profileCount - 1; profileIndex++)
                {
                    var a = pathIndex * profileCount + profileIndex;
                    var b = (pathIndex + 1) * profileCount + profileIndex;
                    var c = (pathIndex + 1) * profileCount + profileIndex + 1;
                    var d = pathIndex * profileCount + profileIndex + 1;
                    // The sculpt map supplies positions per (path row, profile column) cell, which is
                    // transposed relative to the swept-prim grid AddSideQuad was corrected for. With the
                    // viewer's (BL,TR,TL)/(BL,BR,TR) order the sculpt surface points inward and back-face
                    // culling removes it (inside-out worn sculpt heads, ears and muzzles), so the same
                    // triangles are emitted with the opposite winding here; the normals follow the
                    // emitted winding through AddSculptTriangle.
                    var firstNormal = AddSculptTriangle(indices, accumulated, transformed, a, b, c, firstVertex);
                    var secondNormal = AddSculptTriangle(indices, accumulated, transformed, a, c, d, firstVertex);
                    // createSide adds one triangle normal twice to the shared top-right corner of
                    // each quad so the split diagonal does not bias the vertex normal.
                    accumulated[c] += firstNormal + secondNormal;
                }
            }

            // Stitch normals at the sculpt topology seams, matching createSide.
            if (topology == 1)
            {
                AverageNormalRow(accumulated, profileCount, 0);
                AverageNormalRow(accumulated, profileCount, pathCount - 1);
            }
            if (topology is 1 or 2 or 4)
            {
                for (var pathIndex = 0; pathIndex < pathCount; pathIndex++)
                {
                    var first = pathIndex * profileCount;
                    var last = first + profileCount - 1;
                    var sum = accumulated[first] + accumulated[last];
                    accumulated[first] = sum;
                    accumulated[last] = sum;
                }
            }
            if (topology == 2)
            {
                for (var profileIndex = 0; profileIndex < profileCount; profileIndex++)
                {
                    var first = profileIndex;
                    var last = (pathCount - 1) * profileCount + profileIndex;
                    var sum = accumulated[first] + accumulated[last];
                    accumulated[first] = sum;
                    accumulated[last] = sum;
                }
            }

            for (var index = 0; index < accumulated.Length; index++)
            {
                var normal = accumulated[index].LengthSquared() < 0.000001f
                    ? Vector3.UnitZ
                    : Vector3.Normalize(accumulated[index]);
                vertices[firstVertex + index] = vertices[firstVertex + index] with
                {
                    Normal = Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(normal)),
                };
            }
        }

        private static Vector3 AddSculptTriangle(
            List<uint> indices,
            Vector3[] accumulated,
            Vector3[] positions,
            int a,
            int b,
            int c,
            int firstVertex)
        {
            // The vertex order already produces the viewer's outward winding; mirroring only
            // changes sampling and the X coordinate, never the surface orientation.
            var normal = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            accumulated[a] += normal;
            accumulated[b] += normal;
            accumulated[c] += normal;
            indices.Add(checked((uint)(firstVertex + a)));
            indices.Add(checked((uint)(firstVertex + b)));
            indices.Add(checked((uint)(firstVertex + c)));
            return normal;
        }

        /// <summary>Averages one path row of a sculpt's normal grid at a pole (createSide).</summary>
        private static void AverageNormalRow(Vector3[] normals, int profileCount, int pathIndex)
        {
            var start = pathIndex * profileCount;
            var sum = Vector3.Zero;
            for (var index = 0; index < profileCount; index++)
            {
                sum += normals[start + index];
            }

            for (var index = 0; index < profileCount; index++)
            {
                normals[start + index] = sum;
            }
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

        private static ProfilePoints BuildProfile(WorldPrimitiveParameters parameters)
        {
            return BuildProfile(parameters, requestedCount: null);
        }

        private static ProfilePoints BuildProfile(WorldPrimitiveParameters parameters, int? requestedCount)
        {
            var begin = Math.Clamp(parameters.ProfileBegin * CutQuantum, 0, 1);
            var end = Math.Clamp(1 - parameters.ProfileEnd * CutQuantum, begin + 0.001f, 1);
            var profileType = (byte)(parameters.ProfileCurve & ProfileMask);
            var baseSegments = profileType switch
            {
                0x00 => 16,
                0x01 => 4,
                0x02 or 0x03 or 0x04 => 3,
                0x05 => 16,
                _ => 4,
            };
            var segmentCount = Math.Max(1, (int)MathF.Ceiling(baseSegments * (end - begin)));
            var pointCount = Math.Max(2, requestedCount ?? (segmentCount + 1));
            var points = RentProfilePoints(
                pointCount,
                // LLProfile::genNGon sets mOpen when (end - begin) * angScale < 0.99; the
                // half-circle profile uses angScale 0.5, so it is always an open arc.
                profileType != 0x05 && begin <= 0.0001f && end >= 0.9999f,
                begin,
                end);
            for (var index = 0; index < pointCount; index++)
            {
                var fraction = points.FractionAt(index);
                points.Add(ProfilePoint(profileType, fraction));
            }

            return points;
        }

        /// <summary>
        /// Requested profile point count for a reduced-detail build. The viewer's detail scales are 1, 1.5,
        /// 2.5 and 4 (LLVolumeLODGroup::mDetailScales) over MIN_DETAIL_FACES = 6 sides, so a circle uses
        /// 6-24 sides; detail 4 keeps the authored 16-side ring. Squares and triangles are already minimal,
        /// and cut arcs scale their count with the visible fraction.
        /// </summary>
        private static int? ProfileDetailCount(WorldPrimitiveParameters parameters, float detail)
        {
            if (detail >= 3.999f
                || parameters.ProfileBegin != 0
                || parameters.ProfileEnd != 0)
            {
                return null;
            }

            var profileType = (byte)(parameters.ProfileCurve & ProfileMask);
            if (profileType is not (0x00 or 0x05))
            {
                return null;
            }

            // A half circle has half the sides of a full circle in the viewer.
            var sides = (int)MathF.Round((profileType == 0x05 ? 3f : 6f) * detail);
            return Math.Max(3, sides) + 1;
        }

        /// <summary>Requested path point count for a reduced-detail build; null keeps the authored resolution.</summary>
        private static int? PathDetailCount(WorldPrimitiveParameters parameters, float detail)
        {
            if (detail >= 3.999f
                || parameters.PathBegin != 0
                || parameters.PathEnd != 0)
            {
                return null;
            }

            var pathType = (byte)(parameters.PathCurve & PathMask);
            if (pathType is PathLine or PathFlexible)
            {
                return null;
            }

            // LLPath::generate: (MIN_DETAIL_FACES * detail + twist * 3.5 * (detail - 0.5)) * revolutions.
            var revolutions = 1 + parameters.PathRevolutions * 0.015f;
            var twist = MathF.Abs(parameters.PathTwist - parameters.PathTwistBegin) * 0.005f;
            var sides = (int)MathF.Floor((6f * detail + twist * 3.5f * (detail - 0.5f)) * revolutions);
            return Math.Max(3, sides) + 1;
        }

        private static Vector2 HollowProfilePoint(
            WorldPrimitiveParameters parameters,
            ProfilePoints profile,
            int profileIndex,
            Vector2 outerPoint)
        {
            var hollowType = (byte)(parameters.ProfileCurve & 0xF0);
            var profileType = hollowType switch
            {
                0x10 => (byte)0x00,
                0x20 => (byte)0x01,
                0x30 => (byte)0x03,
                _ => byte.MaxValue,
            };
            return profileType == byte.MaxValue
                ? outerPoint
                : ProfilePoint(profileType, profile.FractionAt(profileIndex));
        }

        private static Vector2 ProfilePoint(byte profileType, float fraction)
        {
            // LLProfile::genNGon scales a square's corners out to radius sqrt(2)/2 so the
            // profile fills its one-metre bounding box, and starts both polygons at the
            // viewer's canonical angle. Triangles all use the same three-point profile.
            return profileType switch
            {
                0x00 => CirclePoint(fraction),
                0x01 => PolygonPoint(fraction, 4, -3f * MathF.PI / 4f, 0.70710678f),
                0x02 or 0x03 or 0x04 => PolygonPoint(fraction, 3, 0, 0.5f),
                0x05 => HalfCirclePoint(fraction),
                _ => PolygonPoint(fraction, 4, -3f * MathF.PI / 4f, 0.70710678f),
            };
        }

        private static Vector2 CirclePoint(float fraction)
        {
            var angle = fraction * MathF.Tau;
            return new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * 0.5f;
        }

        private static Vector2 HalfCirclePoint(float fraction)
        {
            // The viewer's half-circle profile runs from (-0.5, 0) through (0, -0.5)
            // to (0.5, 0); revolving it around its diameter produces a sphere.
            var angle = MathF.PI + fraction * MathF.PI;
            return new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * 0.5f;
        }

        private static Vector2 PolygonPoint(float fraction, int sides, float rotation, float radius)
        {
            var scaled = fraction * sides;
            var side = Math.Min(sides - 1, (int)MathF.Floor(scaled));
            var amount = scaled - side;
            var angle0 = rotation + side * MathF.Tau / sides;
            var angle1 = rotation + (side + 1) * MathF.Tau / sides;
            var first = new Vector2(MathF.Cos(angle0), MathF.Sin(angle0)) * radius;
            var second = new Vector2(MathF.Cos(angle1), MathF.Sin(angle1)) * radius;
            return Vector2.Lerp(first, second, amount);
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

        /// <summary>
        /// Replaces the authored line with the simulated section chain. Simulated points are in unscaled
        /// prim-local meters, so they are divided by the object scale that objectTransform reapplies.
        /// </summary>
        private static PathPoints? BuildFlexiblePath(
            WorldSceneObject worldObject,
            WorldPrimitiveParameters parameters,
            Matrix4x4 objectTransform,
            WorldFlexibleFrame frame)
        {
            if (Matrix4x4.Decompose(objectTransform, out var scale, out var rotation, out var position) == false
                || float.IsFinite(scale.X + scale.Y + scale.Z) == false)
            {
                return null;
            }

            var scaleX = Math.Clamp((200 - parameters.PathScaleX) * 0.01f, 0, 2);
            var scaleY = Math.Clamp((200 - parameters.PathScaleY) * 0.01f, 0, 2);
            var shape = new WorldFlexibleShape(
                new Vector2(scaleX > 1 ? 2 - scaleX : 1, scaleY > 1 ? 2 - scaleY : 1),
                new Vector2(scaleX < 1 ? scaleX : 1, scaleY < 1 ? scaleY : 1),
                parameters.PathTwistBegin * 0.01f * MathF.PI,
                parameters.PathTwist * 0.01f * MathF.PI);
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
                points);
            Interlocked.Add(ref s_flexibleSimulateTicks, System.Diagnostics.Stopwatch.GetTimestamp() - simulateStarted);
            var safeScale = Vector3.Max(Vector3.Abs(scale), new Vector3(0.001f));
            var path = RentPathPoints(pointCount, isClosed: false);
            for (var index = 0; index < pointCount; index++)
            {
                var point = points[index];
                path.Add(new PathPoint(
                    point.Position / safeScale,
                    Vector3.Transform(Vector3.UnitX, point.Rotation) * point.Scale.X / safeScale,
                    Vector3.Transform(Vector3.UnitY, point.Rotation) * point.Scale.Y / safeScale,
                    1,
                    1,
                    point.TextureT));
            }

            return path;
        }

        private static PathPoints BuildPath(WorldPrimitiveParameters parameters)
        {
            return BuildPath(parameters, requestedCount: null);
        }

        private static PathPoints BuildPath(WorldPrimitiveParameters parameters, int? requestedCount)
        {
            var begin = Math.Clamp(parameters.PathBegin * CutQuantum, 0, 1);
            var end = Math.Clamp(1 - parameters.PathEnd * CutQuantum, begin + 0.001f, 1);
            var pathType = (byte)(parameters.PathCurve & PathMask);
            var revolutions = 1 + parameters.PathRevolutions * 0.015f;
            var baseSegments = pathType is PathLine or PathFlexible
                ? 8
                : Math.Max(12, (int)MathF.Ceiling(24 * revolutions));
            var segmentCount = Math.Max(1, (int)MathF.Ceiling(baseSegments * (end - begin)));
            var pointCount = Math.Max(2, requestedCount ?? (segmentCount + 1));
            var context = CreatePathContext(parameters, pathType, revolutions, begin, end);
            var points = RentPathPoints(pointCount, context.IsClosed);
            for (var index = 0; index < pointCount; index++)
            {
                var normalized = index / (float)(pointCount - 1);
                var t = Lerp(begin, end, normalized);
                points.Add(CreatePathPoint(context, t));
            }

            return points;
        }

        private static PathContext CreatePathContext(
            WorldPrimitiveParameters parameters,
            byte pathType,
            float revolutions,
            float begin,
            float end)
        {
            var scaleX = Math.Clamp((200 - parameters.PathScaleX) * 0.01f, 0, 2);
            var scaleY = Math.Clamp((200 - parameters.PathScaleY) * 0.01f, 0, 2);
            var skew = parameters.PathSkew * 0.01f;
            var skewMagnitude = MathF.Abs(skew);
            var holeX = scaleX * (1 - skewMagnitude);
            var holeY = scaleY;
            var taperXEnd = 1 - parameters.PathTaperX * 0.01f;
            var taperXBegin = 1f;
            if (taperXEnd > 1f)
            {
                taperXBegin = 2f - taperXEnd;
                taperXEnd = 1f;
            }

            var taperYEnd = 1 - parameters.PathTaperY * 0.01f;
            var taperYBegin = 1f;
            if (taperYEnd > 1f)
            {
                taperYBegin = 2f - taperYEnd;
                taperYEnd = 1f;
            }

            var radiusStart = 0.5f;
            radiusStart *= 1 - holeY;
            var radiusEnd = radiusStart;
            var radiusOffset = parameters.PathRadiusOffset * 0.01f;
            if (radiusOffset < 0)
            {
                radiusStart *= 1 + radiusOffset;
            }
            else
            {
                radiusEnd *= 1 - radiusOffset;
            }

            // LLPath::genNGon opens the path when any of the end shape differs from the start.
            // LLDynamicPath is always an open line before its sections are simulated.
            var isClosed = pathType is not (PathLine or PathFlexible)
                && begin <= 0.0001f
                && end >= 0.9999f
                && skewMagnitude <= 0.001f
                && MathF.Abs(taperXEnd - taperXBegin) <= 0.001f
                && MathF.Abs(taperYEnd - taperYBegin) <= 0.001f
                && MathF.Abs(radiusEnd - radiusStart) <= 0.001f;
            return new PathContext(
                pathType,
                revolutions,
                begin,
                end,
                unchecked((sbyte)parameters.PathShearX) * 0.01f,
                unchecked((sbyte)parameters.PathShearY) * 0.01f,
                parameters.PathTwistBegin * 0.01f,
                parameters.PathTwist * 0.01f,
                scaleX,
                scaleY,
                skew,
                holeX,
                holeY,
                taperXBegin,
                taperXEnd,
                taperYBegin,
                taperYEnd,
                radiusStart,
                radiusEnd,
                isClosed);
        }

        private static PathPoint CreatePathPoint(PathContext context, float t)
        {
            if (context.PathType is PathLine or PathFlexible)
            {
                var beginScaleX = context.ScaleX > 1 ? 2 - context.ScaleX : 1f;
                var endScaleX = context.ScaleX < 1 ? context.ScaleX : 1f;
                var beginScaleY = context.ScaleY > 1 ? 2 - context.ScaleY : 1f;
                var endScaleY = context.ScaleY < 1 ? context.ScaleY : 1f;
                var lineTwist = Lerp(context.TwistBegin, context.TwistEnd, t) * MathF.PI;
                var lineCenter = new Vector3(
                    context.ShearX * t,
                    context.ShearY * t,
                    t - 0.5f);
                var lineAxisU = new Vector3(MathF.Cos(lineTwist), MathF.Sin(lineTwist), 0);
                var lineAxisV = new Vector3(-MathF.Sin(lineTwist), MathF.Cos(lineTwist), 0);
                return new PathPoint(
                    lineCenter,
                    lineAxisU,
                    lineAxisV,
                    Math.Max(0.001f, Lerp(beginScaleX, endScaleX, t)),
                    Math.Max(0.001f, Lerp(beginScaleY, endScaleY, t)),
                    t);
            }

            var angle = MathF.Tau * context.Revolutions * t;
            var sine = MathF.Sin(angle);
            var cosine = MathF.Cos(angle);
            var radius = Lerp(context.RadiusStart, context.RadiusEnd, t);
            var radialDistance = sine * radius;
            var verticalDistance = cosine * radius;
            var center = new Vector3(
                context.ShearX * radialDistance + Lerp(-context.Skew, context.Skew, t) * 0.5f,
                verticalDistance + context.ShearY * radialDistance,
                radialDistance);
            var scaleX = context.HoleX * Lerp(context.TaperXBegin, context.TaperXEnd, t);
            var scaleY = context.HoleY * Lerp(context.TaperYBegin, context.TaperYEnd, t);
            var twist = Lerp(context.TwistBegin, context.TwistEnd, t) * MathF.Tau - MathF.PI;
            // LLPath::genNGon uses twist * qang. Both are row-vector rotations: twist first,
            // then the path revolution around X.
            var rotation = Matrix4x4.CreateFromAxisAngle(Vector3.UnitZ, twist)
                * Matrix4x4.CreateFromAxisAngle(Vector3.UnitX, angle);
            var axisU = Vector3.TransformNormal(Vector3.UnitX, rotation);
            var axisV = Vector3.TransformNormal(Vector3.UnitY, rotation);
            return new PathPoint(center, axisU, axisV, Math.Max(0.001f, scaleX), Math.Max(0.001f, scaleY), t);
        }

        private static float Lerp(float start, float end, float amount)
        {
            return start + (end - start) * amount;
        }

        private static Vector3 TransformProfilePoint(PathPoint pathPoint, Vector2 profilePoint)
        {
            return pathPoint.Center
                + pathPoint.AxisU * (profilePoint.X * pathPoint.ScaleX)
                + pathPoint.AxisV * (profilePoint.Y * pathPoint.ScaleY);
        }

        private static void AddPathCap(
            List<WorldVertex> vertices,
            List<uint> indices,
            PositionGrid outer,
            bool hasInner,
            PositionGrid inner,
            ProfilePoints profile,
            WorldPrimitiveParameters parameters,
            float holeScale,
            PathPoints path,
            bool start,
            Matrix4x4 transform,
            Vector4 color,
            int materialSlot)
        {
            var pathIndex = start == true ? 0 : path.Count - 1;
            // LLVolumeFace::createCap maps cap UVs from the profile point: the top cap uses
            // (x + 0.5, y + 0.5), and the bottom cap mirrors y as (x + 0.5, 0.5 - y).
            Span<Vector2> outerUvs = profile.Count <= 64
                ? stackalloc Vector2[profile.Count]
                : new Vector2[profile.Count];
            var minimum = new Vector2(float.MaxValue);
            var maximum = new Vector2(float.MinValue);
            for (var index = 0; index < profile.Count; index++)
            {
                var uv = CapUv(profile[index], start);
                outerUvs[index] = uv;
                minimum = Vector2.Min(minimum, uv);
                maximum = Vector2.Max(maximum, uv);
            }

            if (hasInner == false)
            {
                var center = path[pathIndex].Center;
                var centerUv = (minimum + maximum) * 0.5f;
                for (var profileIndex = 0; profileIndex < outer.Columns - 1; profileIndex++)
                {
                    if (start == true)
                    {
                        AddTriangle(
                            vertices,
                            indices,
                            center,
                            outer[pathIndex, profileIndex + 1],
                            outer[pathIndex, profileIndex],
                            centerUv,
                            outerUvs[profileIndex + 1],
                            outerUvs[profileIndex],
                            transform,
                            color,
                            materialSlot);
                    }
                    else
                    {
                        AddTriangle(
                            vertices,
                            indices,
                            center,
                            outer[pathIndex, profileIndex],
                            outer[pathIndex, profileIndex + 1],
                            centerUv,
                            outerUvs[profileIndex],
                            outerUvs[profileIndex + 1],
                            transform,
                            color,
                            materialSlot);
                    }
                }

                return;
            }

            Span<Vector2> innerUvs = profile.Count <= 64
                ? stackalloc Vector2[profile.Count]
                : new Vector2[profile.Count];
            for (var index = 0; index < profile.Count; index++)
            {
                var innerPoint = HollowProfilePoint(parameters, profile, index, profile[index]) * holeScale;
                innerUvs[index] = CapUv(innerPoint, start);
            }

            for (var profileIndex = 0; profileIndex < outer.Columns - 1; profileIndex++)
            {
                if (start == true)
                {
                    AddQuad(
                        vertices,
                        indices,
                        outer[pathIndex, profileIndex + 1],
                        outer[pathIndex, profileIndex],
                        inner[pathIndex, profileIndex],
                        inner[pathIndex, profileIndex + 1],
                        outerUvs[profileIndex + 1],
                        outerUvs[profileIndex],
                        innerUvs[profileIndex],
                        innerUvs[profileIndex + 1],
                        transform,
                        color,
                        materialSlot);
                }
                else
                {
                    AddQuad(
                        vertices,
                        indices,
                        outer[pathIndex, profileIndex],
                        outer[pathIndex, profileIndex + 1],
                        inner[pathIndex, profileIndex + 1],
                        inner[pathIndex, profileIndex],
                        outerUvs[profileIndex],
                        outerUvs[profileIndex + 1],
                        innerUvs[profileIndex + 1],
                        innerUvs[profileIndex],
                        transform,
                        color,
                        materialSlot);
                }
            }
        }

        private static Vector2 CapUv(Vector2 profilePoint, bool start)
        {
            // Profile corners land within a float epsilon of 0/1; clamp so cap UVs never leave
            // the unit square and sample a neighbouring texel at the texture edge.
            return new Vector2(
                Math.Clamp(profilePoint.X + 0.5f, 0f, 1f),
                Math.Clamp(start == true ? 0.5f - profilePoint.Y : profilePoint.Y + 0.5f, 0f, 1f));
        }

        private static void AddProfileCut(
            List<WorldVertex> vertices,
            List<uint> indices,
            PositionGrid outer,
            bool hasInner,
            PositionGrid inner,
            PathPoints path,
            int profileIndex,
            Matrix4x4 transform,
            Vector4 color,
            int materialSlot)
        {
            for (var pathIndex = 0; pathIndex < path.Count - 1; pathIndex++)
            {
                var firstInner = hasInner ? inner[pathIndex, profileIndex] : path[pathIndex].Center;
                var secondInner = hasInner ? inner[pathIndex + 1, profileIndex] : path[pathIndex + 1].Center;
                // createSide gives a profile cut two columns (s = 0 and s = 1) and uses the
                // path's texture T as v, so the cut is textured once along the sweep rather
                // than stretching the full image across every quad.
                var firstV = path[pathIndex].TextureT;
                var secondV = path[pathIndex + 1].TextureT;
                AddQuad(
                    vertices,
                    indices,
                    outer[pathIndex, profileIndex],
                    firstInner,
                    secondInner,
                    outer[pathIndex + 1, profileIndex],
                    new Vector2(0, firstV),
                    new Vector2(1, firstV),
                    new Vector2(1, secondV),
                    new Vector2(0, secondV),
                    transform,
                    color,
                    materialSlot);
            }
        }

        private static void AddQuad(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 a,
            Vector3 b,
            Vector3 c,
            Vector3 d,
            Matrix4x4 transform,
            Vector4 color,
            int materialSlot)
        {
            AddQuad(
                vertices,
                indices,
                a,
                b,
                c,
                d,
                new Vector2(0, 0),
                new Vector2(1, 0),
                new Vector2(1, 1),
                new Vector2(0, 1),
                transform,
                color,
                materialSlot);
        }

        private static void AddQuad(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 a,
            Vector3 b,
            Vector3 c,
            Vector3 d,
            Vector2 uvA,
            Vector2 uvB,
            Vector2 uvC,
            Vector2 uvD,
            Matrix4x4 transform,
            Vector4 color,
            int materialSlot)
        {
            var transformedA = Vector3.Transform(a, transform);
            var transformedB = Vector3.Transform(b, transform);
            var transformedC = Vector3.Transform(c, transform);
            var transformedD = Vector3.Transform(d, transform);
            var cross = Vector3.Cross(transformedB - transformedA, transformedC - transformedA);
            if (cross.LengthSquared() < 0.000001f)
            {
                // Profile cuts at converged rows collapse the first triangle; use the second
                // one before giving up on the quad entirely.
                cross = Vector3.Cross(transformedC - transformedA, transformedD - transformedA);
            }
            if (cross.LengthSquared() < 0.000001f)
            {
                return;
            }

            var normal = Vector3.Normalize(cross);
            var first = checked((uint)vertices.Count);
            AddVertex(vertices, transformedA, normal, uvA, color, materialSlot);
            AddVertex(vertices, transformedB, normal, uvB, color, materialSlot);
            AddVertex(vertices, transformedC, normal, uvC, color, materialSlot);
            AddVertex(vertices, transformedD, normal, uvD, color, materialSlot);
            indices.Add(first);
            indices.Add(first + 1);
            indices.Add(first + 2);
            indices.Add(first);
            indices.Add(first + 2);
            indices.Add(first + 3);
        }

        /// <summary>
        /// One side quad in the viewer's (s, t) order: (BL, TR, TL) then (BL, BR, TR). Each corner
        /// takes the smoothed vertex normal from its face grid; inner (hollow) faces reverse the
        /// winding.
        /// </summary>
        private static void AddSideQuad(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 bottomLeft,
            Vector3 bottomRight,
            Vector3 topRight,
            Vector3 topLeft,
            Vector2 uvBottomLeft,
            Vector2 uvBottomRight,
            Vector2 uvTopRight,
            Vector2 uvTopLeft,
            Vector3 normalBottomLeft,
            Vector3 normalBottomRight,
            Vector3 normalTopRight,
            Vector3 normalTopLeft,
            Matrix4x4 transform,
            Vector4 color,
            int materialSlot,
            bool inward)
        {
            var transformedA = Vector3.Transform(bottomLeft, transform);
            var transformedB = Vector3.Transform(bottomRight, transform);
            var transformedC = Vector3.Transform(topRight, transform);
            var transformedD = Vector3.Transform(topLeft, transform);
            var first = checked((uint)vertices.Count);
            AddVertex(vertices, transformedA, normalBottomLeft, uvBottomLeft, color, materialSlot);
            AddVertex(vertices, transformedB, normalBottomRight, uvBottomRight, color, materialSlot);
            AddVertex(vertices, transformedC, normalTopRight, uvTopRight, color, materialSlot);
            AddVertex(vertices, transformedD, normalTopLeft, uvTopLeft, color, materialSlot);
            if (inward == true)
            {
                indices.Add(first);
                indices.Add(first + 3);
                indices.Add(first + 2);
                indices.Add(first);
                indices.Add(first + 2);
                indices.Add(first + 1);
            }
            else
            {
                indices.Add(first);
                indices.Add(first + 2);
                indices.Add(first + 3);
                indices.Add(first);
                indices.Add(first + 1);
                indices.Add(first + 2);
            }
        }

        /// <summary>
        /// Fills the flat normal buffer for a swept side surface. Flat profiles keep a separate
        /// two-column face per profile side (box edges stay hard); curved profiles share one
        /// profile-wide grid around the sweep.
        /// </summary>
        private static void FillSideNormals(
            PositionGrid positions,
            bool pathClosed,
            bool profileClosed,
            bool flatProfile,
            bool inward,
            Span<Vector3> destination,
            int destinationWidth)
        {
            var profileCount = positions.Columns;
            if (flatProfile == true)
            {
                for (var segment = 0; segment < profileCount - 1; segment++)
                {
                    ComputeSideNormalsColumns(
                        positions,
                        segment,
                        2,
                        pathClosed,
                        profileClosed: false,
                        inward,
                        destination,
                        destinationWidth,
                        segment * 2);
                }

                return;
            }

            ComputeSideNormalsColumns(
                positions,
                0,
                profileCount,
                pathClosed,
                profileClosed,
                inward,
                destination,
                destinationWidth,
                0);
        }

        private static void ComputeSideNormalsColumns(
            PositionGrid positions,
            int profileStart,
            int columns,
            bool pathClosed,
            bool profileClosed,
            bool inward,
            Span<Vector3> destination,
            int destinationWidth,
            int destinationColumn)
        {
            var pathCount = positions.Rows;
            var total = pathCount * columns;
            Span<Vector3> accumulated = total <= 512
                ? stackalloc Vector3[total]
                : new Vector3[total];
            accumulated.Clear();
            for (var pathIndex = 0; pathIndex < pathCount - 1; pathIndex++)
            {
                var row = pathIndex * columns;
                var nextRow = (pathIndex + 1) * columns;
                for (var column = 0; column < columns - 1; column++)
                {
                    var bottomLeft = positions[pathIndex, profileStart + column];
                    var bottomRight = positions[pathIndex, profileStart + column + 1];
                    var topRight = positions[pathIndex + 1, profileStart + column + 1];
                    var topLeft = positions[pathIndex + 1, profileStart + column];
                    var first = Vector3.Cross(topRight - bottomLeft, topLeft - bottomLeft);
                    var second = Vector3.Cross(bottomRight - bottomLeft, topRight - bottomLeft);
                    if (inward == true)
                    {
                        first = -first;
                        second = -second;
                    }

                    // createSide adds each triangle's normal to its vertices and adds both once
                    // more at the quad's shared top-right corner to even out the diagonal split.
                    accumulated[row + column] += first + second;
                    accumulated[row + column + 1] += second;
                    accumulated[nextRow + column] += first;
                    accumulated[nextRow + column + 1] += 2f * (first + second);
                }
            }

            if (pathClosed == true && pathCount > 1)
            {
                var lastRow = (pathCount - 1) * columns;
                for (var column = 0; column < columns; column++)
                {
                    var sum = accumulated[column] + accumulated[lastRow + column];
                    accumulated[column] = sum;
                    accumulated[lastRow + column] = sum;
                }
            }

            if (profileClosed == true && columns > 2)
            {
                for (var pathIndex = 0; pathIndex < pathCount; pathIndex++)
                {
                    var row = pathIndex * columns;
                    var sum = accumulated[row] + accumulated[row + columns - 1];
                    accumulated[row] = sum;
                    accumulated[row + columns - 1] = sum;
                }
            }

            for (var pathIndex = 0; pathIndex < pathCount; pathIndex++)
            {
                var row = pathIndex * columns;
                var destinationRow = pathIndex * destinationWidth + destinationColumn;
                for (var column = 0; column < columns; column++)
                {
                    var normal = accumulated[row + column];
                    if (normal.LengthSquared() < 0.000001f)
                    {
                        normal = FallbackSideNormal(positions, profileStart, columns, pathIndex, column, pathClosed, profileClosed, inward);
                    }

                    destination[destinationRow + column] = normal.LengthSquared() < 0.000001f
                        ? Vector3.UnitZ
                        : Vector3.Normalize(normal);
                }
            }
        }

        private static Vector3 FallbackSideNormal(
            PositionGrid positions,
            int profileStart,
            int columns,
            int pathIndex,
            int column,
            bool pathClosed,
            bool profileClosed,
            bool inward)
        {
            var pathCount = positions.Rows;
            var previousPath = pathClosed == true
                ? (pathIndex - 1 + pathCount) % pathCount
                : Math.Max(0, pathIndex - 1);
            var nextPath = pathClosed == true
                ? (pathIndex + 1) % pathCount
                : Math.Min(pathCount - 1, pathIndex + 1);
            var previousColumn = profileClosed == true
                ? (column - 1 + columns) % columns
                : Math.Max(0, column - 1);
            var nextColumn = profileClosed == true
                ? (column + 1) % columns
                : Math.Min(columns - 1, column + 1);
            // A converged row (sphere poles) has no usable triangle normals. The quad's position
            // relative to the volume center still gives a usable outward direction there.
            var position = positions[pathIndex, profileStart + column];
            if (position.LengthSquared() >= 0.000001f)
            {
                var radial = Vector3.Normalize(position);
                return inward == true ? -radial : radial;
            }

            var tangentPath = positions[nextPath, profileStart + column] - positions[previousPath, profileStart + column];
            var tangentProfile = positions[pathIndex, profileStart + nextColumn] - positions[pathIndex, profileStart + previousColumn];
            var normal = Vector3.Cross(tangentProfile, tangentPath);
            return inward == true ? -normal : normal;
        }

        private static void AddTriangle(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 a,
            Vector3 b,
            Vector3 c,
            Vector2 uvA,
            Vector2 uvB,
            Vector2 uvC,
            Matrix4x4 transform,
            Vector4 color,
            int materialSlot)
        {
            var transformedA = Vector3.Transform(a, transform);
            var transformedB = Vector3.Transform(b, transform);
            var transformedC = Vector3.Transform(c, transform);
            var normal = SafeNormal(transformedA, transformedB, transformedC);
            var first = checked((uint)vertices.Count);
            AddVertex(vertices, transformedA, normal, uvA, color, materialSlot);
            AddVertex(vertices, transformedB, normal, uvB, color, materialSlot);
            AddVertex(vertices, transformedC, normal, uvC, color, materialSlot);
            indices.Add(first);
            indices.Add(first + 1);
            indices.Add(first + 2);
        }

        private static Vector3 SafeNormal(Vector3 a, Vector3 b, Vector3 c)
        {
            var cross = Vector3.Cross(b - a, c - a);
            return cross.LengthSquared() < 0.000001f ? Vector3.UnitZ : Vector3.Normalize(cross);
        }

        private static void AddVertex(
            List<WorldVertex> vertices,
            Vector3 position,
            Vector3 normal,
            Vector2 textureCoordinate,
            Vector4 color,
            int materialSlot)
        {
            vertices.Add(new WorldVertex(
                SecondLifeCoordinates.ToRenderPosition(position),
                Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(normal)),
                textureCoordinate,
                color)
            {
                MaterialSlot = materialSlot,
            });
        }

        /// <summary>
        /// Row/column view over a pooled flat Vector3 buffer for the swept prim's path-by-profile
        /// position grid; replaces a per-prim rectangular Vector3[,] allocation.
        /// </summary>
        private readonly struct PositionGrid : IDisposable
        {
            private readonly Vector3[] _data;

            public PositionGrid(int rows, int columns)
            {
                Rows = rows;
                Columns = columns;
                _data = System.Buffers.ArrayPool<Vector3>.Shared.Rent(rows * columns);
            }

            public int Rows { get; }

            public int Columns { get; }

            public Vector3 this[int row, int column]
            {
                get => _data[row * Columns + column];
                set => _data[row * Columns + column] = value;
            }

            public void Dispose()
            {
                if (_data is not null)
                {
                    System.Buffers.ArrayPool<Vector3>.Shared.Return(_data);
                }
            }
        }

        [ThreadStatic]
        private static ProfilePoints? t_profilePoints;

        [ThreadStatic]
        private static PathPoints? t_pathPoints;

        private static ProfilePoints RentProfilePoints(int capacity, bool isClosed, float begin, float end)
        {
            var points = t_profilePoints ??= new ProfilePoints();
            points.Reset(capacity, isClosed, begin, end);
            return points;
        }

        private static PathPoints RentPathPoints(int capacity, bool isClosed)
        {
            var points = t_pathPoints ??= new PathPoints();
            points.Reset(capacity, isClosed);
            return points;
        }

        private sealed class ProfilePoints : List<Vector2>
        {
            private float _begin;
            private float _end;
            private int _count;

            public bool IsClosed { get; private set; }

            public void Reset(int capacity, bool isClosed, float begin, float end)
            {
                Clear();
                if (Capacity < capacity)
                {
                    Capacity = capacity;
                }

                IsClosed = isClosed;
                _begin = begin;
                _end = end;
                _count = capacity;
            }

            public float FractionAt(int index)
            {
                return Lerp(_begin, _end, index / (float)(_count - 1));
            }
        }

        private sealed class PathPoints : List<PathPoint>
        {
            public bool IsClosed { get; private set; }

            public void Reset(int capacity, bool isClosed)
            {
                Clear();
                if (Capacity < capacity)
                {
                    Capacity = capacity;
                }

                IsClosed = isClosed;
            }
        }

        private readonly record struct PathContext(
            byte PathType,
            float Revolutions,
            float Begin,
            float End,
            float ShearX,
            float ShearY,
            float TwistBegin,
            float TwistEnd,
            float ScaleX,
            float ScaleY,
            float Skew,
            float HoleX,
            float HoleY,
            float TaperXBegin,
            float TaperXEnd,
            float TaperYBegin,
            float TaperYEnd,
            float RadiusStart,
            float RadiusEnd,
            bool IsClosed);

        private readonly record struct PathPoint(
            Vector3 Center,
            Vector3 AxisU,
            Vector3 AxisV,
            float ScaleX,
            float ScaleY,
            float TextureT);
    }
}
