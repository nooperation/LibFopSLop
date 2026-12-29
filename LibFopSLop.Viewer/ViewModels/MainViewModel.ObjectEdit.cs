using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        /// <summary>Result of one object-editor action; Applied counts roots the simulator accepted.</summary>
        public sealed record ObjectEditOutcome(bool Success, int Applied = 0, string? Error = null);

        /// <summary>
        /// Commits a move-gizmo drag through the same group transform path as the Edit window. The
        /// delta is region-space metres; the anchor's current observed rotation and size are passed
        /// unchanged so the batch is a pure translation and needs only effective move rights.
        /// </summary>
        public async Task<ObjectTransformBatchOutcome> ApplyObjectTranslationDeltaAsync(
            Guid anchorId,
            IReadOnlyList<Guid> rootIds,
            Vector3 delta,
            IReadOnlyDictionary<Guid, WorldRigidPose>? attachmentFrames = null)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectTransformBatchOutcome(false, null, "Not connected.");
            }

            if (float.IsFinite(delta.X) == false || float.IsFinite(delta.Y) == false || float.IsFinite(delta.Z) == false)
            {
                return new ObjectTransformBatchOutcome(false, null, "The move delta is not finite.");
            }

            var ids = rootIds.Where(id => id != Guid.Empty).Distinct().Prepend(anchorId).Distinct().ToArray();
            var observedList = client.Objects.GetObserved();
            var observed = observedList.ToDictionary(snapshot => snapshot.Id);
            var resolver = new ObjectWorldPoseResolver(observedList, attachmentFrames);
            var rootTransforms = new List<ObjectBatchTransform>(ids.Length);
            var partTargets = new List<PartTransformTarget>(ids.Length);
            foreach (var id in ids)
            {
                if (observed.TryGetValue(id, out var snapshot) == false || snapshot.Position is not { } position)
                {
                    return new ObjectTransformBatchOutcome(
                        false,
                        null,
                        $"Selected object {id:D} is no longer observed in this region.");
                }

                if (snapshot.ParentLocalId == 0)
                {
                    rootTransforms.Add(new ObjectBatchTransform(
                        id,
                        new ObjectTransform(position + delta, null, null)));
                    continue;
                }

                // Child parts move by the same world delta; convert it into the parent frame when
                // the part update is sent.
                if (resolver.TryGetWorldPose(id, out var worldPosition, out _) == false)
                {
                    return new ObjectTransformBatchOutcome(
                        false,
                        null,
                        $"The parent of selected part {id:D} is not observed in this region.");
                }

                partTargets.Add(new PartTransformTarget(id, WorldPosition: worldPosition + delta));
            }

            try
            {
                var confirmed = await ApplyMixedTransformTargetsAsync(
                    resolver,
                    rootTransforms,
                    partTargets,
                    _sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("manipulator", "Move commit applied.", new
                {
                    anchorId,
                    roots = ids,
                    parts = partTargets.Select(part => part.Id).ToArray(),
                    delta = new[] { delta.X, delta.Y, delta.Z },
                    success = true,
                });
                return new ObjectTransformBatchOutcome(true, confirmed);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("manipulator", "Move commit rejected.", new
                {
                    anchorId,
                    roots = ids,
                    error = exception.Message,
                    success = false,
                });
                return new ObjectTransformBatchOutcome(false, null, exception.Message);
            }
        }

        /// <summary>
        /// Commits one permission checkbox from the object properties window. The simulator enforces
        /// self-ownership or the group object-manipulate power; this mirrors
        /// LLPanelPermissions::onCommitPerm -> LLSelectMgr::selectionSetObjectPermissions.
        /// </summary>
        public async Task<ObjectEditOutcome> ApplyObjectPermissionAsync(
            Guid objectId,
            ObjectPermissionField field,
            ObjectPermissionBits mask,
            bool enabled)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            try
            {
                await client.Objects.SetPermissionsAsync(
                    objectId,
                    new ObjectPermissionChange(field, mask, enabled),
                    _sessionLifetime.Token).ConfigureAwait(true);
                return CompleteEditAction("permissions", [objectId], null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CompleteEditAction("permissions", [objectId], ErrorText.Describe(exception));
            }
        }

        /// <summary>
        /// Commits the Object properties window's sale fields through ObjectSaleInfo. The library
        /// requires self-ownership (or a modifiable group object) and rewrites Buy/Touch on the
        /// linkset when the for-sale state flips, mirroring llpanelpermissions.cpp.
        /// </summary>
        public async Task<ObjectEditOutcome> ApplyObjectSaleAsync(Guid objectId, ObjectSale sale)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            try
            {
                await client.Objects.SetSaleInfoAsync(objectId, sale, _sessionLifetime.Token).ConfigureAwait(true);
                return CompleteEditAction("sale", [objectId], null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CompleteEditAction("sale", [objectId], ErrorText.Describe(exception));
            }
        }

        /// <summary>
        /// Sets Locked on every selected root. The official Locked checkbox clears the owner Move and
        /// Modify bits through ObjectPermissions (llpanelobject.cpp onCommitLock); unchecking restores
        /// them. Only self-owned objects expose this control.
        /// </summary>
        public async Task<ObjectEditOutcome> ApplyObjectLockedAsync(IReadOnlyList<Guid> objectIds, bool locked)
        {
            var client = _session.Client;
            var ids = NormalizeObjectIds(objectIds);
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            try
            {
                var change = new ObjectPermissionChange(
                    ObjectPermissionField.Owner,
                    ObjectPermissionBits.Move | ObjectPermissionBits.Modify,
                    Enabled: locked == false);
                await client.Objects.SetPermissionsAsync(ids, change, _sessionLifetime.Token).ConfigureAwait(true);
                return CompleteEditAction("locked", ids, null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CompleteEditAction("locked", ids, ErrorText.Describe(exception));
            }
        }

        /// <summary>
        /// Commits a rotate-ring drag: every selected root orbits the shared pivot and its world-space
        /// orientation receives the same delta. The batch sends position+rotation (no scale), so the
        /// library requires effective move rights per root.
        /// </summary>
        public async Task<ObjectTransformBatchOutcome> ApplyObjectRotationDeltaAsync(
            Guid anchorId,
            IReadOnlyList<Guid> rootIds,
            Quaternion delta,
            Vector3 pivot,
            IReadOnlyDictionary<Guid, WorldRigidPose>? attachmentFrames = null)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectTransformBatchOutcome(false, null, "Not connected.");
            }

            var lengthSquared = delta.LengthSquared();
            if (float.IsFinite(lengthSquared) == false || lengthSquared < 0.000001f
                || float.IsFinite(pivot.X) == false || float.IsFinite(pivot.Y) == false || float.IsFinite(pivot.Z) == false)
            {
                return new ObjectTransformBatchOutcome(false, null, "The rotation delta is not valid.");
            }

            delta = Quaternion.Normalize(delta);
            var ids = rootIds.Where(id => id != Guid.Empty).Distinct().Prepend(anchorId).Distinct().ToArray();
            var observedList = client.Objects.GetObserved();
            var observed = observedList.ToDictionary(snapshot => snapshot.Id);
            var resolver = new ObjectWorldPoseResolver(observedList, attachmentFrames);
            var rootTransforms = new List<ObjectBatchTransform>(ids.Length);
            var partTargets = new List<PartTransformTarget>(ids.Length);
            foreach (var id in ids)
            {
                if (observed.TryGetValue(id, out var snapshot) == false
                    || snapshot.Position is not { } position
                    || snapshot.Rotation is not { } rotation)
                {
                    return new ObjectTransformBatchOutcome(
                        false,
                        null,
                        $"Selected object {id:D} is no longer observed in this region.");
                }

                if (snapshot.ParentLocalId == 0)
                {
                    WorldManipulatorMath.RotateAboutPivot(
                        position,
                        rotation,
                        pivot,
                        delta,
                        out var rotatedPosition,
                        out var rotatedRotation);
                    rootTransforms.Add(new ObjectBatchTransform(
                        id,
                        new ObjectTransform(rotatedPosition, rotatedRotation, null)));
                    continue;
                }

                if (resolver.TryGetWorldPose(id, out var worldPosition, out var worldRotation) == false)
                {
                    return new ObjectTransformBatchOutcome(
                        false,
                        null,
                        $"The parent of selected part {id:D} is not observed in this region.");
                }

                WorldManipulatorMath.RotateAboutPivot(
                    worldPosition,
                    worldRotation,
                    pivot,
                    delta,
                    out var rotatedWorldPosition,
                    out var rotatedWorldRotation);
                partTargets.Add(new PartTransformTarget(
                    id,
                    rotatedWorldPosition,
                    rotatedWorldRotation));
            }

            try
            {
                var confirmed = await ApplyMixedTransformTargetsAsync(
                    resolver,
                    rootTransforms,
                    partTargets,
                    _sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("object-transform", "Object rotation applied.", new
                {
                    anchorId,
                    roots = ids,
                    parts = partTargets.Select(part => part.Id).ToArray(),
                    pivot = new[] { pivot.X, pivot.Y, pivot.Z },
                    delta = new[] { delta.X, delta.Y, delta.Z, delta.W },
                    success = true,
                });
                return new ObjectTransformBatchOutcome(true, confirmed);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("object-transform", "Object rotation rejected.", new
                {
                    anchorId,
                    roots = ids,
                    error = exception.Message,
                    success = false,
                });
                return new ObjectTransformBatchOutcome(false, null, exception.Message);
            }
        }

        /// <summary>
        /// Commits a stretch-corner drag: every selected root scales uniformly about the fixed
        /// opposite corner, so its position orbits that corner while its size and offsets scale.
        /// The batch sends position+scale (no rotation), which the library gates on modify rights.
        /// </summary>
        public async Task<ObjectTransformBatchOutcome> ApplyObjectScaleDeltaAsync(
            Guid anchorId,
            IReadOnlyList<Guid> rootIds,
            float factor,
            Vector3 oppositeCorner,
            IReadOnlyDictionary<Guid, WorldRigidPose>? attachmentFrames = null)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectTransformBatchOutcome(false, null, "Not connected.");
            }

            var ids = rootIds.Where(id => id != Guid.Empty).Distinct().Prepend(anchorId).Distinct().ToArray();
            var observedList = client.Objects.GetObserved();
            var observed = observedList.ToDictionary(snapshot => snapshot.Id);
            var resolver = new ObjectWorldPoseResolver(observedList, attachmentFrames);
            var targets = new List<(Guid Id, WorldObjectSnapshot Snapshot, Vector3 WorldPosition)>(ids.Length);
            var scales = new List<Vector3>(ids.Length);
            foreach (var id in ids)
            {
                if (observed.TryGetValue(id, out var snapshot) == false
                    || snapshot.Position is not { } position
                    || snapshot.Scale is not { } scale)
                {
                    return new ObjectTransformBatchOutcome(
                        false,
                        null,
                        $"Selected object {id:D} is no longer observed in this region.");
                }

                var worldPosition = position;
                if (snapshot.ParentLocalId != 0)
                {
                    if (resolver.TryGetWorldPose(id, out var partWorldPosition, out _) == false)
                    {
                        return new ObjectTransformBatchOutcome(
                            false,
                            null,
                            $"The parent of selected part {id:D} is not observed in this region.");
                    }

                    worldPosition = partWorldPosition;
                }

                targets.Add((id, snapshot, worldPosition));
                scales.Add(scale);
            }

            if (WorldManipulatorMath.TryClampScaleFactor(factor, scales, out var clamped) == false)
            {
                return new ObjectTransformBatchOutcome(false, null, "The scale factor is not valid.");
            }

            var rootTransforms = new List<ObjectBatchTransform>(targets.Count);
            var partTargets = new List<PartTransformTarget>(targets.Count);
            foreach (var (id, snapshot, worldPosition) in targets)
            {
                WorldManipulatorMath.ScaleAboutCorner(
                    oppositeCorner,
                    worldPosition,
                    snapshot.Scale!.Value,
                    clamped,
                    out var scaledPosition,
                    out var scaledScale);
                if (snapshot.ParentLocalId == 0)
                {
                    // Corner drags are the viewer's UPD_UNIFORM path (LLManipScale::sendUpdates
                    // corner=true); face drags stay non-uniform.
                    rootTransforms.Add(new ObjectBatchTransform(
                        id,
                        new ObjectTransform(scaledPosition, null, scaledScale) { UniformScale = true }));
                }
                else
                {
                    partTargets.Add(new PartTransformTarget(
                        id,
                        WorldPosition: scaledPosition,
                        Scale: scaledScale,
                        UniformScale: true));
                }
            }

            try
            {
                var confirmed = await ApplyMixedTransformTargetsAsync(
                    resolver,
                    rootTransforms,
                    partTargets,
                    _sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("object-transform", "Object scale applied.", new
                {
                    anchorId,
                    roots = ids,
                    parts = partTargets.Select(part => part.Id).ToArray(),
                    factor = clamped,
                    oppositeCorner = new[] { oppositeCorner.X, oppositeCorner.Y, oppositeCorner.Z },
                    success = true,
                });
                FitTextures([.. targets.SelectMany(target => WithLinkedParts(target.Snapshot, observedList))
                    .Select(part => new Resized(part.Id, part.Scale!.Value, part.Scale.Value * clamped))]);
                return new ObjectTransformBatchOutcome(true, confirmed);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("object-transform", "Object scale rejected.", new
                {
                    anchorId,
                    roots = ids,
                    factor = clamped,
                    error = exception.Message,
                    success = false,
                });
                return new ObjectTransformBatchOutcome(false, null, exception.Message);
            }
        }

        /// <summary>
        /// Commits a stretch face drag: each selected root adjusts the local scale axis nearest the
        /// face direction and shifts by half the size delta so the opposite face stays fixed
        /// (LLManipScale with "Stretch Both Sides" off). The batch sends position+scale, which the
        /// library gates on modify rights.
        /// </summary>
        public async Task<ObjectTransformBatchOutcome> ApplyObjectFaceScaleDeltaAsync(
            Guid anchorId,
            IReadOnlyList<Guid> rootIds,
            Vector3 axis,
            float deltaMeters,
            bool bothSides,
            IReadOnlyDictionary<Guid, WorldRigidPose>? attachmentFrames = null)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectTransformBatchOutcome(false, null, "Not connected.");
            }

            if (float.IsFinite(deltaMeters) == false
                || float.IsFinite(axis.X) == false
                || float.IsFinite(axis.Y) == false
                || float.IsFinite(axis.Z) == false
                || axis.LengthSquared() < 0.000001f)
            {
                return new ObjectTransformBatchOutcome(false, null, "The scale delta is not valid.");
            }

            axis = Vector3.Normalize(axis);
            var ids = rootIds.Where(id => id != Guid.Empty).Distinct().Prepend(anchorId).Distinct().ToArray();
            var observedList = client.Objects.GetObserved();
            var observed = observedList.ToDictionary(snapshot => snapshot.Id);
            var resolver = new ObjectWorldPoseResolver(observedList, attachmentFrames);
            var targets = new List<(Guid Id, WorldObjectSnapshot Snapshot, Vector3 WorldPosition, Quaternion WorldRotation)>(ids.Length);
            var baselines = new List<(Vector3 Scale, Quaternion Rotation)>(ids.Length);
            foreach (var id in ids)
            {
                if (observed.TryGetValue(id, out var snapshot) == false
                    || snapshot.Position is not { } position
                    || snapshot.Rotation is not { } rotation
                    || snapshot.Scale is not { } scale)
                {
                    return new ObjectTransformBatchOutcome(
                        false,
                        null,
                        $"Selected object {id:D} is no longer observed in this region.");
                }

                var worldPosition = position;
                var worldRotation = rotation;
                if (snapshot.ParentLocalId != 0)
                {
                    if (resolver.TryGetWorldPose(id, out var partWorldPosition, out var partWorldRotation) == false)
                    {
                        return new ObjectTransformBatchOutcome(
                            false,
                            null,
                            $"The parent of selected part {id:D} is not observed in this region.");
                    }

                    worldPosition = partWorldPosition;
                    worldRotation = partWorldRotation;
                }

                targets.Add((id, snapshot, worldPosition, worldRotation));
                baselines.Add((scale, worldRotation));
            }

            if (WorldManipulatorMath.TryClampFaceScaleDelta(
                    baselines,
                    axis,
                    deltaMeters,
                    out var clampedDelta) == false)
            {
                return new ObjectTransformBatchOutcome(false, null, "The scale delta is not valid.");
            }

            var rootTransforms = new List<ObjectBatchTransform>(targets.Count);
            var partTargets = new List<PartTransformTarget>(targets.Count);
            foreach (var (id, snapshot, worldPosition, worldRotation) in targets)
            {
                WorldManipulatorMath.ScaleAboutFace(
                    axis,
                    worldPosition,
                    worldRotation,
                    snapshot.Scale!.Value,
                    clampedDelta,
                    bothSides,
                    out var scaledPosition,
                    out var scaledScale);
                if (snapshot.ParentLocalId == 0)
                {
                    rootTransforms.Add(new ObjectBatchTransform(
                        id,
                        new ObjectTransform(scaledPosition, null, scaledScale)));
                }
                else
                {
                    partTargets.Add(new PartTransformTarget(
                        id,
                        WorldPosition: scaledPosition,
                        Scale: scaledScale));
                }
            }

            try
            {
                var confirmed = await ApplyMixedTransformTargetsAsync(
                    resolver,
                    rootTransforms,
                    partTargets,
                    _sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("object-transform", "Object face scale applied.", new
                {
                    anchorId,
                    roots = ids,
                    parts = partTargets.Select(part => part.Id).ToArray(),
                    axis = new[] { axis.X, axis.Y, axis.Z },
                    deltaMeters = clampedDelta,
                    bothSides,
                    success = true,
                });
                FitTextures(ResizedBy(rootTransforms, partTargets, observed));
                return new ObjectTransformBatchOutcome(true, confirmed);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("object-transform", "Object face scale rejected.", new
                {
                    anchorId,
                    roots = ids,
                    axis = new[] { axis.X, axis.Y, axis.Z },
                    deltaMeters = clampedDelta,
                    error = exception.Message,
                    success = false,
                });
                return new ObjectTransformBatchOutcome(false, null, exception.Message);
            }
        }

        public async Task<ObjectEditOutcome> ApplyObjectBehaviorAsync(
            IReadOnlyList<Guid> objectIds,
            ObjectBehavior behavior)
        {
            var client = _session.Client;
            var ids = NormalizeObjectIds(objectIds);
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            var applied = 0;
            string? error = null;
            foreach (var id in ids)
            {
                try
                {
                    await client.Objects.SetBehaviorAsync(id, behavior, _sessionLifetime.Token).ConfigureAwait(true);
                    applied++;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    error ??= exception.Message;
                }
            }

            return CompleteEditAction("behavior", ids, error, applied);
        }

        /// <summary>Whether one of the objects has a script that takes money (LLSelectionPayable, llpanelpermissions.cpp:1337).</summary>
        public bool TakeMoney(IReadOnlyList<Guid> objectIds) =>
            _session.Client is { } client && RootFlagsOf(client, objectIds).Any(static flags => flags?.HasFlag(ObjectFlags.TakesMoney) == true);

        public async Task<ObjectEditOutcome> ApplyObjectClickActionAsync(
            IReadOnlyList<Guid> objectIds,
            ObjectClickAction action)
        {
            var client = _session.Client;
            var ids = NormalizeObjectIds(objectIds);
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            try
            {
                await client.Objects.SetClickActionsAsync(ids, action, _sessionLifetime.Token).ConfigureAwait(true);
                return CompleteEditAction("click-action", ids, null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CompleteEditAction("click-action", ids, ErrorText.Describe(exception));
            }
        }

        public async Task<ObjectEditOutcome> ApplyObjectMaterialAsync(
            IReadOnlyList<Guid> objectIds,
            ObjectMaterial material)
        {
            var client = _session.Client;
            var ids = NormalizeObjectIds(objectIds);
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            var applied = 0;
            string? error = null;
            foreach (var id in ids)
            {
                try
                {
                    await client.Objects.SetMaterialAsync(id, material, _sessionLifetime.Token).ConfigureAwait(true);
                    applied++;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    error ??= exception.Message;
                }
            }

            return CompleteEditAction("material", ids, error, applied);
        }

        public async Task<ObjectEditOutcome> ApplyObjectIncludeInSearchAsync(
            IReadOnlyList<Guid> objectIds,
            bool includeInSearch)
        {
            var client = _session.Client;
            var ids = NormalizeObjectIds(objectIds);
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            try
            {
                await client.Objects.SetIncludeInSearchAsync(ids, includeInSearch, _sessionLifetime.Token)
                    .ConfigureAwait(true);
                return CompleteEditAction("show-in-search", ids, null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CompleteEditAction("show-in-search", ids, ErrorText.Describe(exception));
            }
        }

        public async Task<ObjectEditOutcome> ApplyObjectKindAsync(Guid objectId, PrimitiveKind kind)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            try
            {
                await client.Objects.SetPrimitiveKindAsync(objectId, kind, _sessionLifetime.Token).ConfigureAwait(true);
                return CompleteEditAction("shape", [objectId], null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CompleteEditAction("shape", [objectId], ErrorText.Describe(exception));
            }
        }

        /// <summary>The Object tab's Sculpted base type: sculpt volume parameters, then the default sculpt entry.</summary>
        public async Task<ObjectEditOutcome> MakeObjectSculptedAsync(Guid objectId)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            try
            {
                await client.Objects.MakeSculptedAsync(objectId, null, _sessionLifetime.Token).ConfigureAwait(true);
                return CompleteEditAction("sculpt", [objectId], null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CompleteEditAction("sculpt", [objectId], ErrorText.Describe(exception));
            }
        }

        /// <summary>LLPanelObject::sendSculpt: replaces the sculpt entry (map, stitching, mirror, inside out).</summary>
        public async Task<ObjectEditOutcome> ApplyObjectSculptAsync(Guid objectId, ObjectSculpt sculpt)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            try
            {
                await client.Objects.SetSculptAsync(objectId, sculpt, _sessionLifetime.Token).ConfigureAwait(true);
                return CompleteEditAction("sculpt", [objectId], null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CompleteEditAction("sculpt", [objectId], ErrorText.Describe(exception));
            }
        }

        /// <summary>Re-sends the full volume parameter block, as the official shape spin controls do.</summary>
        public async Task<ObjectEditOutcome> ApplyObjectShapeParametersAsync(
            Guid objectId,
            ObjectShapeParameters shape)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            try
            {
                await client.Objects.SetShapeParametersAsync(objectId, shape, _sessionLifetime.Token)
                    .ConfigureAwait(true);
                return CompleteEditAction("shape-parameters", [objectId], null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CompleteEditAction("shape-parameters", [objectId], ErrorText.Describe(exception));
            }
        }

        public async Task<ObjectEditOutcome> LinkSelectedObjectRootsAsync(IReadOnlyList<Guid> objectIds)
        {
            var client = _session.Client;
            var ids = NormalizeObjectIds(objectIds);
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            if (ids.Length < 2)
            {
                return new ObjectEditOutcome(false, Error: "Select at least two linkset roots to link.");
            }

            try
            {
                await client.Objects.LinkAsync(ids[0], ids[1..], _sessionLifetime.Token).ConfigureAwait(true);
                return CompleteEditAction("link", ids, null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CompleteEditAction("link", ids, ErrorText.Describe(exception));
            }
        }

        /// <summary>MinObjectsForUnlinkConfirm: from this many prims on, unlinking asks first.</summary>
        internal const int PrimsToConfirmUnlink = 6;

        /// <summary>The question before objects come apart (LLSelectMgr::unlinkObjects, llselectmgr.cpp:779); null when none is needed.</summary>
        internal static string? UnlinkQuestion(IReadOnlyList<int> primsPerObject)
        {
            var prims = primsPerObject.Sum(static count => Math.Max(1, count));
            if (prims < PrimsToConfirmUnlink || prims <= primsPerObject.Count)
            {
                return null;
            }

            return primsPerObject.Count == 1
                ? $"This object falls apart into its {prims:N0} parts. Unlink it?"
                : $"These {primsPerObject.Count:N0} objects fall apart into their {prims:N0} parts. Unlink them?";
        }

        /// <summary>Whether single parts are being edited (Edit linked); unlinking then takes only the selected parts.</summary>
        public Func<bool>? EditsLinkedParts { get; set; }

        /// <summary>Asks before a large object is unlinked. False when the user says no.</summary>
        public async Task<bool> MayUnlinkAsync(IReadOnlyList<Guid> rootIds)
        {
            if (EditsLinkedParts?.Invoke() == true || _session.Client is not { } client || ConfirmAsync is not { } confirm)
            {
                return true;
            }

            var question = UnlinkQuestion([.. rootIds.Select(id => client.Objects.FindObserved(id)?.LinksetPrimCount ?? 1)]);
            return question is null || await confirm("Unlink", question).ConfigureAwait(true);
        }

        public async Task<ObjectEditOutcome> UnlinkSelectedObjectAsync(Guid objectId)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            try
            {
                if (EditsLinkedParts?.Invoke() == true || client.Objects.FindObserved(objectId) is not { ParentLocalId: 0 })
                {
                    await client.Objects.UnlinkAsync([objectId], _sessionLifetime.Token).ConfigureAwait(true);
                }
                else
                {
                    await client.Objects.UnlinkLinksetAsync(objectId, _sessionLifetime.Token).ConfigureAwait(true);
                }

                return CompleteEditAction("unlink", [objectId], null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CompleteEditAction("unlink", [objectId], ErrorText.Describe(exception));
            }
        }

        public async Task<ObjectEditOutcome> ApplyObjectTextAsync(Guid objectId, string name, string description)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            try
            {
                await client.Objects.SetNameAsync(objectId, name, _sessionLifetime.Token)
                    .ConfigureAwait(true);
                await client.Objects.SetDescriptionAsync(objectId, description, _sessionLifetime.Token)
                    .ConfigureAwait(true);
                return CompleteEditAction("name-description", [objectId], null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CompleteEditAction("name-description", [objectId], ErrorText.Describe(exception));
            }
        }

        public async Task<ObjectEditOutcome> ApplyObjectLightAsync(Guid objectId, ObjectLight light)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            try
            {
                await client.Objects.SetLightAsync(objectId, light, _sessionLifetime.Token).ConfigureAwait(true);
                return CompleteEditAction("light", [objectId], null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CompleteEditAction("light", [objectId], ErrorText.Describe(exception));
            }
        }

        public async Task<ObjectEditOutcome> ClearObjectLightAsync(Guid objectId)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            try
            {
                await client.Objects.ClearLightAsync(objectId, _sessionLifetime.Token).ConfigureAwait(true);
                return CompleteEditAction("light-clear", [objectId], null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CompleteEditAction("light-clear", [objectId], ErrorText.Describe(exception));
            }
        }

        public async Task<ObjectEditOutcome> ApplyObjectFlexibleAsync(Guid objectId, ObjectFlexible flexible)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            try
            {
                await client.Objects.SwitchFlexibleAsync(objectId, flexible, _sessionLifetime.Token).ConfigureAwait(true);
                return CompleteEditAction("flexible", [objectId], null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CompleteEditAction("flexible", [objectId], ErrorText.Describe(exception));
            }
        }

        public async Task<ObjectEditOutcome> ClearObjectFlexibleAsync(Guid objectId)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            try
            {
                await client.Objects.SwitchFlexibleAsync(objectId, null, _sessionLifetime.Token).ConfigureAwait(true);
                return CompleteEditAction("flexible-clear", [objectId], null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CompleteEditAction("flexible-clear", [objectId], ErrorText.Describe(exception));
            }
        }

        public async Task<ObjectEditOutcome> ApplyObjectSurfaceFaceAsync(
            Guid objectId,
            int face,
            ObjectSurfaceFace value)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            try
            {
                await client.Objects.SetSurfaceFaceAsync(objectId, face, value, _sessionLifetime.Token)
                    .ConfigureAwait(true);
                return CompleteEditAction("texture-face", [objectId], null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CompleteEditAction("texture-face", [objectId], ErrorText.Describe(exception));
            }
        }

        public async Task<ObjectSurfaceFace?> LoadObjectSurfaceFaceAsync(Guid objectId, int face)
        {
            var client = _session.Client;
            if (client is null)
            {
                return null;
            }

            try
            {
                return await client.Objects.GetSurfaceFaceAsync(objectId, face, _sessionLifetime.Token)
                    .ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("object-edit-action", "Texture face read failed.", new
                {
                    action = "texture-face-read",
                    objectId,
                    face,
                    error = exception.Message,
                });
                return null;
            }
        }

        public async Task<ObjectProperties?> LoadObjectPropertiesAsync(Guid objectId)
        {
            var client = _session.Client;
            if (client is null)
            {
                return null;
            }

            try
            {
                return await client.Objects.GetPropertiesAsync(objectId, _sessionLifetime.Token)
                    .ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("object-edit-action", "Object properties read failed.", new
                {
                    action = "properties-read",
                    objectId,
                    error = exception.Message,
                });
                return null;
            }
        }

        private ObjectEditOutcome CompleteEditAction(
            string action,
            IReadOnlyList<Guid> objectIds,
            string? error,
            int requested = -1)
        {
            var applied = error is null ? objectIds.Count : Math.Max(0, requested);
            DiagnosticsHub.Record("object-edit-action", error is null
                ? "Object edit action applied."
                : "Object edit action failed.", new
            {
                action,
                objectIds,
                applied,
                success = error is null,
                error,
            });
            return new ObjectEditOutcome(error is null, applied, error);
        }

        private static Guid[] NormalizeObjectIds(IReadOnlyList<Guid> objectIds)
        {
            return objectIds
                .Where(id => id != Guid.Empty)
                .Distinct()
                .ToArray();
        }
    }
}
