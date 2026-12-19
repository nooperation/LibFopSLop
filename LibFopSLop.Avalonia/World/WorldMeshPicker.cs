using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    public readonly record struct WorldRay(Vector3 Origin, Vector3 Direction);

    /// <summary>
    /// The picked HUD surface: the prim, its face, the interpolated surface coordinate (the mesh UV, which is
    /// llDetectedTouchST with the bottom-left origin) and the texture-space coordinate (llDetectedTouchUV after
    /// the face's texture transform).
    /// </summary>
    public readonly record struct WorldHudPick(Guid ObjectId, int FaceIndex, Vector2 StCoordinate, Vector2 UvCoordinate);

    /// <summary>
    /// One world pick with the touched surface. <see cref="StCoordinate"/> is the interpolated mesh UV
    /// (llDetectedTouchST) and <see cref="UvCoordinate"/> applies the face's texture transform
    /// (llDetectedTouchUV). <see cref="Distance"/> is the ray distance, for comparing hits across meshes.
    /// </summary>
    public readonly record struct WorldSurfacePick(
        Guid ObjectId,
        float Distance,
        int FaceIndex,
        Vector2 StCoordinate,
        Vector2 UvCoordinate)
    {
        /// <summary>
        /// The face would have been rejected without <c>pickTransparent</c> (fully transparent colour or a
        /// see-through mask texel). A transparent pick whose winner is not transparent equals the visible pick.
        /// </summary>
        public bool Transparent { get; init; }
    }

    /// <summary>One triangle hit along a HUD pick ray, with the material state needed to explain the pick.</summary>
    public readonly record struct WorldHudHit(
        Guid ObjectId,
        float Distance,
        int FaceIndex,
        Vector2 StCoordinate,
        Vector2 UvCoordinate,
        WorldAlphaMode AlphaMode,
        float Area,
        bool FrontFacing);

    public static class WorldMeshPicker
    {
        /// <summary>Cell/batch/triangle counts the last static-cell surface pick walked, for diagnostics.</summary>
        internal readonly record struct PickCallStats(
            int CellsTested,
            int CellsCulled,
            int BatchesTested,
            int BatchesCulled,
            int TrianglesTested,
            double ElapsedMilliseconds);

        internal static PickCallStats LastSurfacePickStats { get; private set; }

        private readonly record struct PickCandidate(float Along, WorldPickObject Object);

        /// <summary>
        /// Collects the cell's objects whose bounds the ray reaches, nearest first. Sorted by the sphere
        /// center's ray projection so a caller can stop once the nearest confirmed hit is closer than a
        /// candidate's sphere entry, which prunes the rest of the ray corridor after the first hit.
        /// Terrain/water entries carry <see cref="Guid.Empty"/> and are only candidates when the caller
        /// includes terrain.
        /// </summary>
        private static void CollectPickCandidates(
            WorldPickTable table,
            WorldRay ray,
            bool includeTerrain,
            List<PickCandidate> candidates,
            Func<Guid, bool>? ignoreObject)
        {
            candidates.Clear();
            foreach (var pickObject in table.Objects)
            {
                if (pickObject.ObjectId == Guid.Empty && includeTerrain == false)
                {
                    continue;
                }

                if (pickObject.ObjectId != Guid.Empty
                    && ignoreObject is not null
                    && ignoreObject(pickObject.ObjectId))
                {
                    continue;
                }

                if (RayIntersectsSphere(ray, pickObject.Center, pickObject.Radius) == false)
                {
                    continue;
                }

                candidates.Add(new PickCandidate(
                    Vector3.Dot(pickObject.Center - ray.Origin, ray.Direction),
                    pickObject));
            }

            candidates.Sort(static (left, right) => left.Along.CompareTo(right.Along));
        }

        public static bool TryCreateRay(
            Vector2 pointerPosition,
            Vector2 viewportSize,
            Matrix4x4 viewProjection,
            out WorldRay ray)
        {
            ray = default;
            if (float.IsFinite(pointerPosition.X) == false
                || float.IsFinite(pointerPosition.Y) == false
                || float.IsFinite(viewportSize.X) == false
                || float.IsFinite(viewportSize.Y) == false
                || viewportSize.X <= 0
                || viewportSize.Y <= 0
                || Matrix4x4.Invert(viewProjection, out var inverse) == false)
            {
                return false;
            }

            var normalizedX = 2f * pointerPosition.X / viewportSize.X - 1f;
            var normalizedY = 1f - 2f * pointerPosition.Y / viewportSize.Y;
            var near = Vector4.Transform(new Vector4(normalizedX, normalizedY, 0, 1), inverse);
            var far = Vector4.Transform(new Vector4(normalizedX, normalizedY, 1, 1), inverse);
            if (MathF.Abs(near.W) < 0.000001f || MathF.Abs(far.W) < 0.000001f)
            {
                return false;
            }

            var nearPosition = new Vector3(near.X, near.Y, near.Z) / near.W;
            var farPosition = new Vector3(far.X, far.Y, far.Z) / far.W;
            var direction = farPosition - nearPosition;
            if (IsFinite(nearPosition) == false
                || IsFinite(farPosition) == false
                || direction.LengthSquared() < 0.000001f)
            {
                return false;
            }

            ray = new WorldRay(nearPosition, Vector3.Normalize(direction));
            return true;
        }

        public static bool TryPick(WorldMesh mesh, WorldRay ray, out Guid objectId)
        {
            return TryPick(mesh, ray, out objectId, out _);
        }

        /// <summary>
        /// Picks a screen-space HUD triangle, preferring the smallest coincident surface. HUD buttons and
        /// their background panel are often flush-mounted: the panel's large triangles and the button's
        /// small triangles sit at the same depth, and a strict nearest-distance rule always returns the
        /// panel, so clicks could never reach the button prims. Among hits within
        /// <paramref name="coplanarTolerance"/> the smallest triangle wins; a clearly nearer hit always wins.
        /// <paramref name="faceIndex"/> restricts the pick to one prim face, which diagnostics use to
        /// exercise a specific face of a multi-face HUD mesh. <paramref name="cullBackFaces"/> ignores
        /// triangles the HUD pass culls, so a pick returns the surface the user actually sees; a HUD
        /// panel's inner/back faces sit nearer the camera and would otherwise win every ray.
        /// </summary>
        public static bool TryPickHud(
            WorldMesh mesh,
            WorldRay ray,
            out WorldHudPick pick,
            float coplanarTolerance = 0.002f,
            int? faceIndex = null,
            bool cullBackFaces = false)
        {
            ArgumentNullException.ThrowIfNull(mesh);
            pick = default;
            if (IsFinite(ray.Origin) == false
                || IsFinite(ray.Direction) == false
                || ray.Direction.LengthSquared() < 0.000001f)
            {
                return false;
            }

            var bestDistance = float.PositiveInfinity;
            var bestArea = float.PositiveInfinity;
            var found = false;
            for (var index = 0; index + 2 < mesh.Indices.Length; index += 3)
            {
                var firstIndex = mesh.Indices[index];
                var secondIndex = mesh.Indices[index + 1];
                var thirdIndex = mesh.Indices[index + 2];
                if (firstIndex >= mesh.Vertices.Length
                    || secondIndex >= mesh.Vertices.Length
                    || thirdIndex >= mesh.Vertices.Length)
                {
                    continue;
                }

                var first = mesh.Vertices[firstIndex];
                if (first.ObjectId == Guid.Empty
                    || first.ObjectHandle != mesh.Vertices[secondIndex].ObjectHandle
                    || first.ObjectHandle != mesh.Vertices[thirdIndex].ObjectHandle)
                {
                    continue;
                }

                if (faceIndex is { } requiredFace && first.MaterialSlot != requiredFace)
                {
                    continue;
                }

                var second = mesh.Vertices[secondIndex];
                var third = mesh.Vertices[thirdIndex];
                if (TryIntersectTriangle(
                        ray,
                        first.Position,
                        second.Position,
                        third.Position,
                        out var hitDistance,
                        out var barycentricU,
                        out var barycentricV,
                        out var frontFacing) == false)
                {
                    continue;
                }

                if (cullBackFaces == true && frontFacing == false)
                {
                    continue;
                }

                if (hitDistance > bestDistance + coplanarTolerance)
                {
                    continue;
                }

                var area = Vector3.Cross(second.Position - first.Position, third.Position - first.Position).Length() * 0.5f;
                if (hitDistance < bestDistance - coplanarTolerance || area < bestArea)
                {
                    bestDistance = MathF.Min(bestDistance, hitDistance);
                    bestArea = area;
                    var st = first.TextureCoordinate * (1 - barycentricU - barycentricV)
                        + second.TextureCoordinate * barycentricU
                        + third.TextureCoordinate * barycentricV;
                    var uv = FindBatchMaterial(mesh, index)?.SurfaceToTexture(st) ?? st;
                    pick = new WorldHudPick(first.ObjectId, first.MaterialSlot, st, uv);
                    found = true;
                }
            }

            return found;
        }

        /// <summary>
        /// <see cref="FindBatchMaterial"/> for ascending triangle indices: caches the first-match batch together
        /// with the index range over which that answer cannot change (its own end, cut at the start of any
        /// earlier-listed batch that begins later), so overlapping or unsorted batches give identical results.
        /// </summary>
        internal struct BatchMaterialCursor
        {
            private readonly IReadOnlyList<WorldDrawBatch> _batches;
            private int _validFrom;
            private int _validUntil;
            private WorldSurfaceMaterial? _material;

            public BatchMaterialCursor(IReadOnlyList<WorldDrawBatch> batches)
            {
                _batches = batches;
                _validFrom = 0;
                _validUntil = -1;
                _material = null;
            }

            public WorldSurfaceMaterial? Find(int triangleIndex)
            {
                if (triangleIndex >= _validFrom && triangleIndex < _validUntil)
                {
                    return _material;
                }

                // Earlier-listed batches that start after this index could take over later.
                var until = int.MaxValue;
                WorldSurfaceMaterial? found = null;
                var matched = false;
                for (var position = 0; position < _batches.Count; position++)
                {
                    var batch = _batches[position];
                    if (triangleIndex >= batch.StartIndex && triangleIndex < batch.StartIndex + batch.IndexCount)
                    {
                        found = batch.Material;
                        until = Math.Min(until, batch.StartIndex + batch.IndexCount);
                        matched = true;
                        break;
                    }

                    if (batch.StartIndex > triangleIndex && batch.IndexCount > 0)
                    {
                        until = Math.Min(until, batch.StartIndex);
                    }
                }

                if (matched == false)
                {
                    // Uncovered: valid until the next batch (anywhere in the list) begins.
                    until = int.MaxValue;
                    foreach (var batch in _batches)
                    {
                        if (batch.StartIndex > triangleIndex && batch.IndexCount > 0)
                        {
                            until = Math.Min(until, batch.StartIndex);
                        }
                    }
                }

                _validFrom = triangleIndex;
                _validUntil = until;
                _material = found;
                return found;
            }
        }

        /// <summary>The draw batch that owns a triangle in <see cref="WorldMesh.Indices"/>, when batches cover it.</summary>
        internal static WorldSurfaceMaterial? FindBatchMaterial(WorldMesh mesh, int triangleIndex)
        {
            foreach (var batch in mesh.Batches)
            {
                if (triangleIndex >= batch.StartIndex && triangleIndex < batch.StartIndex + batch.IndexCount)
                {
                    return batch.Material;
                }
            }

            return null;
        }

        /// <summary>
        /// Picks the nearest object and reports the ray distance so callers can compare hits from separate
        /// meshes, such as the static scene and the animated avatar overlay. Batches flagged with a
        /// <see cref="WorldDrawBatch.ModelObjectId"/> are in object-local space and are transformed by
        /// <paramref name="modelTransform"/> before the intersection test.
        /// </summary>
        /// <summary>Lists every HUD triangle hit along a ray, nearest first, for diagnostics.</summary>
        public static List<WorldHudHit> DescribeHudHits(WorldMesh mesh, WorldRay ray)
        {
            ArgumentNullException.ThrowIfNull(mesh);
            var hits = new List<WorldHudHit>();
            foreach (var batch in mesh.Batches)
            {
                var start = Math.Max(0, batch.StartIndex);
                var end = Math.Min(mesh.Indices.Length, batch.StartIndex + batch.IndexCount);
                for (var index = start; index + 2 < end; index += 3)
                {
                    var firstIndex = mesh.Indices[index];
                    var secondIndex = mesh.Indices[index + 1];
                    var thirdIndex = mesh.Indices[index + 2];
                    if (firstIndex >= mesh.Vertices.Length
                        || secondIndex >= mesh.Vertices.Length
                        || thirdIndex >= mesh.Vertices.Length)
                    {
                        continue;
                    }

                    var first = mesh.Vertices[firstIndex];
                    if (first.ObjectId == Guid.Empty
                        || first.ObjectHandle != mesh.Vertices[secondIndex].ObjectHandle
                        || first.ObjectHandle != mesh.Vertices[thirdIndex].ObjectHandle)
                    {
                        continue;
                    }

                    var second = mesh.Vertices[secondIndex];
                    var third = mesh.Vertices[thirdIndex];
                    if (TryIntersectTriangle(
                            ray,
                            first.Position,
                            second.Position,
                            third.Position,
                            out var hitDistance,
                            out var barycentricU,
                            out var barycentricV,
                            out var frontFacing) == false)
                    {
                        continue;
                    }

                    var st = first.TextureCoordinate * (1 - barycentricU - barycentricV)
                        + second.TextureCoordinate * barycentricU
                        + third.TextureCoordinate * barycentricV;
                    var uv = batch.Material.SurfaceToTexture(st);
                    var area = Vector3.Cross(second.Position - first.Position, third.Position - first.Position).Length() * 0.5f;
                    hits.Add(new WorldHudHit(
                        first.ObjectId,
                        hitDistance,
                        first.MaterialSlot,
                        st,
                        uv,
                        batch.Material.AlphaMode,
                        area,
                        frontFacing));
                }
            }

            hits.Sort((left, right) => left.Distance.CompareTo(right.Distance));
            return hits;
        }

        public static bool TryPick(
            WorldMesh mesh,
            WorldRay ray,
            out Guid objectId,
            out float distance,
            bool includeTerrain = false,
            Func<Guid, Matrix4x4>? modelTransform = null)
        {
            ArgumentNullException.ThrowIfNull(mesh);
            objectId = Guid.Empty;
            distance = float.PositiveInfinity;
            if (IsFinite(ray.Origin) == false
                || IsFinite(ray.Direction) == false
                || ray.Direction.LengthSquared() < 0.000001f)
            {
                return false;
            }

            ray = new WorldRay(ray.Origin, Vector3.Normalize(ray.Direction));
            var nearestDistance = float.PositiveInfinity;
            var found = false;
            var pickedObjectId = Guid.Empty;
            var pickCandidates = new List<PickCandidate>();

            // Cell builds keep their geometry segmented, so pick from each cell's own arrays.
            if (mesh.StaticCells.Count > 0)
            {
                foreach (var cell in mesh.StaticCells)
                {
                    if (RayIntersectsSphere(ray, cell.Center, cell.BoundsRadius) == false)
                    {
                        continue;
                    }

                    // Pick only the candidate objects' triangle runs; see TryPickSurface for the layout.
                    if (cell.PickTable is { } pickTable
                        && (includeTerrain == false || pickTable.HasUntrackedTriangles == false))
                    {
                        CollectPickCandidates(pickTable, ray, includeTerrain, pickCandidates, null);
                        foreach (var candidate in pickCandidates)
                        {
                            if (candidate.Along - candidate.Object.Radius > nearestDistance)
                            {
                                break;
                            }

                            var pickObject = candidate.Object;
                            var start = Math.Max(0, pickObject.IndexStart);
                            var end = Math.Min(pickTable.Indices.Length, pickObject.IndexStart + pickObject.IndexCount);
                            for (var index = start; index + 2 < end; index += 3)
                            {
                                ConsiderCellTriangle(pickTable.Indices, cell, index);
                            }
                        }

                        continue;
                    }

                    foreach (var batch in cell.LocalBatches)
                    {
                        if (RayIntersectsSphere(ray, batch.SortCenter, batch.BoundingRadius) == false)
                        {
                            continue;
                        }

                        var start = Math.Max(0, batch.StartIndex);
                        var end = Math.Min(cell.LocalIndices.Length, batch.StartIndex + batch.IndexCount);
                        for (var index = start; index + 2 < end; index += 3)
                        {
                            ConsiderCellTriangle(cell.LocalIndices, cell, index);
                        }
                    }
                }

                if (found == false)
                {
                    return false;
                }

                objectId = pickedObjectId;
                distance = nearestDistance;
                return true;
            }

            var hasModelBatches = false;
            foreach (var batch in mesh.Batches)
            {
                if (batch.ModelObjectId != Guid.Empty)
                {
                    hasModelBatches = true;
                    break;
                }
            }

            if (hasModelBatches == true && modelTransform is not null)
            {
                foreach (var batch in mesh.Batches)
                {
                    if (batch.ModelObjectId == Guid.Empty
                        && RayIntersectsSphere(ray, batch.SortCenter, batch.BoundingRadius) == false)
                    {
                        continue;
                    }

                    var model = batch.ModelObjectId == Guid.Empty ? Matrix4x4.Identity : modelTransform(batch.ModelObjectId);
                    var hasModel = model.IsIdentity == false;
                    var start = Math.Max(0, batch.StartIndex);
                    var end = Math.Min(mesh.Indices.Length, batch.StartIndex + batch.IndexCount);
                    for (var index = start; index + 2 < end; index += 3)
                    {
                        ConsiderTriangle(index, in model, hasModel);
                    }
                }
            }
            else
            {
                var identity = Matrix4x4.Identity;
                for (var index = 0; index + 2 < mesh.Indices.Length; index += 3)
                {
                    ConsiderTriangle(index, in identity, false);
                }
            }

            if (found == false)
            {
                return false;
            }

            objectId = pickedObjectId;
            distance = nearestDistance;
            return true;

            void ConsiderTriangle(int index, in Matrix4x4 model, bool hasModel)
            {
                var firstIndex = mesh.Indices[index];
                var secondIndex = mesh.Indices[index + 1];
                var thirdIndex = mesh.Indices[index + 2];
                if (firstIndex >= mesh.Vertices.Length
                    || secondIndex >= mesh.Vertices.Length
                    || thirdIndex >= mesh.Vertices.Length)
                {
                    return;
                }

                ref readonly var first = ref mesh.Vertices[firstIndex];
                ref readonly var second = ref mesh.Vertices[secondIndex];
                ref readonly var third = ref mesh.Vertices[thirdIndex];
                if ((first.ObjectId == Guid.Empty && includeTerrain == false)
                    || first.ObjectId != second.ObjectId
                    || first.ObjectId != third.ObjectId)
                {
                    return;
                }

                var firstPosition = hasModel ? Vector3.Transform(first.Position, model) : first.Position;
                var secondPosition = hasModel ? Vector3.Transform(second.Position, model) : second.Position;
                var thirdPosition = hasModel ? Vector3.Transform(third.Position, model) : third.Position;
                if (TryIntersectTriangle(ray, firstPosition, secondPosition, thirdPosition, out var hitDistance) == false
                    || hitDistance >= nearestDistance)
                {
                    return;
                }

                nearestDistance = hitDistance;
                pickedObjectId = first.ObjectId;
                found = true;
            }

            void ConsiderCellTriangle(uint[] indices, WorldStaticCellLayout cell, int index)
            {
                var firstIndex = indices[index];
                var secondIndex = indices[index + 1];
                var thirdIndex = indices[index + 2];
                if (cell.TryReadPickVertex(firstIndex, out var firstPosition, out _, out _, out var firstObjectId, out _, out _) == false
                    || cell.TryReadPickVertex(secondIndex, out var secondPosition, out _, out _, out var secondObjectId, out _, out _) == false
                    || cell.TryReadPickVertex(thirdIndex, out var thirdPosition, out _, out _, out var thirdObjectId, out _, out _) == false)
                {
                    return;
                }

                if ((firstObjectId == Guid.Empty && includeTerrain == false)
                    || firstObjectId != secondObjectId
                    || firstObjectId != thirdObjectId)
                {
                    return;
                }

                if (TryIntersectTriangle(ray, firstPosition, secondPosition, thirdPosition, out var hitDistance) == false
                    || hitDistance >= nearestDistance)
                {
                    return;
                }

                nearestDistance = hitDistance;
                pickedObjectId = firstObjectId;
                found = true;
            }
        }

        /// <summary>
        /// The official texture pick mask at a face's texture coordinate: texels whose alpha is at
        /// most 32 of 255 are transparent to picking (llimagegl.cpp:2494-2584), sampled with the
        /// shader's V flip for legacy SL textures and with texture wrapping. Opaque materials and
        /// hits without decoded texture data accept, matching the official ignore_alpha and
        /// no_texture branches (llvovolume.cpp:4863-4885).
        /// </summary>
        private static bool IsPickMaskOpaque(
            WorldSurfaceMaterial material,
            Vector2 textureCoordinate,
            IReadOnlyDictionary<Guid, WorldTextureAsset> textures)
        {
            if (material.AlphaMode == WorldAlphaMode.Opaque
                || material.TextureId == Guid.Empty
                || textures.TryGetValue(material.TextureId, out var texture) == false
                || texture.HasAlpha == false
                || texture.Width <= 0
                || texture.Height <= 0)
            {
                return true;
            }

            var u = textureCoordinate.X - MathF.Floor(textureCoordinate.X);
            var v = textureCoordinate.Y - MathF.Floor(textureCoordinate.Y);
            if (float.IsFinite(u) == false || float.IsFinite(v) == false)
            {
                return true;
            }

            var sampleV = material.FlipTextureV ? 1f - v : v;
            var x = Math.Clamp((int)(u * texture.Width), 0, texture.Width - 1);
            var y = Math.Clamp((int)(sampleV * texture.Height), 0, texture.Height - 1);
            return texture.IsPickAlphaVisible(x, y);
        }

        /// <summary>
        /// Nearest pick that also reports the touched surface: the face (material slot), the interpolated
        /// surface coordinate (llDetectedTouchST) and the texture-space coordinate after the face's texture
        /// transform (llDetectedTouchUV). The official viewer sends the same data in ObjectGrab's
        /// TouchSurfaceInfo block (indra/newview/llviewerobject.cpp / indra/newview/lltoolpie.cpp).
        /// <paramref name="ignoreObject"/> makes an object transparent to the pick
        /// (CLICK_ACTION_IGNORE, llvovolume.cpp:4758-4761). Fully transparent faces and texels are
        /// skipped unless <paramref name="pickTransparent"/> is set: left clicks take both a
        /// transparent and a visible pick, while right clicks refuse transparents
        /// (lltoolpie.cpp:118-193, llvovolume.cpp:4847-4885). <paramref name="alwaysPickTransparent"/> names
        /// objects whose transparent faces are picked anyway: a selectable reflection probe is always picked
        /// transparent (llspatialpartition.cpp:3766). It is asked only for a transparent face.
        /// </summary>
        public static bool TryPickSurface(
            WorldMesh mesh,
            WorldRay ray,
            out WorldSurfacePick pick,
            bool includeTerrain = false,
            Func<Guid, Matrix4x4>? modelTransform = null,
            Func<Guid, bool>? ignoreObject = null,
            bool pickTransparent = false,
            Func<Guid, bool>? alwaysPickTransparent = null)
        {
            ArgumentNullException.ThrowIfNull(mesh);
            pick = default;
            if (IsFinite(ray.Origin) == false
                || IsFinite(ray.Direction) == false
                || ray.Direction.LengthSquared() < 0.000001f)
            {
                return false;
            }

            ray = new WorldRay(ray.Origin, Vector3.Normalize(ray.Direction));
            var nearestDistance = float.PositiveInfinity;
            var found = false;
            var best = default(WorldSurfacePick);
            var cellsTested = 0;
            var cellsCulled = 0;
            var batchesTested = 0;
            var batchesCulled = 0;
            var trianglesTested = 0;
            var cellPickStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            var pickCandidates = new List<PickCandidate>();
            // Whole-mesh picks test every triangle, so remember the last object's answer instead of
            // asking the scene (a dictionary lookup) once per triangle.
            var lastFilteredObjectId = Guid.Empty;
            var lastFilteredObjectIgnored = false;

            bool PicksTransparent(Guid objectId)
            {
                return pickTransparent || (alwaysPickTransparent is not null && objectId != Guid.Empty && alwaysPickTransparent(objectId));
            }

            bool IsIgnoredForPick(Guid objectId)
            {
                if (objectId == Guid.Empty || ignoreObject is null)
                {
                    return false;
                }

                if (objectId != lastFilteredObjectId)
                {
                    lastFilteredObjectId = objectId;
                    lastFilteredObjectIgnored = ignoreObject(objectId);
                }

                return lastFilteredObjectIgnored;
            }

            // Cell builds keep their geometry segmented, so pick from each cell's own arrays.
            if (mesh.StaticCells.Count > 0)
            {
                foreach (var cell in mesh.StaticCells)
                {
                    cellsTested++;
                    if (RayIntersectsSphere(ray, cell.Center, cell.BoundsRadius) == false)
                    {
                        cellsCulled++;
                        continue;
                    }

                    // Draw batches merge objects that share a material, so walking a merged batch still
                    // tests thousands of unrelated triangles. The pick table lists each object's runs in
                    // the batched index order, so only candidate objects' triangles are visited.
                    if (cell.PickTable is { } pickTable
                        && (includeTerrain == false || pickTable.HasUntrackedTriangles == false))
                    {
                        CollectPickCandidates(pickTable, ray, includeTerrain, pickCandidates, ignoreObject);
                        foreach (var candidate in pickCandidates)
                        {
                            // Candidates are nearest-first; once the confirmed hit is closer than this
                            // object's sphere entry, no remaining object can produce a nearer hit.
                            if (candidate.Along - candidate.Object.Radius > nearestDistance)
                            {
                                break;
                            }

                            var pickObject = candidate.Object;
                            var start = Math.Max(0, pickObject.IndexStart);
                            var end = Math.Min(pickTable.Indices.Length, pickObject.IndexStart + pickObject.IndexCount);
                            trianglesTested += Math.Max(0, end - start) / 3;
                            for (var index = start; index + 2 < end; index += 3)
                            {
                                ConsiderCellSurfaceTriangle(
                                    cell,
                                    pickTable.Indices,
                                    index,
                                    null,
                                    cell.Materials);
                            }
                        }

                        continue;
                    }

                    foreach (var batch in cell.LocalBatches)
                    {
                        batchesTested++;
                        if (RayIntersectsSphere(ray, batch.SortCenter, batch.BoundingRadius) == false)
                        {
                            batchesCulled++;
                            continue;
                        }

                        var start = Math.Max(0, batch.StartIndex);
                        var end = Math.Min(cell.LocalIndices.Length, batch.StartIndex + batch.IndexCount);
                        trianglesTested += Math.Max(0, end - start) / 3;
                        for (var index = start; index + 2 < end; index += 3)
                        {
                            ConsiderCellSurfaceTriangle(
                                cell,
                                cell.LocalIndices,
                                index,
                                batch.Material,
                                null);
                        }
                    }
                }
            }
            else
            {
                var hasModelBatches = false;
                foreach (var batch in mesh.Batches)
                {
                    if (batch.ModelObjectId != Guid.Empty)
                    {
                        hasModelBatches = true;
                        break;
                    }
                }

                if (hasModelBatches == true && modelTransform is not null)
                {
                    foreach (var batch in mesh.Batches)
                    {
                        if (batch.ModelObjectId == Guid.Empty
                            && RayIntersectsSphere(ray, batch.SortCenter, batch.BoundingRadius) == false)
                        {
                            continue;
                        }

                        var model = batch.ModelObjectId == Guid.Empty ? Matrix4x4.Identity : modelTransform(batch.ModelObjectId);
                        var hasModel = model.IsIdentity == false;
                        var start = Math.Max(0, batch.StartIndex);
                        var end = Math.Min(mesh.Indices.Length, batch.StartIndex + batch.IndexCount);
                        for (var index = start; index + 2 < end; index += 3)
                        {
                            ConsiderTriangle(mesh.Vertices, mesh.Indices, index, in model, hasModel, batch.Material, null);
                        }
                    }
                }
                else
                {
                    // FindBatchMaterial per triangle was O(triangles × batches): a resolved self avatar
                    // (~100 batches, ~100k triangles) cost 20–30 ms per pick. The cursor returns the
                    // same first-match batch and only searches again when its validity range ends.
                    var identity = Matrix4x4.Identity;
                    var cursor = new BatchMaterialCursor(mesh.Batches);
                    for (var index = 0; index + 2 < mesh.Indices.Length; index += 3)
                    {
                        ConsiderTriangle(mesh.Vertices, mesh.Indices, index, in identity, false, cursor.Find(index), null);
                    }
                }
            }

            if (mesh.StaticCells.Count > 0)
            {
                LastSurfacePickStats = new PickCallStats(
                    cellsTested,
                    cellsCulled,
                    batchesTested,
                    batchesCulled,
                    trianglesTested,
                    System.Diagnostics.Stopwatch.GetElapsedTime(cellPickStarted).TotalMilliseconds);
            }

            if (found == false)
            {
                return false;
            }

            pick = best;
            return true;

            void ConsiderTriangle(
                WorldVertex[] vertices,
                uint[] indices,
                int index,
                in Matrix4x4 model,
                bool hasModel,
                WorldSurfaceMaterial? material,
                IReadOnlyList<WorldSurfaceMaterial>? cellMaterials)
            {
                var firstIndex = indices[index];
                var secondIndex = indices[index + 1];
                var thirdIndex = indices[index + 2];
                if (firstIndex >= vertices.Length
                    || secondIndex >= vertices.Length
                    || thirdIndex >= vertices.Length)
                {
                    return;
                }

                ref readonly var first = ref vertices[firstIndex];
                ref readonly var second = ref vertices[secondIndex];
                ref readonly var third = ref vertices[thirdIndex];
                if ((first.ObjectId == Guid.Empty && includeTerrain == false)
                    || first.ObjectId != second.ObjectId
                    || first.ObjectId != third.ObjectId
                    || IsIgnoredForPick(first.ObjectId))
                {
                    return;
                }

                var firstPosition = first.Position;
                var secondPosition = second.Position;
                var thirdPosition = third.Position;
                if (hasModel)
                {
                    firstPosition = Vector3.Transform(firstPosition, model);
                    secondPosition = Vector3.Transform(secondPosition, model);
                    thirdPosition = Vector3.Transform(thirdPosition, model);
                }

                if (TryIntersectTriangle(
                        ray,
                        firstPosition,
                        secondPosition,
                        thirdPosition,
                        out var hitDistance,
                        out var barycentricU,
                        out var barycentricV) == false
                    || hitDistance >= nearestDistance)
                {
                    return;
                }

                if (cellMaterials is not null
                    && first.MaterialSlot >= 0
                    && first.MaterialSlot < cellMaterials.Count)
                {
                    // Table picks read the face material straight from the vertex slot; the pre-batch
                    // index order does not correspond to a single draw batch.
                    material = cellMaterials[first.MaterialSlot];
                }

                // A fully transparent face is not pickable unless the tool asks for transparent
                // hits (llvovolume.cpp:4847-4851); the left-click transparent pick does.
                var transparentFace = material is not null && material.Color.W <= 0f;
                if (PicksTransparent(first.ObjectId) == false && transparentFace)
                {
                    return;
                }

                Vector2 st;
                Vector2 uv;
                if (material is { TextureTransformBaked: true })
                {
                    // The build baked the base texture transform into UV0 and kept the authored
                    // surface coordinate in UV1: UV1 is llDetectedTouchST, UV0 is llDetectedTouchUV.
                    uv = first.TextureCoordinate * (1 - barycentricU - barycentricV)
                        + second.TextureCoordinate * barycentricU
                        + third.TextureCoordinate * barycentricV;
                    st = first.TextureCoordinate1 * (1 - barycentricU - barycentricV)
                        + second.TextureCoordinate1 * barycentricU
                        + third.TextureCoordinate1 * barycentricV;
                }
                else
                {
                    st = first.TextureCoordinate * (1 - barycentricU - barycentricV)
                        + second.TextureCoordinate * barycentricU
                        + third.TextureCoordinate * barycentricV;
                    uv = material?.SurfaceToTexture(st) ?? st;
                }

                if (material is not null
                    && transparentFace == false
                    && IsPickMaskOpaque(material, uv, mesh.Textures) == false)
                {
                    if (PicksTransparent(first.ObjectId) == false)
                    {
                        return;
                    }

                    transparentFace = true;
                }

                nearestDistance = hitDistance;
                // Vertex material slots index the mesh's global material table; the pick reports the
                // texture entry (face) that slot renders, which differs for every object after the
                // first in a flat/dynamic mesh.
                var faceIndex = first.MaterialSlot;
                if (mesh.MaterialFaceIndices is { Count: > 0 } faceIndices
                    && first.MaterialSlot >= 0
                    && first.MaterialSlot < faceIndices.Count
                    && faceIndices[first.MaterialSlot] >= 0)
                {
                    faceIndex = faceIndices[first.MaterialSlot];
                }

                best = new WorldSurfacePick(first.ObjectId, hitDistance, faceIndex, st, uv) { Transparent = transparentFace };
                found = true;
            }

            void ConsiderCellSurfaceTriangle(
                WorldStaticCellLayout cell,
                uint[] indices,
                int index,
                WorldSurfaceMaterial? material,
                IReadOnlyList<WorldSurfaceMaterial>? cellMaterials)
            {
                var firstIndex = indices[index];
                var secondIndex = indices[index + 1];
                var thirdIndex = indices[index + 2];
                if (cell.TryReadPickVertex(firstIndex, out var firstPosition, out var firstUv, out var firstUv1, out var firstObjectId, out var firstSlot, out var firstFaceIndex) == false
                    || cell.TryReadPickVertex(secondIndex, out var secondPosition, out var secondUv, out var secondUv1, out var secondObjectId, out _, out _) == false
                    || cell.TryReadPickVertex(thirdIndex, out var thirdPosition, out var thirdUv, out var thirdUv1, out var thirdObjectId, out _, out _) == false)
                {
                    return;
                }

                if ((firstObjectId == Guid.Empty && includeTerrain == false)
                    || firstObjectId != secondObjectId
                    || firstObjectId != thirdObjectId
                    || IsIgnoredForPick(firstObjectId))
                {
                    return;
                }

                if (TryIntersectTriangle(
                        ray,
                        firstPosition,
                        secondPosition,
                        thirdPosition,
                        out var hitDistance,
                        out var barycentricU,
                        out var barycentricV) == false
                    || hitDistance >= nearestDistance)
                {
                    return;
                }

                if (cellMaterials is not null
                    && firstSlot >= 0
                    && firstSlot < cellMaterials.Count)
                {
                    // Table picks read the face material from the vertex's tag-resolved slot; the
                    // pre-batch index order does not correspond to a single draw batch.
                    material = cellMaterials[firstSlot];
                }

                var transparentFace = material is not null && material.Color.W <= 0f;
                if (PicksTransparent(firstObjectId) == false && transparentFace)
                {
                    return;
                }

                var uv = firstUv * (1 - barycentricU - barycentricV)
                    + secondUv * barycentricU
                    + thirdUv * barycentricV;
                var uv1 = firstUv1 * (1 - barycentricU - barycentricV)
                    + secondUv1 * barycentricU
                    + thirdUv1 * barycentricV;
                // Baked static faces keep the authored surface coordinate in UV1 and the transformed
                // texture coordinate in UV0, the same convention as the non-cell picker path.
                var baked = material is { TextureTransformBaked: true };
                var st = baked ? uv1 : uv;
                if (baked == false)
                {
                    uv = material?.SurfaceToTexture(st) ?? st;
                }
                if (material is not null
                    && transparentFace == false
                    && IsPickMaskOpaque(material, uv, mesh.Textures) == false)
                {
                    if (PicksTransparent(firstObjectId) == false)
                    {
                        return;
                    }

                    transparentFace = true;
                }

                nearestDistance = hitDistance;
                best = new WorldSurfacePick(firstObjectId, hitDistance, firstFaceIndex, st, uv) { Transparent = transparentFace };
                found = true;
            }
        }

        /// <summary>
        /// Conservative ray/sphere overlap test. Cells and their draw batches carry a bounding sphere, so
        /// a pointer ray can skip their triangle lists entirely; a dense 32k-object scene otherwise tests
        /// millions of triangles per click. Object pick tables use the same test per object, since draw
        /// batches merge objects that share a material. A non-positive or non-finite radius means
        /// "unknown bounds" and is not used to cull, so missing bounds can never hide a hit.
        /// </summary>
        internal static bool RayIntersectsSphere(WorldRay ray, Vector3 center, float radius)
        {
            if (radius <= 0f || float.IsFinite(radius) == false || float.IsFinite(center.X) == false)
            {
                return true;
            }

            var offset = center - ray.Origin;
            var along = Vector3.Dot(offset, ray.Direction);
            var closest = ray.Origin + (ray.Direction * MathF.Max(0f, along));
            var limit = radius + 0.01f;
            return Vector3.DistanceSquared(closest, center) <= limit * limit;
        }

        private static bool TryIntersectTriangle(WorldRay ray, Vector3 first, Vector3 second, Vector3 third, out float distance)
        {
            return TryIntersectTriangle(ray, first, second, third, out distance, out _, out _, out _);
        }

        private static bool TryIntersectTriangle(
            WorldRay ray,
            Vector3 first,
            Vector3 second,
            Vector3 third,
            out float distance,
            out float barycentricU,
            out float barycentricV)
        {
            return TryIntersectTriangle(ray, first, second, third, out distance, out barycentricU, out barycentricV, out _);
        }

        private static bool TryIntersectTriangle(
            WorldRay ray,
            Vector3 first,
            Vector3 second,
            Vector3 third,
            out float distance,
            out float barycentricU,
            out float barycentricV,
            out bool frontFacing)
        {
            distance = 0;
            barycentricU = 0;
            barycentricV = 0;
            frontFacing = false;
            if (IsFinite(first) == false || IsFinite(second) == false || IsFinite(third) == false)
            {
                return false;
            }

            var edge1 = second - first;
            var edge2 = third - first;
            var cross = Vector3.Cross(ray.Direction, edge2);
            var determinant = Vector3.Dot(edge1, cross);
            if (MathF.Abs(determinant) < 0.000001f)
            {
                return false;
            }

            // The outward normal is edge1 x edge2, so determinant > 0 means the triangle faces the
            // ray origin. That is the winding OpenGL keeps with its default counter-clockwise front face.
            frontFacing = determinant > 0;
            var inverseDeterminant = 1f / determinant;
            var fromFirst = ray.Origin - first;
            barycentricU = Vector3.Dot(fromFirst, cross) * inverseDeterminant;
            if (barycentricU < 0 || barycentricU > 1)
            {
                return false;
            }

            var crossFromFirst = Vector3.Cross(fromFirst, edge1);
            barycentricV = Vector3.Dot(ray.Direction, crossFromFirst) * inverseDeterminant;
            if (barycentricV < 0 || barycentricU + barycentricV > 1)
            {
                return false;
            }

            distance = Vector3.Dot(edge2, crossFromFirst) * inverseDeterminant;
            return float.IsFinite(distance) && distance >= 0;
        }

        private static bool IsFinite(Vector3 value)
        {
            return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
        }
    }
}
